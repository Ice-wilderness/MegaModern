using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using MegaModern.Core;

namespace MegaModern.App;

internal static class UiVerification
{
    public static async Task RunAsync(string output, MainViewModel preview)
    {
        var report = new List<string>();
        void Check(bool condition, string text) { if (!condition) throw new InvalidOperationException("UI verification: " + text); report.Add("PASS " + text); }
        preview.FilterCommand.Execute("已暂停"); Check(preview.TasksView.Cast<TransferItem>().Count() == 1, "侧栏筛选按真实任务状态工作");
        preview.FilterCommand.Execute("全部任务"); preview.Search = "不存在的名字";
        Check(preview.IsEmpty && preview.EmptyTitle == "没有匹配的文件", "搜索无结果显示对应空状态");
        preview.Search = "京都"; Check(preview.TasksView.Cast<TransferItem>().Count() == 1, "搜索按文件名过滤");
        preview.Search = ""; preview.PauseAll.Execute(null);
        Check(preview.Items.All(i => i.State == TransferState.Paused), "全部暂停命令更新队列");
        var repairing = preview.Items[0]; repairing.State = TransferState.Repairing; repairing.Verification = 35; repairing.ActivityDetail = "正在复核分块 2/3，已替换 1 个差异块";
        Check(repairing.IsActive && repairing.ActionLabel == "暂停" && repairing.ProgressValue == 35 && repairing.Detail == "正在修复文件…", "修复阶段显示进度与简短状态，并允许暂停");
        preview.PauseAll.Execute(null);
        Check(repairing.State == TransferState.Paused, "全部暂停覆盖自动修复阶段");
        preview.ResumeAll.Execute(null);
        Check(preview.Items.All(i => i.State == TransferState.Queued), "全部继续命令更新队列，预览不启动传输");

        var root = Path.Combine(output, "ui-storage-" + Guid.NewGuid().ToString("N"));
        var store = new AppStore(root);
        var settings = new AppSettings(Path.Combine(root, "downloads"), 2, 4, 512);
        await store.SaveSettingsAsync(settings);
        Check(await store.LoadSettingsAsync() == settings, "偏好设置可持久化并重新读取");
        var key = MegaCrypto.Encode(new byte[32]);
        var item = new TransferItem { Remote = new("TEST1234", key, "本地测试.bin", 100), Destination = Path.Combine(root, "downloads", "本地测试.bin"), State = TransferState.Downloading, Completed = 42 };
        await store.SaveQueueAsync([item]);
        var raw = await File.ReadAllBytesAsync(Path.Combine(root, "queue.dat"));
        Check(!System.Text.Encoding.UTF8.GetString(raw).Contains(key), "队列使用 Windows 用户加密，密钥不以明文落盘");
        var loaded = await store.LoadQueueAsync();
        Check(loaded.Single().Remote.Key == key && loaded[0].Completed == 42, "加密队列可完整恢复");
        item.Completed = 50; await store.SaveQueueAsync([item]);
        Check(File.Exists(Path.Combine(root, "queue.backup.dat")), "保存队列保留上次备份");

        var api = new LocalOnlyApi();
        var vm = new MainViewModel(store, () => api);
        await vm.InitializeAsync();
        Check(vm.Items.Single().State == TransferState.Paused && vm.Items[0].Completed == 50, "重启后恢复为暂停状态，保留进度");
        await vm.AddAsync([item.Remote], settings.DownloadDirectory, false);
        Check(vm.TotalCount == 1, "重复文件导入不会重复入队");
        vm.Items[0].State = TransferState.Completed;
        vm.ClearCompleted.Execute(null);
        Check(vm.TotalCount == 0, "清理已完成只移除历史记录");

        api.WaitForCancel = true;
        await vm.AddAsync([item.Remote], settings.DownloadDirectory, true);
        await WaitAsync(() => vm.Items[0].State == TransferState.Resolving);
        vm.PauseAll.Execute(null);
        await WaitAsync(() => vm.Items[0].State == TransferState.Paused);
        Check(api.Cancellations == 1, "准备阶段可以立即取消，不遗留运行任务");
        api.WaitForCancel = false;
        vm.ResumeAll.Execute(null);
        await WaitAsync(() => vm.Items[0].State == TransferState.Quota);
        Check(vm.Items[0].Error == "本地配额测试", "调度器保留配额错误与用户提示");
        Check(vm.QuotaTitle == "配额已用尽" && vm.QuotaDescription.Contains("恢复时间未知"), "缺少服务端时间显示未知，不伪造倒计时");
        await vm.ShutdownAsync();
        Check((await store.LoadQueueAsync()).Single().State == TransferState.Quota, "退出前保存最新队列状态");

        var recoveryApi = new RecoveryApi(); var transport = new ProbeTransport();
        var recovery = new MainViewModel(new AppStore(Path.Combine(root, "recovery")), () => recoveryApi, transport);
        await recovery.InitializeAsync(); await recovery.AddAsync([item.Remote], settings.DownloadDirectory, true);
        await WaitAsync(() => recovery.Items[0].State == TransferState.Quota);
        Check(recovery.QuotaDescription.Contains("后复查"), "服务端等待时间显示预计复查倒计时");
        await WaitAsync(() => recoveryApi.Calls >= 3 && recovery.Items[0].State == TransferState.Resolving,
            () => $"Calls={recoveryApi.Calls}, Probes={transport.Probes}, State={recovery.Items[0].State}, Quota={recovery.QuotaDescription}");
        Check(transport.Probes == 1 && recovery.SessionTraffic.Contains("1 B"), "到期先成功探测一个字节，再自动恢复任务并统计流量");
        recovery.PauseAll.Execute(null); await WaitAsync(() => recovery.Items[0].State == TransferState.Paused);
        await recovery.ShutdownAsync();

        var pausedApi = new RecoveryApi(); var pausedTransport = new ProbeTransport();
        var paused = new MainViewModel(new AppStore(Path.Combine(root, "paused-quota")), () => pausedApi, pausedTransport);
        await paused.InitializeAsync(); await paused.AddAsync([item.Remote], settings.DownloadDirectory, true);
        await WaitAsync(() => paused.Items[0].State == TransferState.Quota); paused.PauseAll.Execute(null);
        await WaitAsync(() => pausedTransport.Probes == 1);
        Check(paused.Items[0].State == TransferState.Paused && pausedApi.Calls == 2, "用户暂停配额等待后，自动复查不会重新开始下载");
        await paused.ShutdownAsync();

        var addApi = new AddApi(key); var requested = 0; var submitted = new List<RemoteFile>();
        var studio = new ImportStudioViewModel(() => addApi, settings.DownloadDirectory, (_, _, _) =>
        {
            requested++; return Task.FromResult(new VideoPreviewResult(60, [new(3, null, "本地模拟截图失败")], 1024));
        }, null, (files, _, _, _) => { submitted.AddRange(files); return Task.CompletedTask; });
        studio.LinksText = $"https://mega.nz/file/TEST1234#{key}";
        await studio.ParseAsync();
        Check(studio.Rows.Count == 2 && submitted.Count == 0 && requested == 0 && studio.CanImport, "解析只列出文件，不下载、不自动读取视频片段");
        await studio.GenerateFirstVideoPreviewAsync();
        Check(requested == 1 && submitted.Count == 0 && studio.CanImport && !studio.Rows[0].HasPreview && studio.Rows[0].PreviewStatus.Contains("未生成"), "预览失败明确显示，确认前不创建下载任务");
        studio.SelectNoneVisible();
        Check(studio.Rows.Count == 2 && studio.Rows.All(row => !row.Included), "取消全选只取消勾选，保留文件列表");
        studio.SelectAllVisible();
        Check(studio.Rows.All(row => row.Included), "全选勾选列表全部文件");
        var originalLinks = studio.LinksText;
        studio.ClearList();
        Check(studio.Rows.Count == 0 && submitted.Count == 0 && !studio.CanImport && !studio.CanBatchPreview &&
            studio.LinksText == originalLinks, "清空列表移除文件并重置预览，保留链接以便重新解析");
        studio.LoadFiles(addApi.Files); studio.Rows[1].Included = false;
        Check(await studio.SubmitAsync() && submitted.Count == 1 && submitted[0].Name.EndsWith(".mp4"), "确认只提交勾选文件，保留立即开始选项");
        studio.Dispose();
        var invalidImage = AddFileRow.ToTile(new(3, [0, 1, 2, 3]));
        Check(invalidImage.Image is null && invalidImage.Message.Contains("无法显示"), "无效截图显示错误，不中断桌面窗口");
        await AppearanceVerification.RunAsync(output, Check);
        await RemovalAndTrayVerification.RunAsync(output, Check);
        await InteractionVerification.RunAsync(output, Check);
        await CompletedCleanupVerification.RunAsync(output, Check);
        await PreviewBrowserVerification.RunAsync(output, Check);
        await BatchParseVerification.RunAsync(output, Check);
        await WorkbenchVerification.RunAsync(output, Check);
        await UpdateVerification.RunAsync(output, Check);
        await File.WriteAllLinesAsync(Path.Combine(output, "ui-verification.txt"), report);
    }

