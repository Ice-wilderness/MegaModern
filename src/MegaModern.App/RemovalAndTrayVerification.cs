using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MegaModern.Core;

namespace MegaModern.App;
internal static class RemovalAndTrayVerification
{
    public static async Task RunAsync(string output, Action<bool, string> check)
    {
        var root = Path.GetFullPath(Path.Combine(output, "removal-" + Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(root);
        var main = Application.Current.Windows.OfType<MainWindow>().First(window => window.IsVisible);
        main.SearchBox.Text = ".par2"; main.SearchBox.ApplyTemplate(); main.UpdateLayout();
        var clear = (Button)main.SearchBox.Template.FindName("ClearInputButton", main.SearchBox);
        check(clear.IsVisible && clear.CommandTarget == main.SearchBox, "非空搜索框显示独立清空按钮，按钮指向当前输入框");
        ((RoutedCommand)clear.Command).Execute(null, clear.CommandTarget);
        check(main.SearchBox.Text == "" && main.ViewModel.Search == "" && clear.Visibility == Visibility.Collapsed, "一键清空同步更新搜索绑定，清空后按钮自动隐藏");
        var readOnly = new TextBox { Text = "只读值", IsReadOnly = true };
        check(!TextBoxActions.Clear.CanExecute(null, readOnly), "只读输入框不允许通过清空命令修改");
        main.OpenAdd("第一行\n第二行"); main.UpdateLayout();
        var clearLinks = (Button)main.ImportStudioHost.LinksBox.Template.FindName("ClearInputButton", main.ImportStudioHost.LinksBox);
        ((RoutedCommand)clearLinks.Command).Execute(null, clearLinks.CommandTarget);
        check(main.ImportStudioHost.LinksBox.Text.Length == 0 && !main.ImportStudioHost.ParseButton.IsEnabled, "多行链接输入框同样支持清空并更新操作状态");
        main.ViewModel.ActiveWorkspace = WorkspaceMode.Queue; main.UpdateLayout();

        var key = MegaCrypto.Encode(new byte[32]); var store = new AppStore(Path.Combine(root, "state")); var api = new LocalApi();
        var failDeletion = false; var deleted = new List<string>();
        var vm = new MainViewModel(store, () => api, deleteLocalFiles: paths =>
        {
            if (failDeletion) throw new IOException("模拟文件被占用");
            foreach (var path in paths)
            {
                var full = Path.GetFullPath(path);
                if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("测试删除超出临时样本目录。");
                deleted.Add(full); File.Delete(full);
            }
            return Task.CompletedTask;
        });
        await vm.InitializeAsync();
        await vm.AddAsync([new("LOCAL001", key, "保留的文件.mp4", 4), new("LOCAL002", key, "删除的文件.mp4", 4), new("LOCAL003", key, "占用的文件.mp4", 4)], root, false);
        foreach (var item in vm.Items) { await File.WriteAllTextAsync(item.Destination, "data"); item.State = TransferState.Completed; item.Completed = 4; }
        var keep = vm.Items[0]; var remove = vm.Items[1]; var blocked = vm.Items[2];
        var dialog = new RemoveTaskWindow(keep, true) { Owner = main }; dialog.Show(); dialog.UpdateLayout();
        check(dialog.DeleteLocalFiles && dialog.ConfirmButton.Content.ToString()!.Contains("删除") && dialog.CancelButton.IsDefault, "主题确认窗口显示删除选项，并将默认键设为取消");
        ThemeManager.Apply(ThemeMode.Light); dialog.UpdateLayout(); Preview.Capture(dialog, Path.Combine(output, "15-remove-light.png"));
        ThemeManager.Apply(ThemeMode.Dark); dialog.UpdateLayout(); Preview.Capture(dialog, Path.Combine(output, "16-remove-dark.png")); dialog.Close();
        var confirmation = new RemoveTaskWindow(keep, true) { Owner = main }; confirmation.DeleteFilesCheck.IsChecked = false;
        _ = confirmation.Dispatcher.BeginInvoke(() => confirmation.ConfirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
        check(confirmation.ShowDialog() == true && !confirmation.DeleteLocalFiles, "确认按钮提交修改后的文件保留选择");
        vm.ConfirmRemoval = (_, _) => null; await vm.RemoveAsync(keep);
        check(vm.Items.Contains(keep) && File.Exists(keep.Destination) && deleted.Count == 0 && !vm.Settings.DeleteLocalFilesOnRemove, "取消移除不修改文件、队列或记忆选项");
        vm.ConfirmRemoval = (_, _) => false; await vm.RemoveAsync(keep);
        check(!vm.Items.Contains(keep) && File.Exists(keep.Destination) && deleted.Count == 0, "不勾选删除时仅移除记录并保留文件");
        var part = Path.Combine(root, $".megamodern-{remove.Id:N}.part");
        foreach (var path in new[] { part, part + ".json", part + ".repair-0.bak" }) await File.WriteAllTextAsync(path, "test");
        var unrelated = Path.Combine(root, $".megamodern-{Guid.NewGuid():N}.part"); await File.WriteAllTextAsync(unrelated, "other");
        vm.ConfirmRemoval = (_, _) => true; await vm.RemoveAsync(remove);
        check(!vm.Items.Contains(remove) && !File.Exists(remove.Destination) && !File.Exists(part) && !File.Exists(part + ".repair-0.bak") && File.Exists(unrelated) && File.Exists(keep.Destination),
            "勾选删除只处理任务自己的文件、临时状态和修复备份，不影响相邻文件");
        check((await store.LoadSettingsAsync()).DeleteLocalFilesOnRemove, "确认后的删除选择持久化，重读设置仍保留");
        blocked.State = TransferState.Queued; failDeletion = true; await vm.RemoveAsync(blocked);
        check(vm.Items.Contains(blocked) && blocked.State == TransferState.Paused && !blocked.IsRemoving && File.Exists(blocked.Destination) && vm.Notice.Contains("任务已保留"), "删除失败保留任务并暂停，不自动重启下载");
        failDeletion = false; var remembered = false; vm.ConfirmRemoval = (_, previous) => { remembered = previous; return false; }; await vm.RemoveAsync(blocked);
        check(remembered && !vm.Settings.DeleteLocalFilesOnRemove && File.Exists(blocked.Destination), "下次移除沿用上次选项，改为保留后再次记住");
        await vm.AddAsync([new("LOCAL004", key, "外部已存在.bin", 4)], root, false); var failed = vm.Items.Single();
        await File.WriteAllTextAsync(failed.Destination, "other"); failed.State = TransferState.Failed;
        var failedPart = Path.Combine(root, $".megamodern-{failed.Id:N}.part"); await File.WriteAllTextAsync(failedPart, "partial");
        vm.ConfirmRemoval = (_, _) => true; await vm.RemoveAsync(failed);
        check(File.Exists(failed.Destination) && !File.Exists(failedPart), "未完成任务只删除自己的临时数据，不删除占据目标位置的外部文件");
        api.WaitForCancel = true; await vm.AddAsync([new("LOCAL005", key, "正在下载.bin", 4)], root, true); var active = vm.Items.Single();
        await WaitAsync(() => active.State == TransferState.Resolving); await vm.RemoveAsync(active);
        check(api.Cancellations == 1 && !vm.Items.Contains(active), "移除活动任务会先停止并等待下载结束，再处理本地文件"); await vm.ShutdownAsync();

        var recycleSample = Path.Combine(root, "megamodern-recycle-test-" + Guid.NewGuid().ToString("N") + ".txt"); await File.WriteAllTextAsync(recycleSample, "仅用于回收站验证的临时样本");
        await WindowsRecycleBin.DeleteAsync([recycleSample]);
        check(!File.Exists(recycleSample) && Directory.Exists(root) && File.Exists(unrelated), "Windows 回收站真实接口仅移走自建临时文件，目录及相邻文件保留");

        var removalGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var removalStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exitRemovalStore = new AppStore(Path.Combine(root, "exit-removal"));
        var exitRemovalVm = new MainViewModel(exitRemovalStore, () => new LocalApi(), deleteLocalFiles: async paths =>
        { removalStarted.SetResult(); await removalGate.Task; foreach (var path in paths) { if (!Path.GetFullPath(path).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new IOException("测试路径越界。"); File.Delete(path); } });
        await exitRemovalVm.InitializeAsync(); exitRemovalVm.ConfirmRemoval = (_, _) => true;
        await exitRemovalVm.AddAsync([new("LOCAL006", key, "退出等待删除.bin", 4)], root, false);
        var pendingItem = exitRemovalVm.Items.Single(); pendingItem.State = TransferState.Completed; await File.WriteAllTextAsync(pendingItem.Destination, "data");
        var pendingRemoval = exitRemovalVm.RemoveAsync(pendingItem); await removalStarted.Task;
        var shutdownRemoval = exitRemovalVm.ShutdownAsync(); var waitedForRemoval = !shutdownRemoval.IsCompleted;
        removalGate.SetResult(); await Task.WhenAll(pendingRemoval, shutdownRemoval);
        check(waitedForRemoval && (await exitRemovalStore.LoadQueueAsync()).Count == 0, "退出程序等待已确认的文件处理完成，再保存最终队列");

        var trayStore = new AppStore(Path.Combine(root, "tray-state")); var trayApi = new LocalApi { WaitForCancel = true };
        var trayVm = new MainViewModel(trayStore, () => trayApi); await trayVm.InitializeAsync();
        FakeTray? fakeTray = null; var shutdowns = 0;
        var trayWindow = new MainWindow(false, trayVm, (show, exit) => fakeTray = new FakeTray(show, exit), () => shutdowns++); trayWindow.Show();
        await trayVm.AddAsync([new("TRAY0001", key, "托盘后台.bin", 4)], root, true); var background = trayVm.Items.Single(); await WaitAsync(() => background.State == TransferState.Resolving);
        trayWindow.Close();
        check(!trayWindow.IsVisible && fakeTray is { Visible: true } && background.State == TransferState.Resolving && trayApi.Cancellations == 0 && shutdowns == 0, "默认关闭隐藏到托盘，保持活动下载且不退出程序");
        fakeTray!.Show(); check(trayWindow.IsVisible, "托盘显示主窗口操作可恢复窗口");
        fakeTray.Exit(); await WaitAsync(() => shutdowns == 1);
        check(fakeTray.Disposed && trayApi.Cancellations == 1 && (await trayStore.LoadQueueAsync()).Single().State == TransferState.Paused, "托盘退出明确停止下载、保存暂停队列并清理图标");
        var exitStore = new AppStore(Path.Combine(root, "exit-state")); await exitStore.SaveSettingsAsync(new(root, CloseAction: WindowCloseAction.Exit));
        var exitVm = new MainViewModel(exitStore); await exitVm.InitializeAsync(); var createdTray = false; var exits = 0;
        var exitWindow = new MainWindow(false, exitVm, (show, exit) => { createdTray = true; return new FakeTray(show, exit); }, () => exits++); exitWindow.Show(); exitWindow.Close(); await WaitAsync(() => exits == 1);
        check(!createdTray && !exitWindow.IsVisible && (await exitStore.LoadSettingsAsync()).CloseAction == WindowCloseAction.Exit, "可记住直接退出模式，点击关闭时不隐藏到托盘");
        using (var nativeTray = new TrayIconService(() => { }, () => { }))
        {
            nativeTray.EnsureVisible(); ThemeManager.Apply(ThemeMode.Light); ThemeManager.Apply(ThemeMode.Dark);
            check(nativeTray.IsVisible, "真实托盘组件可创建、显示及切换菜单主题，并在验证结束后释放");
        }
    }
    private static async Task WaitAsync(Func<bool> ready) { var watch = Stopwatch.StartNew(); while (!ready()) { if (watch.Elapsed > TimeSpan.FromSeconds(8)) throw new TimeoutException("等待本地界面状态超时。"); await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle); await Task.Delay(20); } }
    private sealed class LocalApi : IMegaApi
    {
        public bool WaitForCancel { get; set; }
        public int Cancellations { get; private set; }
        public Task<IReadOnlyList<RemoteFile>> ExpandAsync(MegaLink link, CancellationToken ct) => throw new NotSupportedException("不访问真实服务。");
        public async Task<ResolvedFile> ResolveAsync(RemoteFile file, CancellationToken ct)
        {
            if (WaitForCancel) { try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { Cancellations++; throw; } }
            throw new MegaException("本地测试不发出数据请求。");
        }
    }
    private sealed class FakeTray(Action show, Action exit) : ITrayIconService
    {
        public bool Visible { get; private set; }
        public bool Disposed { get; private set; }
        public void EnsureVisible() => Visible = true;
        public void Show() => show(); public void Exit() => exit();
        public void Dispose() { Disposed = true; Visible = false; }
    }
}
