using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MegaModern.Core;

namespace MegaModern.App;

internal static class InteractionVerification
{
    public static async Task RunAsync(string output, Action<bool, string> check)
    {
        var root = Path.Combine(output, "interaction-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var api = new LocalApi();
        var sampleFolder = Directory.GetDirectories(Path.GetFullPath(Path.Combine(output, "..", "tests")), "run-*")
            .Where(path => File.Exists(Path.Combine(path, "synthetic-frame-0.jpg"))).OrderByDescending(Directory.GetLastWriteTimeUtc).First();
        var jpeg = await File.ReadAllBytesAsync(Path.Combine(sampleFolder, "synthetic-frame-0.jpg"));
        var ready = new VideoPreviewResult(60, [new(3, jpeg), new(12, jpeg), new(24, jpeg), new(36, jpeg), new(48, jpeg), new(56, jpeg)], 1024);
        var settings = new AppSettings(root, PreviewConcurrency: 1);
        var store = new AppStore(Path.Combine(root, "state")); await store.SaveSettingsAsync(settings with { PreviewConcurrency = 5 });
        check((await store.LoadSettingsAsync()).PreviewConcurrency == 5, "预览并发可持久化，重新读取保持设置");
        await File.WriteAllTextAsync(Path.Combine(root, "state", "settings.json"), "{\"DownloadDirectory\":\"C:\\\\Downloads\"}");
        check((await store.LoadSettingsAsync()).PreviewConcurrency == 2, "旧版设置缺少预览并发时兼容默认值 2");
        await File.WriteAllTextAsync(Path.Combine(root, "state", "settings.json"), "{\"DownloadDirectory\":\"C:\\\\Downloads\",\"PreviewConcurrency\":9}");
        var invalidRejected = false; try { await store.LoadSettingsAsync(); } catch (IOException) { invalidRejected = true; }
        check(invalidRejected, "设置文件拒绝越界预览并发");

        var active = 0; var started = 0; var releases = new List<TaskCompletionSource>();
        var batch = new ImportStudioViewModel(() => api, root, async (_, _, ct) =>
        {
            active++; started++; var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); releases.Add(release);
            try { await release.Task.WaitAsync(ct); return ready; } finally { active--; }
        }, null, (_, _, _, _) => Task.CompletedTask, previewConcurrency: settings.PreviewConcurrency);
        batch.LoadFiles(Enumerable.Range(0, 6).Select(MakeFile));
        var work = batch.Rows.Select(batch.QueuePreviewAsync).ToArray(); await WaitAsync(() => active == 1);
        check(started == 1 && batch.PreviewConcurrency == 1, "预览按用户设置的单任务并发排队");
        batch.PreviewConcurrency = 4; await WaitAsync(() => active == 4);
        check(started == 4, "运行中提高并发立即启动额外预览");
        batch.PreviewConcurrency = 1;
        foreach (var release in releases.Take(3).ToArray()) release.TrySetResult();
        await WaitAsync(() => active == 1); await Task.Delay(100);
        check(started == 4, "降低并发不打断在途预览，等待活动数降到限额后再补位");
        releases[3].TrySetResult(); await WaitAsync(() => started == 5);
        check(active == 1, "降至单并发后后续任务只启动一个");
        batch.RemoveRows([batch.Rows[5]]); await work[5]; batch.Dispose(); await Task.WhenAll(work);
        check(active == 0 && started == 5, "关闭工作区与移除排队任务均可取消，不额外启动预览");

        var batchCalls = new List<string>();
        var batchNotifications = new List<string>();
        var skipBatch = new ImportStudioViewModel(() => api, root, (file, _, _) =>
        {
            batchCalls.Add(file.Handle);
            return Task.FromResult(ready);
        }, null, (_, _, _, _) => Task.CompletedTask, previewConcurrency: 2, notifyInfo: batchNotifications.Add);
        skipBatch.LoadFiles(Enumerable.Range(0, 4).Select(MakeFile));
        skipBatch.Rows[0].Result = ready;
        skipBatch.Rows[2].Result = new VideoPreviewResult(60, [new(3, jpeg), new(12, jpeg), new(24, jpeg), new(36, jpeg), new(48, jpeg), new(56, null, "单帧失败")], 1024);
        skipBatch.Rows[3].Result = new VideoPreviewResult(60, [new(3, jpeg), new(12, jpeg), new(24, jpeg), new(36, jpeg), new(48, jpeg), new(56, [0, 1, 2, 3])], 1024);
        check(skipBatch.Rows[0].HasCompletePreview && !skipBatch.Rows[1].HasCompletePreview && !skipBatch.Rows[2].HasCompletePreview && !skipBatch.Rows[3].HasCompletePreview,
            "仅 6 张截图全部生成且可解码时才视为已完整生成预览");
        check(skipBatch.CanBatchPreview && skipBatch.BatchPreviewLabel == "生成预览 (3)",
            "批量生成按钮计数仅统计未完整生成预览的已勾选视频");
        skipBatch.BatchGeneratePreview();
        await WaitAsync(() => !skipBatch.CanStopPreview && batchCalls.Count == 3);
        check(batchCalls.OrderBy(h => h).SequenceEqual(["TEST0001", "TEST0002", "TEST0003"]) && !batchCalls.Contains("TEST0000"),
            "批量生成预览自动跳过已完整生成的视频，并为未生成、部分完成或损坏截图的视频补齐预览");
        check(batchNotifications.Count == 1 && batchNotifications[0].Contains("已开始为 3 个视频生成预览") && batchNotifications[0].Contains("跳过 1 个已完整生成预览的视频"),
            "批量生成跳过部分已完整预览的视频时发出明确提示通知");
        check(skipBatch.CanBatchPreview && skipBatch.BatchPreviewLabel == "生成预览",
            "所有已勾选视频均已完整生成预览后仍可点击批量生成并触发跳过提醒");
        skipBatch.BatchGeneratePreview();
        await Task.Delay(50);
        check(batchCalls.Count == 3 && batchNotifications.Count == 2 && batchNotifications[1].Contains("已跳过 4 个已完整生成预览的视频") && skipBatch.StatusText == batchNotifications[1],
            "全部已完整生成后再次点击批量生成不发起请求，并弹出跳过预览提示通知");
        check(skipBatch.Rows[0].CanGenerate, "已完整生成预览的视频仍保留单独重新生成入口");
        await skipBatch.QueuePreviewAsync(skipBatch.Rows[0]);
        check(batchCalls.Count == 4 && batchCalls[3] == "TEST0000", "单独对单个视频重新生成不受批量跳过规则影响");
        skipBatch.Rows[0].Result = null;
        check(skipBatch.CanBatchPreview && skipBatch.BatchPreviewLabel == "生成预览 (1)", "预览缓存被清理后自动重新纳入批量生成范围");
        skipBatch.Dispose();

        var prefStore = new AppStore(Path.Combine(root, "pref-state"));
        await prefStore.SaveSettingsAsync(settings);
        var prefMain = new MainViewModel(prefStore, () => api); await prefMain.InitializeAsync();
        var prefVm = new PreferencesViewModel(prefMain, () => { });
        await prefVm.SetPreviewConcurrencyAsync(0);
        check(prefVm.HasValidationError && prefVm.ValidationError.Contains("1–8") && prefMain.Settings.PreviewConcurrency == 1, "内嵌偏好设置阻止无效预览并发 0");
        await prefVm.SetPreviewConcurrencyAsync(8);
        check(!prefVm.HasValidationError && prefMain.Settings.PreviewConcurrency == 8 && !prefVm.CanIncreasePreviewConcurrency, "内嵌偏好设置接受最大并发 8 并在上限禁用增加按钮");
        await prefMain.ShutdownAsync();

        var picker = new FolderPickerWindow(root); picker.Show(); await WaitAsync(() => picker.CurrentPath == root);
        await picker.CreateFolderAsync("测试 子目录");
        check(Directory.Exists(Path.Combine(root, "测试 子目录")) && picker.FoldersList.SelectedItem is FolderEntry { Name: "测试 子目录" }, "主题目录选择器支持创建并选择中文空格目录");
        await picker.CreateFolderAsync("../越界"); check(picker.ErrorText.Text.Length > 0 && !Directory.Exists(Path.Combine(output, "越界")), "新文件夹名称禁止跳出当前目录");
        check(!await picker.NavigateAsync(Path.Combine(root, "不存在")) && picker.CurrentPath == root && picker.ChooseButton.IsEnabled,
            "目录读取失败保留当前目录和可用选择");
        await picker.NavigateAsync(Path.Combine(root, "测试 子目录"));
        check(picker.EmptyText.IsVisible, "空目录显示明确空状态");
        picker.UpButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await WaitAsync(() => picker.CurrentPath == root);
        ThemeManager.Apply(ThemeMode.Dark); picker.UpdateLayout(); Preview.Capture(picker, Path.Combine(output, "18-folder-dark.png"));
        ThemeManager.Apply(ThemeMode.Light); picker.UpdateLayout(); Preview.Capture(picker, Path.Combine(output, "19-folder-light.png")); picker.Close();
        var choosing = new FolderPickerWindow(root);
        choosing.Loaded += async (_, _) => { await WaitAsync(() => choosing.CurrentPath == root); choosing.FoldersList.SelectedItem = choosing.FoldersList.Items.Cast<FolderEntry>().Single(folder => folder.Name == "测试 子目录"); choosing.ChooseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
        check(choosing.ShowDialog() == true && choosing.SelectedPath == Path.Combine(root, "测试 子目录"), "目录选择确认返回选中子目录");

        var message = new MessageWindow("请检查网络后重试。", "提示"); message.Show(); message.UpdateLayout();
        check(message.WindowStyle == WindowStyle.None && message.Template.FindName("MaximizeButton", message) is Button { Visibility: Visibility.Collapsed }, "主题提示窗口使用统一标题栏，固定窗口不展示最大化");
        Preview.Capture(message, Path.Combine(output, "20-message-light.png")); SystemCommands.CloseWindowCommand.Execute(null, message);
        check(!message.IsVisible, "统一标题栏关闭命令正常关闭窗口");

        // Task 3.2: Non-intrusive clipboard MEGA link banner check (no automatic network requests)
        var clipStore = new AppStore(Path.Combine(root, "clip"));
        var clipApiCalls = 0;
        var clipVm = new MainViewModel(clipStore, () => new CountingApi(() => clipApiCalls++));
        await clipVm.InitializeAsync();
        var key = MegaCrypto.Encode(new byte[32]);
        var sampleLinks = $"https://mega.nz/file/CLIP0001#{key}\nhttps://mega.nz/file/CLIP0002#{key}";
        clipVm.CheckClipboardText(sampleLinks);
        check(clipVm.HasClipboardBanner && clipVm.ClipboardLinkCount == 2 && clipApiCalls == 0 && clipVm.ActiveWorkspace == WorkspaceMode.Queue,
            "剪贴板检测到合法 MEGA 链接时仅展示感知胶囊，不自动弹窗或发起网络请求");
        clipVm.DismissClipboardBanner.Execute(null);
        check(!clipVm.HasClipboardBanner, "点击忽略收起剪贴板胶囊");
        clipVm.CheckClipboardText(sampleLinks);
        check(!clipVm.HasClipboardBanner, "剪贴板内容未变化时不重复打扰");
        var sampleLinks2 = $"https://mega.nz/file/CLIP0003#{key}";
        clipVm.CheckClipboardText(sampleLinks2);
        check(clipVm.HasClipboardBanner && clipVm.ClipboardLinkCount == 1, "检测到新剪贴板链接时重新展示胶囊");

        // Task 2.1: Full-window external drag-and-drop overlay & top pill sync
        var dropHost = new MainWindow(preview: true, viewModel: clipVm);
        try
        {
            dropHost.Show(); await IdleAsync(dropHost);
            check(dropHost.ClipboardBanner.Visibility == Visibility.Visible, "顶栏剪贴板胶囊与 ViewModel 可见状态同步");
            var txtDrag = new DataObject(DataFormats.FileDrop, new[] { Path.Combine(root, "links.txt") });
            dropHost.HandleExternalDragOver(txtDrag);
            check(dropHost.IsExternalDropOverlayVisible && clipVm.ActiveWorkspace == WorkspaceMode.Queue, "外部文件拖入悬停时展示全窗口投放引导遮罩且不提前切换工作区");
            dropHost.HandleExternalDragLeave(immediate: true);
            check(!dropHost.IsExternalDropOverlayVisible && dropHost.ExternalDropOverlay.Visibility == Visibility.Collapsed && clipVm.ActiveWorkspace == WorkspaceMode.Queue, "外部拖拽移出窗口边界后引导遮罩立即收起且不改变当前工作区");
            var internalDrag = new DataObject("MegaModern.TransferItem", new TransferItem { Remote = MakeFile(99), Destination = Path.Combine(root, "99.mp4") });
            dropHost.HandleExternalDragOver(internalDrag);
            check(!dropHost.IsExternalDropOverlayVisible, "队列内部拖拽重排任务不会误触发全窗口外部导入遮罩");
        }
        finally { dropHost.Close(); }
        await clipVm.ShutdownAsync();

        await VerifyDuplicateImportAsync(output, root, key, check);
        await VerifyPointerAsync(output, root, api, ready, check);
    }

    private static async Task VerifyDuplicateImportAsync(string output, string root, string key, Action<bool, string> check)
    {
        var existingDone = new RemoteFile("DUP00001", key, "已完成的视频.mp4", 10_000);
        var existingPaused = new RemoteFile("DUP00002", key, "已暂停的视频.mp4", 20_000);
        var freshFile = new RemoteFile("DUP00003", key, "全新待下载视频.mp4", 30_000);
        var expandApi = new StaticExpandApi([existingDone, existingPaused, freshFile]);
        var dupVm = new MainViewModel(new AppStore(Path.Combine(root, "dup-state")), () => expandApi);
        await dupVm.InitializeAsync();
        await dupVm.AddAsync([existingDone, existingPaused], root, start: false);
        dupVm.Items[0].State = TransferState.Completed;
        dupVm.Items[0].Completed = existingDone.Size;
        dupVm.Items[1].Completed = 5_000;

        dupVm.ActiveWorkspace = WorkspaceMode.Import;
        var studio = dupVm.ImportStudio;
        studio.LinksText = $"https://mega.nz/file/DUP00001#{key}";
        await studio.ParseAsync();
        check(studio.Rows.Count == 3
            && studio.Rows[0].IsInQueue && studio.Rows[0].QueueStatusBadgeText == "已在列表 · 已完成" && !studio.Rows[0].Included
            && studio.Rows[1].IsInQueue && studio.Rows[1].QueueStatusBadgeText == "已在列表 · 已暂停" && !studio.Rows[1].Included
            && !studio.Rows[2].IsInQueue && studio.Rows[2].Included,
            "解析到选片台时自动标记已在下载列表的文件及状态，并默认取消勾选");
        check(studio.StatusText.Contains("2 个文件已在下载列表中") && studio.SelectionSummaryText.Contains("2 个已在下载列表"),
            "选片台解析状态与底部摘要明确提示已在下载列表中的文件数");

        // Verify DuplicateFilesWindow rendering & copy for both partial and all-duplicate cases
        var notices = new DuplicateFileNotice[] { new(dupVm.Items[0], existingDone), new(dupVm.Items[1], existingPaused) };
        var partialDialog = new DuplicateFilesWindow(notices, newCount: 1);
        partialDialog.Show(); partialDialog.UpdateLayout();
        check(partialDialog.HeadingText.Text.Contains("2 个文件已在下载列表中")
            && Equals(partialDialog.ConfirmButton.Content, "跳过重复并添加 1 个新文件")
            && partialDialog.DuplicateList.Items.Count == 2
            && partialDialog.HintText.Text.Contains("移除原记录") && partialDialog.HintText.Text.Contains("直接继续"),
            "部分重复确认弹窗清晰展示重复文件当前状态与跳过并添加新文件按钮");
        partialDialog.Close();

        var allDupDialog = new DuplicateFilesWindow(notices, newCount: 0);
        allDupDialog.Show(); allDupDialog.UpdateLayout();
        check(allDupDialog.HeadingText.Text.Contains("均已在下载列表中")
            && Equals(allDupDialog.ConfirmButton.Content, "前往下载队列")
            && Equals(allDupDialog.CancelButton.Content, "留在此页"),
            "全部重复确认弹窗展示各文件所在状态并提供前往下载队列入口");
        allDupDialog.Close();

        // Manually re-check duplicates and test Cancel -> SkipDuplicates -> OpenQueue -> no-dialog Toast
        studio.SelectAllVisible();
        var promptCalls = 0;
        IReadOnlyList<DuplicateFileNotice>? lastNotices = null;
        var lastNewCount = -1;
        dupVm.ConfirmDuplicateImport = (dups, newCnt) => { promptCalls++; lastNotices = dups; lastNewCount = newCnt; return DuplicateImportAction.Cancel; };
        check(!await studio.SubmitAsync() && promptCalls == 1 && lastNotices?.Count == 2 && lastNewCount == 1 && dupVm.Items.Count == 2 && studio.Rows.Count == 3,
            "重复文件确认弹窗选择取消时不入队也不清空选片台列表");

        dupVm.ConfirmDuplicateImport = (dups, newCnt) => { promptCalls++; return DuplicateImportAction.SkipDuplicates; };
        check(await studio.SubmitAsync() && promptCalls == 2 && dupVm.Items.Count == 3 && dupVm.Items.Any(i => i.Remote.Handle == "DUP00003") && studio.Rows.Count == 0,
            "重复文件确认弹窗选择跳过重复时仅添加新文件");
        check(dupVm.Toasts.Any(t => t.Message.Contains("已添加 1 个任务") && t.Message.Contains("跳过 2 个已在列表中的文件")),
            "部分重复入队后 Toast 明确提示添加与跳过数量");

        // All duplicates with OpenQueue action
        dupVm.ActiveWorkspace = WorkspaceMode.Import;
        studio.LoadFiles([existingPaused]);
        studio.Rows[0].Included = true;
        dupVm.ConfirmDuplicateImport = (_, newCnt) => { lastNewCount = newCnt; return DuplicateImportAction.OpenQueue; };
        check(!await studio.SubmitAsync() && lastNewCount == 0 && dupVm.ActiveWorkspace == WorkspaceMode.Queue && studio.Rows.Count == 1,
            "全部重复选择前往下载队列时切换工作区并保留选片台列表");

        // Queue cleanup syncs back to ImportStudio badges
        dupVm.ActiveWorkspace = WorkspaceMode.Import;
        studio.LoadFiles([existingDone]);
        check(studio.Rows.Single(r => r.File.Handle == "DUP00001").IsInQueue, "已完成文件在选片台显示已在列表状态");
        dupVm.ClearCompleted.Execute(null);
        check(!studio.Rows.Single(r => r.File.Handle == "DUP00001").IsInQueue, "下载队列清理已完成记录后选片台同步移除已在列表标记");

        // Non-dialog AddAsync on single duplicate reports existing state in Toast
        dupVm.ConfirmDuplicateImport = null;
        var dupOutcome = await dupVm.AddAsync([existingPaused], root, start: false);
        check(dupOutcome.AddedCount == 0 && dupOutcome.DuplicateCount == 1
            && dupVm.Toasts.Any(t => t.Message.Contains("文件已在下载列表中") && t.Message.Contains("已暂停")),
            "无弹窗直接重复添加单个文件时 Toast 提示文件已在列表及当前状态");

        await dupVm.ShutdownAsync();
    }

    private static async Task VerifyPointerAsync(string output, string root, IMegaApi api, VideoPreviewResult ready, Action<bool, string> check)
    {
        var calls = 0;
        var studio = new ImportStudioViewModel(() => api, root, (_, _, _) => { calls++; return Task.FromResult(ready); }, null, (_, _, _, _) => Task.CompletedTask);
        var view = new ImportStudioView { DataContext = studio };
        var window = new Window { Width = 1120, Height = 700, Content = view };
        window.SetResourceReference(FrameworkElement.StyleProperty, "DialogWindow");
        WindowTheme.Apply(window);
        try
        {
            ThemeManager.Apply(ThemeMode.Dark); window.Show(); window.Activate();
            studio.LoadFiles(Enumerable.Range(0, 30).Select(MakeFile)); studio.LinkEntryExpanded = false; await IdleAsync(window);
            var scroll = Descendants<ScrollViewer>(view.FileList).First();
            var viewport = Descendants<ScrollContentPresenter>(scroll).First();
            var row = studio.Rows[8]; view.FileList.ScrollIntoView(row); await IdleAsync(window);
            var container = (ListBoxItem)view.FileList.ItemContainerGenerator.ContainerFromItem(row);
            var generate = Descendants<Button>(container).First(button => Equals(button.Content, "生成预览"));
            var y = generate.TranslatePoint(new(0, generate.ActualHeight / 2), viewport).Y;
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset + y - (viewport.ActualHeight - generate.ActualHeight / 2 - 4)); await IdleAsync(window);
            var before = scroll.VerticalOffset;
            check(container.TranslatePoint(new(0, container.ActualHeight), viewport).Y > viewport.ActualHeight && generate.TranslatePoint(new(0, generate.ActualHeight), viewport).Y <= viewport.ActualHeight,
                "复现窗口底部行未完整显示、操作按钮仍可见的布局");
            Preview.Capture(window, Path.Combine(output, "17-partial-row-dark.png"));
            PointerScrollGuard.SetEnabled(container, false); container.Focus(); container.BringIntoView(); await IdleAsync(window);
            check(scroll.VerticalOffset > before + 1, "关闭防护时可复现焦点使半露出行自动滚动的问题");
            view.ImportSearchBox.Focus(); scroll.ScrollToVerticalOffset(before); await IdleAsync(window); PointerScrollGuard.SetEnabled(container, true);
            await ClickAsync(generate, viewport); await WaitAsync(() => calls == 1 && row.HasPreview); await IdleAsync(window);
            check(Math.Abs(scroll.VerticalOffset - before) < 1 && calls == 1, "半露出行的鼠标按下与焦点路由保持命中目标，生成按钮只执行一次");
            await ClickAsync(generate, viewport); await WaitAsync(() => calls == 2 && !row.PreviewBusy);
            check(Math.Abs(scroll.VerticalOffset - before) < 1, "重新生成按钮同样一次点击生效，不跳转列表");
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset + 40); await IdleAsync(window);
            var checkbox = Descendants<CheckBox>(container).Single(); var included = row.Included;
            await ClickAsync(checkbox, viewport); check(row.Included != included, "统一复选框在输入路由后仍可切换文件勾选");
            var next = studio.Rows[10]; view.FileList.ScrollIntoView(next); await IdleAsync(window);
            var nextContainer = (ListBoxItem)view.FileList.ItemContainerGenerator.ContainerFromItem(next);
            scroll.ScrollToVerticalOffset(before); await IdleAsync(window);
            var nextButton = Descendants<Button>(nextContainer).First(button => Equals(button.Content, "生成预览"));
            nextButton.Focus(); await IdleAsync(window);
            check(scroll.VerticalOffset > before + 1, "键盘聚焦下方按钮仍会滚入视野，未全局禁止 BringIntoView");
            before = scroll.VerticalOffset;
            viewport.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = Mouse.MouseWheelEvent });
            await IdleAsync(window);
            var delta = scroll.VerticalOffset - before;
            check(delta > 0 && delta < nextContainer.ActualHeight && VirtualizingPanel.GetIsVirtualizing(view.FileList), "滚轮事件按像素连续移动，小于一行高度，并保留列表虚拟化");
            ThemeManager.Apply(ThemeMode.Light); window.UpdateLayout(); Preview.Capture(window, Path.Combine(output, "21-interaction-light.png"));
            SystemCommands.MaximizeWindowCommand.Execute(null, window); await IdleAsync(window);
            check(window.WindowState == WindowState.Maximized, "新标题栏最大化命令可用");
            SystemCommands.MaximizeWindowCommand.Execute(null, window); await IdleAsync(window);
            check(window.WindowState == WindowState.Normal, "新标题栏还原命令可用");
        }
        finally { window.Close(); studio.Dispose(); }
    }
    private static RemoteFile MakeFile(int index) => new($"TEST{index:0000}", "", $"视频 {index:00} · 测试文件.mp4", 1000);
    private static async Task ClickAsync(FrameworkElement target, ScrollContentPresenter viewport)
    {
        var point = target.TranslatePoint(new(target.ActualWidth / 2, target.ActualHeight / 2), viewport);
        target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent });
        target.Focus();
        DependencyObject? item = target;
        while (item is not null && item is not ListBoxItem) item = VisualTreeHelper.GetParent(item);
        (item as ListBoxItem)?.BringIntoView(); target.BringIntoView(); await IdleAsync(Window.GetWindow(target));
        DependencyObject? hit = VisualTreeHelper.HitTest(viewport, point)?.VisualHit;
        while (hit is not null && !ReferenceEquals(hit, target)) hit = VisualTreeHelper.GetParent(hit);
        if (hit is null) throw new InvalidOperationException("鼠标按下与松开之间控件离开了原命中位置。");
        if (target is Button button) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        else if (target is CheckBox checkbox)
        { var toggle = (System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.CheckBoxAutomationPeer(checkbox).GetPattern(System.Windows.Automation.Peers.PatternInterface.Toggle); toggle.Toggle(); }
        await IdleAsync(Window.GetWindow(target));
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        { var child = VisualTreeHelper.GetChild(parent, i); if (child is T match) yield return match; foreach (var descendant in Descendants<T>(child)) yield return descendant; }
    }
    private static Task IdleAsync(Window window) => window.Dispatcher.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.ApplicationIdle).Task;
    private static async Task WaitAsync(Func<bool> ready)
    { var watch = Stopwatch.StartNew(); while (!ready()) { if (watch.Elapsed > TimeSpan.FromSeconds(8)) throw new TimeoutException("等待交互验证状态超时。"); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(20); } }
    private sealed class LocalApi : IMegaApi
    {
        public Task<IReadOnlyList<RemoteFile>> ExpandAsync(MegaLink link, CancellationToken ct) => throw new NotSupportedException();
        public Task<ResolvedFile> ResolveAsync(RemoteFile file, CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed class CountingApi(Action onCall) : IMegaApi
    {
        public Task<IReadOnlyList<RemoteFile>> ExpandAsync(MegaLink link, CancellationToken ct) { onCall(); return Task.FromResult<IReadOnlyList<RemoteFile>>([]); }
        public Task<ResolvedFile> ResolveAsync(RemoteFile file, CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed class StaticExpandApi(IReadOnlyList<RemoteFile> files) : IMegaApi
    {
        public Task<IReadOnlyList<RemoteFile>> ExpandAsync(MegaLink link, CancellationToken ct) => Task.FromResult(files);
        public Task<ResolvedFile> ResolveAsync(RemoteFile file, CancellationToken ct) => throw new NotSupportedException();
    }
}