    private static async Task WaitAsync(Func<bool> ready, Func<string>? detail = null)
    {
        var watch = Stopwatch.StartNew();
        while (!ready())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(8))
                throw new TimeoutException("UI 状态等待超时" + (detail is null ? "。" : $"（{detail()}）。"));
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            await Task.Delay(20);
        }
    }
    private sealed class LocalOnlyApi : IMegaApi
    {
        public bool WaitForCancel { get; set; }
        public int Cancellations { get; private set; }
        public Task<IReadOnlyList<RemoteFile>> ExpandAsync(MegaLink link, CancellationToken ct) => throw new NotSupportedException("验证不访问网络。");
        public async Task<ResolvedFile> ResolveAsync(RemoteFile file, CancellationToken ct)
        {
            if (WaitForCancel)
            {
                try { await Task.Delay(Timeout.Infinite, ct); }
                catch (OperationCanceledException) { Cancellations++; throw; }
            }
            throw new MegaException("本地配额测试", quota: true);
        }
    }
    private sealed class RecoveryApi : IMegaApi
    {
        public int Calls { get; private set; }
        public Task<IReadOnlyList<RemoteFile>> ExpandAsync(MegaLink link, CancellationToken ct) => throw new NotSupportedException();
        public async Task<ResolvedFile> ResolveAsync(RemoteFile file, CancellationToken ct)
        {
            Calls++;
            if (Calls == 1) throw new MegaException("模拟配额", quota: true, retryAfterSeconds: 1);
            if (Calls >= 3) await Task.Delay(Timeout.Infinite, ct);
            return new(file, new("https://local-fixture.invalid/data"));
        }
    }
    private sealed class ProbeTransport : HttpMessageHandler
    {
        public int Probes { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/0-0")) throw new InvalidOperationException("UI 验证只能进行模拟单字节探测。");
            Probes++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0]) });
        }
    }
    private sealed class AddApi(string key) : IMegaApi
    {
        public IReadOnlyList<RemoteFile> Files { get; } = [new("TEST1234", key, "本地测试.mp4", 100), new("TEST5678", key, "说明.pdf", 10)];
        public Task<IReadOnlyList<RemoteFile>> ExpandAsync(MegaLink link, CancellationToken ct) => Task.FromResult(Files);
        public Task<ResolvedFile> ResolveAsync(RemoteFile file, CancellationToken ct) => throw new NotSupportedException("测试预览不访问网络。");
    }
}

internal sealed class BindingErrorListener : TraceListener
{
    public List<string> Errors { get; } = [];
    public override void Write(string? message) { if (message is not null) Errors.Add(message); }
    public override void WriteLine(string? message) { if (message is not null) Errors.Add(message); }
}
