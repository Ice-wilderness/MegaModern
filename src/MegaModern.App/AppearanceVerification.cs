using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MegaModern.Core;

namespace MegaModern.App;

internal static class AppearanceVerification
{
    public static async Task RunAsync(string output, Action<bool, string> check)
    {
        var root = Path.Combine(output, "appearance-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var store = new AppStore(root); var download = Path.Combine(root, "downloads");
        await File.WriteAllTextAsync(Path.Combine(root, "settings.json"), JsonSerializer.Serialize(new { DownloadDirectory = download, ParallelFiles = 2, Connections = 3, SpeedLimitKB = 0, ApplicationKey = "" }));
        var legacy = await store.LoadSettingsAsync();
        check(legacy.Theme == ThemeMode.System && legacy.WindowWidth == 1440 && legacy.AddWindowWidth == 1260 && legacy.CloseAction == WindowCloseAction.HideToTray && !legacy.DeleteLocalFilesOnRemove && legacy.WindowLeft is null && legacy.QueueDensity == QueueDensity.Comfortable && legacy.GroupByBatch && legacy.ClipboardWatchEnabled && legacy.EnableAnimations, "旧设置兼容新增字段，默认跟随系统、更大窗口、托盘关闭、保留文件并补齐新版工作台与界面动效默认值");
        var configured = legacy with { Theme = ThemeMode.Light, WindowWidth = 1600, WindowHeight = 1000, AddWindowWidth = 1400, AddWindowHeight = 950 };
        await store.SaveSettingsAsync(configured); check(await store.LoadSettingsAsync() == configured, "主题与两种默认窗口尺寸可持久化");

        // Task 1.1: DWM safety & Mica fallback logic
        check(!WindowTheme.TryApplyDwm(IntPtr.Zero, true, true), "无效窗口句柄调用 DWM 安全返回 false 不抛异常");
        var prevBuild = WindowTheme.OsBuildProvider; var prevTrans = WindowTheme.TransparencyEnabledProvider; var prevPreview = WindowTheme.PreviewRenderMode;
        try
        {
            WindowTheme.PreviewRenderMode = true; WindowTheme.OsBuildProvider = () => 22621; WindowTheme.TransparencyEnabledProvider = () => true;
            check(!WindowTheme.ShouldEnableMica(true), "渲染预览模式强制关闭 Mica 走纯色降级表面");
            WindowTheme.PreviewRenderMode = false; WindowTheme.OsBuildProvider = () => 19045;
            check(!WindowTheme.ShouldEnableMica(true), "Windows 10 等低版本系统自动降级禁用 Mica");
            WindowTheme.OsBuildProvider = () => 22621; WindowTheme.TransparencyEnabledProvider = () => false;
            check(!WindowTheme.ShouldEnableMica(true), "系统关闭透明效果时自动降级禁用 Mica");
            WindowTheme.TransparencyEnabledProvider = () => true;
            check(WindowTheme.ShouldEnableMica(true) && !WindowTheme.ShouldEnableMica(false), "Win11 且开启透明时主窗口启用 Mica 路径");
        }
        finally { WindowTheme.OsBuildProvider = prevBuild; WindowTheme.TransparencyEnabledProvider = prevTrans; WindowTheme.PreviewRenderMode = prevPreview; }

        // FluentMotion three-tier gate & instant bypass in preview/reduced-motion modes
        var prevMotionUser = FluentMotion.UserEnabled;
        var prevSysAnim = FluentMotion.SystemAnimationProvider;
        var prevPreviewForMotion = WindowTheme.PreviewRenderMode;
        try
        {
            FluentMotion.UserEnabled = true; FluentMotion.SystemAnimationProvider = () => true; WindowTheme.PreviewRenderMode = false;
            check(FluentMotion.ShouldAnimate, "用户开启、系统允许客户端动画且非预览截屏模式时启用 FluentMotion");
            WindowTheme.PreviewRenderMode = true;
            check(!FluentMotion.ShouldAnimate, "自动化预览截屏模式自动旁路 FluentMotion 保证单帧终态确定性");
            WindowTheme.PreviewRenderMode = false; FluentMotion.SystemAnimationProvider = () => false;
            check(!FluentMotion.ShouldAnimate, "系统无障碍关闭动画时自动旁路 FluentMotion");
            FluentMotion.SystemAnimationProvider = () => true; FluentMotion.UserEnabled = false;
            check(!FluentMotion.ShouldAnimate, "用户在偏好设置关闭动效开关时立即旁路 FluentMotion");

            var probe = new Border();
            FluentMotion.AnimateVisibility(probe, visible: true, offsetY: 12);
            check(probe.Visibility == Visibility.Visible && Math.Abs(probe.Opacity - 1.0) < 0.001, "旁路模式下进场过渡立即抵达终态不透明度与可见性");
            FluentMotion.AnimateVisibility(probe, visible: false, offsetY: 12);
            check(probe.Visibility == Visibility.Collapsed, "旁路模式下退场过渡立即收起元素");
        }
        finally { FluentMotion.UserEnabled = prevMotionUser; FluentMotion.SystemAnimationProvider = prevSysAnim; WindowTheme.PreviewRenderMode = prevPreviewForMotion; }

        // Task 1.5: Multi-monitor off-screen clamping
        var primaryArea = new Rect(0, 0, 1920, 1040);
        var secondaryArea = new Rect(1920, 0, 1920, 1040);
        var offscreen = WindowSizing.ClampToScreens(new Rect(5000, 3000, 1200, 800), [primaryArea], primaryArea, 940, 650);
        check(offscreen.Left >= primaryArea.Left && offscreen.Top >= primaryArea.Top && offscreen.Right <= primaryArea.Right && offscreen.Bottom <= primaryArea.Bottom, "断开外接屏后越界窗口坐标自动约束至主屏工作区内");
        var validSecondary = WindowSizing.ClampToScreens(new Rect(2000, 100, 1200, 800), [primaryArea, secondaryArea], primaryArea, 940, 650);
        check(validSecondary.Left == 2000 && validSecondary.Top == 100, "有效副屏窗口坐标保留原屏幕位置");

        var originalReader = ThemeManager.SystemIsDark; var originalMode = ThemeManager.Mode;
        try
        {
            ThemeManager.SystemIsDark = () => false; ThemeManager.Apply(ThemeMode.System); check(!ThemeManager.IsDark, "跟随系统可采用浅色模式");
            ThemeManager.SystemIsDark = () => true; ThemeManager.RefreshSystem(); check(ThemeManager.IsDark, "系统主题变化可更新为深色");
            ThemeManager.Apply(ThemeMode.Light);
            var notifications = 0; void CountNotification() => notifications++;
            ThemeManager.Changed += CountNotification;
            try { ThemeManager.Apply(ThemeMode.Light); ThemeManager.RefreshSystem(); check(!ThemeManager.IsDark && notifications == 0, "手动浅色不被系统深色覆盖，同配色通知不会重复刷新"); }
            finally { ThemeManager.Changed -= CountNotification; }
        }
        finally { ThemeManager.SystemIsDark = originalReader; ThemeManager.Apply(originalMode); }

        var vm = new MainViewModel(store); await vm.InitializeAsync();
        var window = new MainWindow(preview: true, viewModel: vm); window.ApplyAppearance(); window.Show(); window.UpdateLayout();
        var expectedWidth = Math.Clamp(configured.WindowWidth, window.MinWidth, Math.Max(window.MinWidth, SystemParameters.WorkArea.Width * .98));
        var expectedHeight = Math.Clamp(configured.WindowHeight, window.MinHeight, Math.Max(window.MinHeight, SystemParameters.WorkArea.Height * .98));
        check(Math.Abs(window.Width - expectedWidth) < 1 && Math.Abs(window.Height - expectedHeight) < 1 && window.Width <= SystemParameters.WorkArea.Width && window.Height <= SystemParameters.WorkArea.Height, "较大主窗口尺寸实际应用且适配可用屏幕");
        ThemeManager.Apply(ThemeMode.Light); window.UpdateLayout();
        check(((SolidColorBrush)window.Background).Color == ((SolidColorBrush)Application.Current.Resources["Background"]).Color, "已打开窗口的浅色背景跟随动态资源更新");

        // Task 1.3: Title bar maximize/restore icon sync & sidebar active icon foreground sync
        window.WindowState = WindowState.Maximized; window.UpdateLayout();
        check(Equals(window.MaximizeButton.Content, "\uE923"), "主窗口最大化时标题栏按钮同步切换为还原图标");
        window.WindowState = WindowState.Normal; window.UpdateLayout();
        check(Equals(window.MaximizeButton.Content, "\uE922"), "主窗口还原时标题栏按钮同步切回最大化图标");
        window.NavActive.IsChecked = true; window.UpdateLayout();
        var activeNavIcon = ((Grid)window.NavActive.Content).Children.OfType<TextBlock>().First();
        check(((SolidColorBrush)activeNavIcon.Foreground).Color == ((SolidColorBrush)Application.Current.Resources["Accent"]).Color, "侧栏导航项选中时图标与文字同步使用强调色高亮");

        // Verify no legacy dotted FocusVisualStyle, non-focusable ScrollViewers, :focus-visible mouse suppression & ComboBox dropdown motion
        check(!window.NavigationScroll.Focusable && window.NavigationScroll.FocusVisualStyle is null, "侧栏与页面 ScrollViewer 默认不可获焦且不显示虚线焦点外框");
        FluentMotion.SetInputModeForTesting(keyboardMode: false);
        window.NavActive.Focus(); await IdleAsync(window);
        check(!FluentMotion.GetIsKeyboardFocusVisible(window.NavActive) && window.NavActive.FocusVisualStyle is null, "鼠标点击侧栏导航项不闪现失焦即逝的焦点边框或虚线框");
        var prevPreviewForCombo = WindowTheme.PreviewRenderMode;
        var prevSysForCombo = FluentMotion.SystemAnimationProvider;
        try
        {
            WindowTheme.PreviewRenderMode = false; FluentMotion.SystemAnimationProvider = () => true;
            vm.ActiveWorkspace = WorkspaceMode.Import; window.UpdateLayout(); await IdleAsync(window);
            var minSizeCombo = window.ImportStudioHost.MinSizeBox;
            check(minSizeCombo.FocusVisualStyle is null, "ComboBox 禁用传统虚线焦点框");
            minSizeCombo.IsDropDownOpen = true; window.UpdateLayout(); await IdleAsync(window);
            var firstComboItem = (ComboBoxItem)minSizeCombo.ItemContainerGenerator.ContainerFromIndex(0);
            check(firstComboItem.FocusVisualStyle is null && minSizeCombo.IsDropDownOpen, "下拉菜单展开平滑过渡且下拉项无虚线焦点框");
            minSizeCombo.IsDropDownOpen = false; window.UpdateLayout(); await IdleAsync(window);
            vm.ActiveWorkspace = WorkspaceMode.Queue; window.UpdateLayout(); await IdleAsync(window);
        }
        finally { WindowTheme.PreviewRenderMode = prevPreviewForCombo; FluentMotion.SystemAnimationProvider = prevSysForCombo; }

        // Task 2.2: Semantic sidebar count pills, quota health bar & dual-layer file category glyphs across dark/light themes
        var activeProbe = new TransferItem { Remote = new("BADGE001", "", "demo.mp4", 1024), Destination = "demo.mp4", State = TransferState.Downloading };
        var failProbe = new TransferItem { Remote = new("BADGE002", "", "archive.7z", 1024), Destination = "archive.7z", State = TransferState.Failed };
        vm.Items.Add(activeProbe); vm.Items.Add(failProbe); vm.RefreshPreview(); window.UpdateLayout();
        check(vm.HasActiveItems && vm.HasAttentionItems && !vm.HasPausedItems && window.ActiveCountBadge.Opacity > 0.95 && window.AttentionCountBadge.Opacity > 0.95,
            "侧栏非零进行中与需要处理分类展示高亮语义胶囊徽章，零值分类自动弱化");
        vm.ReportQuota(new MegaException("配额受限", quota: true, retryAfterSeconds: 600)); window.UpdateLayout();
        check(vm.QuotaBarValue is >= 8.0 and < 100.0 && ((SolidColorBrush)vm.QuotaIndicatorBrush).Color == ((SolidColorBrush)Application.Current.Resources["Warning"]).Color,
            "配额受限倒计时期间侧栏配额卡片切换为警示色条并呈现恢复进度");
        var allCategories = new[] { FileCategory.Video, FileCategory.Audio, FileCategory.Archive, FileCategory.Document, FileCategory.Application, FileCategory.Image, FileCategory.Other };
        check(allCategories.Select(AddFileRow.CategoryGlyphFor).Distinct().Count() == 7 && activeProbe.CategoryGlyph == "\uE714" && failProbe.CategoryGlyph == "\uE7B8",
            "全部 7 种文件类别均映射差异化 Fluent 图形图标并与扩展名组合渲染");
        ThemeManager.Apply(ThemeMode.Dark); window.UpdateLayout();
        ThemeManager.Apply(ThemeMode.Light); window.UpdateLayout();
        vm.Items.Clear(); vm.RefreshPreview(); window.UpdateLayout();

        // Task 1.4: Non-blocking floating Toast does not shift TransferList layout
        var listTopBefore = window.TransferList.TranslatePoint(new Point(0, 0), window).Y;
        vm.Inform("非阻塞浮层测试", ToastSeverity.Error, sticky: true); window.UpdateLayout();
        var listTopAfter = window.TransferList.TranslatePoint(new Point(0, 0), window).Y;
        check(Math.Abs(listTopAfter - listTopBefore) < 0.5 && vm.Toasts.Any(t => t.Sticky && t.Message == "非阻塞浮层测试"), "右下角悬浮 Toast 不挤压主队列布局且支持持久错误提示");
        vm.DismissToast.Execute(vm.Toasts.Last());
        check(vm.Toasts.All(t => t.Message != "非阻塞浮层测试"), "Toast 关闭按钮可手动移除持久错误提示");
        var quickClicked = false;
        var actionToast = vm.InformWithAction("已添加下载任务", ToastSeverity.Success, "查看队列", () => quickClicked = true);
        window.UpdateLayout();
        var listTopWithActionToast = window.TransferList.TranslatePoint(new Point(0, 0), window).Y;
        actionToast.IsHovered = true;
        vm.TickToasts(6000);
        check(vm.Toasts.Contains(actionToast) && Math.Abs(actionToast.RemainingPercent - 100.0) < 0.01 && Math.Abs(listTopWithActionToast - listTopBefore) < 0.5,
            "鼠标悬停在 Toast 上时自动暂停倒计时且不挤压主队列坐标");
        actionToast.IsHovered = false;
        vm.TickToasts(1500);
        check(actionToast.RemainingPercent is > 10.0 and < 90.0, "鼠标离开 Toast 后恢复自动收起倒计时进度");
        actionToast.ActionCommand.Execute(null);
        check(quickClicked && !vm.Toasts.Contains(actionToast), "点击 Toast 上下文快捷动作按钮立即执行回调并收起提示");
        var prevPreviewForToastAnim = WindowTheme.PreviewRenderMode;
        ToastMessage? smoothToast = null;
        try
        {
            WindowTheme.PreviewRenderMode = false;
            smoothToast = vm.InformWithAction("流畅进度条验证", ToastSeverity.Info, "查看", () => { });
            window.UpdateLayout(); await IdleAsync(window);
            var toastContainer = window.ToastHost.ItemContainerGenerator.ContainerFromItem(smoothToast);
            var countdownFill = toastContainer is null ? null : FindDescendantByName<Border>(toastContainer, "CountdownFill");
            check(countdownFill is not null && SmoothProgress.IsCountdownAnimating(countdownFill) && !SmoothProgress.IsCountdownPaused(countdownFill),
                "非预览模式下通知倒计时条由原生合成线程线性动画平滑驱动");
            vm.SetToastHovered(smoothToast, true);
            check(countdownFill is not null && SmoothProgress.IsCountdownPaused(countdownFill),
                "鼠标悬停在通知卡片上时倒计时动画即时无缝暂停");
            vm.SetToastHovered(smoothToast, false);
            check(countdownFill is not null && SmoothProgress.IsCountdownAnimating(countdownFill) && !SmoothProgress.IsCountdownPaused(countdownFill),
                "鼠标离开通知卡片后倒计时动画无缝恢复继续运行");
            WindowTheme.PreviewRenderMode = true;
            vm.DismissToast.Execute(smoothToast);
            window.UpdateLayout(); await IdleAsync(window);
            check(countdownFill is not null && !SmoothProgress.IsCountdownAnimating(countdownFill),
                "通知关闭移除后自动停止并释放倒计时动画时钟");
        }
        finally
        {
            WindowTheme.PreviewRenderMode = prevPreviewForToastAnim;
            if (smoothToast is not null && vm.Toasts.Contains(smoothToast)) vm.DismissToast.Execute(smoothToast);
        }
        window.Activate(); window.SearchBox.Focus(); window.SearchBox.Text = ""; window.UpdateLayout(); await IdleAsync(window);
        var watermark = (TextBlock)window.SearchBox.Template.FindName("Watermark", window.SearchBox);
        check(window.SearchBox.IsKeyboardFocusWithin && watermark.Visibility == Visibility.Collapsed, "搜索框获焦后隐藏提示文字，光标不叠加提示");
        window.SearchBox.Text = "测试"; window.UpdateLayout();
        var caret = window.SearchBox.GetRectFromCharacterIndex(0);
        check(caret.X is >= 8 and < 22, "输入文字保留正常内边距，不重复叠加边距");
        window.SearchBox.Text = ""; Keyboard.ClearFocus(); await IdleAsync(window);
        check(watermark.Visibility == Visibility.Visible, "搜索框为空且失焦时恢复提示");
        // Phase 4: Embedded PreferencesView instant theme switch, stepper bounds, reset window layout & v0.8.1 legacy settings upgrade
        vm.ActiveWorkspace = WorkspaceMode.Preferences; window.UpdateLayout();
        window.Preferences.IsThemeDark = true; await IdleAsync(window);
        check(ThemeManager.IsDark && vm.Settings.Theme == ThemeMode.Dark, "内嵌偏好设置主题分段开关即时生效并自动持久化");
        await window.Preferences.SetEnableAnimationsAsync(false); await IdleAsync(window);
        check(!FluentMotion.UserEnabled && !vm.Settings.EnableAnimations && !(await store.LoadSettingsAsync()).EnableAnimations && window.PreferencesHost.EnableAnimationsSwitch.IsChecked == false, "界面过渡与微动效拨动开关关闭后即时更新门控并落盘持久化");
        await window.Preferences.SetEnableAnimationsAsync(true); await IdleAsync(window);
        check(FluentMotion.UserEnabled && vm.Settings.EnableAnimations && window.PreferencesHost.EnableAnimationsSwitch.IsChecked == true, "重新开启界面动效拨动开关后门控同步恢复");
        var prevPreviewForShimmer = WindowTheme.PreviewRenderMode;
        var prevSysForShimmer = FluentMotion.SystemAnimationProvider;
        try
        {
            WindowTheme.PreviewRenderMode = false; FluentMotion.SystemAnimationProvider = () => true;
            vm.ActiveWorkspace = WorkspaceMode.Queue; window.UpdateLayout(); await IdleAsync(window);
            SmoothProgress.SetIsShimmerActive(window.OverallBar, true);
            check(SmoothProgress.IsRunningShimmer(window.OverallBar), "活跃校验/修复阶段在可见状态下启动流光动画");
            vm.ActiveWorkspace = WorkspaceMode.Preferences; window.UpdateLayout(); await IdleAsync(window);
            check(!SmoothProgress.IsRunningShimmer(window.OverallBar), "切离工作区隐藏进度条后自动挂起流光动画避免后台空转");
        }
        finally { SmoothProgress.SetIsShimmerActive(window.OverallBar, false); WindowTheme.PreviewRenderMode = prevPreviewForShimmer; FluentMotion.SystemAnimationProvider = prevSysForShimmer; }
        await window.Preferences.SetParallelFilesAsync(5);
        check(vm.Settings.ParallelFiles == 5 && !window.Preferences.CanIncreaseParallel && window.Preferences.CanDecreaseParallel, "步进器在边界值 5 时禁用增加按钮防止越界");
        await window.Preferences.SetParallelFilesAsync(6);
        check(window.Preferences.HasValidationError && vm.Settings.ParallelFiles == 5, "越界并行数被拦截并保留原有效值");
        await window.Preferences.ApplySpeedLimitTextAsync("5120");
        check(vm.Settings.SpeedLimitKB == 5120 && window.Preferences.SpeedSummary.Contains("5 MB/s"), "限速设置即时校验生效");
        window.Width = 1000; window.Height = 700;
        await window.Preferences.ResetWindowLayoutAsync();
        check(vm.Settings.WindowWidth == 1440 && vm.Settings.WindowHeight == 900 && !vm.Settings.StartMaximized && vm.Settings.WindowLeft is null, "一键重置窗口布局恢复默认尺寸并清空自定义坐标");
        var v081Store = new AppStore(Path.Combine(root, "v081-upgrade"));
        Directory.CreateDirectory(v081Store.Root);
        await File.WriteAllTextAsync(Path.Combine(v081Store.Root, "settings.json"), JsonSerializer.Serialize(new
        {
            DownloadDirectory = download, ParallelFiles = 4, Connections = 6, SpeedLimitKB = 2048, ApplicationKey = "APPKEY",
            Theme = 2, WindowWidth = 1440, WindowHeight = 900, StartMaximized = false, AddWindowWidth = 1260, AddWindowHeight = 860, AddStartMaximized = false,
            DeleteLocalFilesOnRemove = true, CloseAction = 1, PreviewConcurrency = 4, PreviewConnections = 5
        }));
        var upgraded = await v081Store.LoadSettingsAsync();
        check(upgraded.ParallelFiles == 4 && upgraded.Connections == 6 && upgraded.SpeedLimitKB == 2048 && upgraded.DeleteLocalFilesOnRemove && upgraded.CloseAction == WindowCloseAction.Exit && upgraded.PreviewConcurrency == 4 && upgraded.PreviewConnections == 5 && upgraded.QueueDensity == QueueDensity.Comfortable && upgraded.GroupByBatch && upgraded.ClipboardWatchEnabled,
            "v0.8.1 旧版 settings.json 无损加载并补齐全部新增工作台偏好默认值");

        // Regression: MainWindow constructed before InitializeAsync must still sync loaded DownloadDirectory & Preferences updates to ImportStudio
        var earlyVm = new MainViewModel(v081Store);
        var earlyWindow = new MainWindow(preview: true, viewModel: earlyVm);
        await earlyVm.InitializeAsync();
        check(earlyVm.ImportStudio.DirectoryPath == download && earlyVm.ImportStudio.PreviewConcurrency == 4, "启动顺序先构造窗口再加载配置时，新建下载保存目录与默认下载目录保持一致");
        var customDir = Path.Combine(root, "custom-dl");
        await earlyWindow.Preferences.ApplyDownloadDirectoryAsync(customDir);
        check(earlyVm.ImportStudio.DirectoryPath == Path.GetFullPath(customDir), "在偏好设置修改默认下载目录后，新建下载保存目录立即同步更新");
        await earlyWindow.ClosePreviewAsync();
        await window.ClosePreviewAsync();

        var progress = new MainViewModel(new AppStore(Path.Combine(root, "progress")));
        progress.Items.Add(new TransferItem { Remote = new("TEST0001", "", "a.bin", 100), Destination = "local-a", Completed = 50, State = TransferState.Downloading, Speed = 10 });
        progress.Items.Add(new TransferItem { Remote = new("TEST0002", "", "b.bin", 900), Destination = "local-b", State = TransferState.Queued });
        check(Math.Abs(progress.OverallProgress - 5) < .001 && progress.OverallEta.Contains("2 分钟") && progress.TaskbarProgressState == System.Windows.Shell.TaskbarItemProgressState.Normal && Math.Abs(progress.TaskbarProgressValue - 0.05) < 0.001, "总进度按文件字节加权，任务栏同步正常进度");
        progress.Items[0].State = TransferState.Paused; progress.Items[1].State = TransferState.Paused;
        check(progress.OverallEta.Contains("暂停") && progress.TaskbarProgressState == System.Windows.Shell.TaskbarItemProgressState.Paused, "全部暂停时任务栏切换为黄色暂停态");
        progress.Items[1].State = TransferState.Quota;
        check(progress.TaskbarProgressState == System.Windows.Shell.TaskbarItemProgressState.Error, "存在配额等待或失败任务时任务栏切换为红色异常态");
        foreach (var item in progress.Items) { item.Completed = item.Remote.Size; item.State = TransferState.Verifying; }
        check(progress.OverallProgress < 100 && progress.OverallEta.Contains("校验") && progress.TaskbarProgressState == System.Windows.Shell.TaskbarItemProgressState.Normal, "字节传完但校验未结束时不冒充全部完成");
        foreach (var item in progress.Items) item.State = TransferState.Completed;
        check(progress.OverallProgress == 100 && progress.OverallEta == "全部完成" && progress.TaskbarProgressState == System.Windows.Shell.TaskbarItemProgressState.None, "所有文件验证完成后总进度才到百分之百且清除任务栏进度"); await progress.ShutdownAsync();

        var key = MegaCrypto.Encode(new byte[32]);
        var files = new[] { MakeFile("TEST0001", "video.MP4"), MakeFile("TEST0002", "clip.mkv"), MakeFile("TEST0003", "song.flac"), MakeFile("TEST0004", "bundle.7z"), MakeFile("TEST0005", "guide.pdf"), MakeFile("TEST0006", "app.exe"), MakeFile("TEST0007", "photo.jpg"), MakeFile("TEST0008", "unknown.data") };
        RemoteFile MakeFile(string handle, string name) => new(handle, key, name, 1000);
        var sampleFolder = Directory.GetDirectories(Path.GetFullPath(Path.Combine(output, "..", "tests")), "run-*").Where(path => System.IO.File.Exists(Path.Combine(path, "synthetic-frame-0.jpg"))).OrderByDescending(Directory.GetLastWriteTimeUtc).First();
        var jpeg = await System.IO.File.ReadAllBytesAsync(Path.Combine(sampleFolder, "synthetic-frame-0.jpg"));
        var ready = new VideoPreviewResult(60, [new(3, jpeg)], 1024);
        var fakeApi = new NoNetworkApi();
        var studio = new ImportStudioViewModel(() => fakeApi, download, (_, _, _) => Task.FromResult(ready), null, (_, _, _, _) => Task.CompletedTask);
        studio.LoadFiles(files);
        check(studio.Categories.Single(category => category.Category == FileCategory.Video).Count == 2 && studio.Categories.Where(category => category.Category is not (FileCategory.All or FileCategory.Video)).All(category => category.Count == 1),
            "按扩展名自动识别视频、音频、压缩包、文档、应用、图片与其他类型");
        studio.SelectedCategory = FileCategory.Video;
        studio.SelectNoneVisible();
        check(studio.FilesView.Cast<AddFileRow>().Count() == 2 && studio.Rows.Where(row => row.IsVideo).All(row => !row.Included) && studio.Rows.Where(row => !row.IsVideo).All(row => row.Included), "分类筛选与选择仅影响本类文件");
        studio.SelectAllVisible();
        await studio.GenerateFirstVideoPreviewAsync(); var previewed = studio.Rows.First(row => row.IsVideo);
        check(previewed.HasPreview && studio.CanImport && studio.LastSubmittedFiles.Count == 0, "后台预览结果可查看，仍需确认后才提交下载");
        var lightboxRow = (AddFileRow?)null;
        studio.OpenLightboxRequested += (row, _) => lightboxRow = row;
        studio.RequestLightbox(previewed, 0);
        check(ReferenceEquals(lightboxRow, previewed), "点击预览帧可复用已生成结果在页内灯箱打开");
        studio.RemoveRows([previewed]); check(studio.Rows.Count == 7 && studio.Rows.Count(row => row.IsVideo) == 1, "可单独移除一个文件");
        studio.RemoveVisible();
        check(studio.Rows.Count == 6 && studio.Rows.All(row => !row.IsVideo), "移除本类只移除当前分类文件"); studio.Dispose();

        var active = 0; var maximum = 0; var calls = 0; var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var batch = new ImportStudioViewModel(() => fakeApi, download, async (_, _, ct) =>
        {
            calls++; maximum = Math.Max(maximum, ++active);
            try { await release.Task.WaitAsync(ct); return ready; } finally { active--; }
        }, null, (_, _, _, _) => Task.CompletedTask);
        batch.LoadFiles([files[0], files[1], MakeFile("TEST0009", "third.mp4")]);
        var work = batch.Rows.Select(batch.QueuePreviewAsync).ToArray(); await WaitAsync(() => active == 2);
        check(maximum == 2 && batch.CanImport && batch.HasVisibleRows && ReferenceEquals(work[0], batch.QueuePreviewAsync(batch.Rows[0])), "批量预览最多两个视频并行，不锁定列表与下载确认，也不重复排队");
        batch.RemoveRows([batch.Rows[2]]); await work[2]; check(calls == 2, "移除排队文件会取消任务，不读取其数据");
        batch.ClearList(); await Task.WhenAll(work); release.TrySetResult();
        check(active == 0 && batch.Rows.Count == 0 && batch.LastSubmittedFiles.Count == 0, "清空列表取消正在生成的预览，迟到结果不会重新填回列表"); batch.Dispose();
    }
    private static T? FindDescendantByName<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed && typed.Name == name) return typed;
            var nested = FindDescendantByName<T>(child, name);
            if (nested is not null) return nested;
        }
        return null;
    }
    private static Task IdleAsync(Window window) => window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;
    private static async Task WaitAsync(Func<bool> ready)
    { var watch = Stopwatch.StartNew(); while (!ready()) { if (watch.Elapsed > TimeSpan.FromSeconds(8)) throw new TimeoutException("等待界面状态超时。"); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(20); } }
    private sealed class NoNetworkApi : IMegaApi
    {
        public Task<IReadOnlyList<RemoteFile>> ExpandAsync(MegaLink link, CancellationToken ct) => throw new NotSupportedException("测试不访问网络。");
        public Task<ResolvedFile> ResolveAsync(RemoteFile file, CancellationToken ct) => throw new NotSupportedException("测试不访问网络。");
    }
}
