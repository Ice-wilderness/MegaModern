using System.Diagnostics;
using System.IO;
using System.Windows;
using MegaModern.Core;

namespace MegaModern.App;

internal static class CompletedCleanupVerification
{
    public static async Task RunAsync(string output, Action<bool, string> check)
    {
        var root = Path.Combine(output, "cleanup-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var quotaError = "MEGA 传输配额已用尽。进度已保留，请稍后重试。";
        var stale = new TransferItem { Remote = MakeFile(0), Destination = Path.Combine(root, "paused.bin"), State = TransferState.Paused, Error = quotaError };
        check(stale.Detail == "已暂停", "暂停任务不将上次配额错误显示为当前状态");

        var store = new AppStore(Path.Combine(root, "state"));
        await store.SaveSettingsAsync(new(root, ParallelFiles: 1));
        var api = new BlockingApi(); var vm = new MainViewModel(store, () => api);
        await vm.InitializeAsync();
        try
        {
            await vm.AddAsync(Enumerable.Range(0, 5).Select(MakeFile), root, false);
            var completed = vm.Items[0]; completed.Completed = completed.Remote.Size; completed.State = TransferState.Completed;
            var paused = vm.Items[1]; paused.Completed = 123; paused.Error = quotaError;
            var failed = vm.Items[2]; failed.Completed = 234; failed.State = TransferState.Failed; failed.Error = "无法连接 MEGA，请重试。";
            var quota = vm.Items[3]; quota.Completed = 345; quota.State = TransferState.Quota; quota.Error = quotaError;
            var removing = vm.Items[4]; removing.Completed = removing.Remote.Size; removing.State = TransferState.Completed; removing.IsRemoving = true;
            await vm.AddAsync([MakeFile(5), MakeFile(6)], root, true);
            await WaitAsync(() => api.Calls == 1 && vm.Items[5].State == TransferState.Resolving);
            vm.ReportQuota(new MegaException(quotaError, quota: true), quota.Remote);
            var localFiles = new[] { completed.Destination, paused.Destination + ".part", failed.Destination + ".part", quota.Destination + ".part" };
            foreach (var path in localFiles) await File.WriteAllTextAsync(path, "用于验证清理列表不会修改文件的临时材料");
            var content = localFiles.ToDictionary(path => path, File.ReadAllBytes);
            var survivors = vm.Items.Where(item => item != completed).ToArray();
            var before = survivors.ToDictionary(item => item.Id, Snapshot);
            vm.Filter = "已暂停"; vm.Search = paused.Name;
            await vm.ClearCompletedAsync();
            check(vm.Items.Count == 6 && !vm.Items.Contains(completed) && vm.Items.Contains(removing), "清理仅移除已完成记录，跳过正在移除的任务");
            check(survivors.All(item => before[item.Id] == Snapshot(item)), "清理不修改其余任务的状态、错误、进度、速度或标记");
            check(api.Calls == 1 && api.Cancellations == 0, "清理不取消活动任务、不重启或启动等待任务");
            check(vm.Filter == "已暂停" && vm.Search == paused.Name && vm.TasksView.Cast<TransferItem>().SequenceEqual([paused]), "清理保持当前筛选与搜索，列表仍与暂停分类一致");
            check(vm.TotalCount == 6 && vm.ActiveCount == 2 && vm.PausedCount == 1 && vm.CompletedCount == 1 && vm.AttentionCount == 2,
                "清理后侧栏数量按各任务当前状态更新");
            check(localFiles.All(path => File.ReadAllBytes(path).SequenceEqual(content[path])), "清理已完成不删除或改写完成文件和未完成文件");
            var saved = await store.LoadQueueAsync();
            check(saved.Count == 6 && saved.All(item => item.Id != completed.Id) && saved.All(item => before[item.Id].State == item.State && before[item.Id].Completed == item.Completed),
                "清理操作返回时立即保存剩余队列，不依赖定时保存或退出");
            await vm.ClearCompletedAsync();
            check(survivors.All(item => before[item.Id] == Snapshot(item)), "重复清理没有已完成项时不改变其他任务");
            removing.IsRemoving = false; removing.State = TransferState.Paused;
            completed = vm.Items[0]; completed.State = TransferState.Completed;
            var originalCount = vm.TotalCount; vm.ClearCompleted.Execute(null);
            await WaitAsync(() => vm.TotalCount == originalCount - 1 && !vm.ClearCompleted.CanExecute(null));
            check(!vm.Items.Contains(completed) && vm.AttentionCount == 2 && api.Cancellations == 0, "界面清理命令同样只清理记录，并在无可清理任务时禁用");
            vm.Filter = "全部任务"; vm.Search = "";
        }
        finally { await vm.ShutdownAsync(); }

        var historical = new TransferItem { Remote = MakeFile(7), Destination = Path.Combine(root, "history.bin"), State = TransferState.Quota, Completed = 456, Error = quotaError };
        await store.SaveQueueAsync([historical]);
        var restored = new MainViewModel(store, () => new BlockingApi()); await restored.InitializeAsync();
        try
        {
            var item = restored.Items.Single();
            check(item.State == TransferState.Paused && item.Completed == 456 && item.Detail == "已暂停" && restored.PausedCount == 1 && restored.AttentionCount == 0,
                "旧队列恢复后显示已暂停，与侧栏分类一致且进度保留");
            check(item.Error == quotaError && item.DetailsText.Contains("上次错误：") && item.DetailsText.Contains(quotaError), "历史错误保留在任务详情，明确标记为上次错误");
            var display = new MainViewModel(new AppStore(Path.Combine(root, "display")));
            display.Items.Add(new TransferItem { Remote = item.Remote, Destination = item.Destination, State = item.State, Completed = item.Completed, Error = item.Error });
            var previewWindow = new MainWindow(preview: true, viewModel: display); previewWindow.Show(); previewWindow.UpdateLayout();
            Preview.Capture(previewWindow, Path.Combine(output, "22-cleanup-state-light.png")); await previewWindow.ClosePreviewAsync();
            restored.ClearCompleted.Execute(null);
            check(item.State == TransferState.Paused && item.Detail == "已暂停" && item.Completed == 456, "旧队列无已完成项时清理不改变暂停状态");
            item.State = TransferState.Failed;
            check(item.Detail == quotaError, "当前失败任务仍展示当前错误原因");
            item.State = TransferState.Quota; item.ActivityDetail = "约 5 分钟后复查";
            check(item.Detail == "约 5 分钟后复查", "配额等待任务继续展示有效的恢复提示");
            item.State = TransferState.Completed;
            check(item.Detail == "下载完成" && item.DetailsText.Contains("上次错误："), "完成状态不被残留错误覆盖，历史原因仍可查看");
        }
        finally { await restored.ShutdownAsync(); }
    }
    private static (TransferState State, long Completed, double Verification, double Speed, string Error, string ActivityDetail, bool IsRemoving) Snapshot(TransferItem item)
        => (item.State, item.Completed, item.Verification, item.Speed, item.Error, item.ActivityDetail, item.IsRemoving);
    private static RemoteFile MakeFile(int index) => new($"CLEAN{index:000}", "", $"清理测试 {index}.bin", 1000);
    private static async Task WaitAsync(Func<bool> ready)
    { var watch = Stopwatch.StartNew(); while (!ready()) { if (watch.Elapsed > TimeSpan.FromSeconds(8)) throw new TimeoutException("等待清理验证超时。"); await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle); await Task.Delay(20); } }
    private sealed class BlockingApi : IMegaApi
    {
        public int Calls, Cancellations;
        public Task<IReadOnlyList<RemoteFile>> ExpandAsync(MegaLink link, CancellationToken ct) => throw new NotSupportedException();
        public async Task<ResolvedFile> ResolveAsync(RemoteFile file, CancellationToken ct)
        {
            Calls++;
            try { await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException(); }
            catch (OperationCanceledException) { Cancellations++; throw; }
        }
    }
}
