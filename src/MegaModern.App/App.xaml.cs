using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MegaModern.Core;

namespace MegaModern.App;

public partial class App : Application
{
    private Mutex? singleInstance;
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ThemeManager.Apply(global::MegaModern.App.ThemeMode.System);
        var renderPreviewDir = e.Args is ["--render-preview", var previewDir] ? previewDir : null;
        DispatcherUnhandledException += (_, args) =>
        {
            if (renderPreviewDir is not null)
            {
                File.WriteAllText(Path.Combine(renderPreviewDir, "render-error.txt"), args.Exception.ToString());
                args.Handled = true;
                Shutdown(1);
                return;
            }
            MessageWindow.ShowMessage(UserText.Compact(args.Exception.Message), "MegaModern 遇到问题");
            args.Handled = true;
        };
        if (renderPreviewDir is not null)
        {
            try
            {
                await Preview.RenderAsync(renderPreviewDir);
                Shutdown(0);
            }
            catch (Exception ex) { File.WriteAllText(Path.Combine(renderPreviewDir, "render-error.txt"), ex.ToString()); Shutdown(1); }
            return;
        }
        var updatedFrom = ParseUpdatedFromArg(e.Args);
        var updateFailed = e.Args.Contains("--update-failed", StringComparer.OrdinalIgnoreCase);
        var created = AcquireSingleInstanceMutex(waitForPreviousExit: updatedFrom is not null || updateFailed);
        if (!created) { MessageWindow.ShowMessage("MegaModern 已经在运行，请切换到已有窗口。", "MegaModern"); Shutdown(); return; }
        var window = new MainWindow(); MainWindow = window;
        await window.ViewModel.InitializeAsync();
        window.ApplyAppearance();
        window.Show();
        UpdateInstaller.CleanupOldStaging(Path.Combine(window.ViewModel.DataDirectory, "updates"));
        if (updatedFrom is not null)
            window.ViewModel.Inform($"已成功从 {updatedFrom} 更新至 {window.ViewModel.AppVersionText}。", ToastSeverity.Success);
        else if (updateFailed)
            window.ViewModel.Inform("自动更新未能完成，已安全回滚至原版本，可在数据目录 updates\\last-update.log 查看原因。", ToastSeverity.Warning, sticky: true);
        if (window.ViewModel.Settings.AutoCheckUpdates)
            _ = ScheduleStartupUpdateCheckAsync(window.ViewModel);
    }
    private bool AcquireSingleInstanceMutex(bool waitForPreviousExit)
    {
        var deadline = waitForPreviousExit ? DateTime.UtcNow.AddSeconds(5) : DateTime.UtcNow;
        while (true)
        {
            var candidate = new Mutex(true, @"Local\MegaModern.Desktop.v1", out var created);
            if (created) { singleInstance = candidate; return true; }
            candidate.Dispose();
            if (DateTime.UtcNow >= deadline) return false;
            Thread.Sleep(150);
        }
    }
    private static string? ParseUpdatedFromArg(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
            if (args[i].Equals("--updated-from", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(args[i + 1]))
                return args[i + 1].Trim();
        return null;
    }
    private static async Task ScheduleStartupUpdateCheckAsync(MainViewModel viewModel)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            await viewModel.Updater.CheckAsync(silent: true);
        }
        catch { }
    }
    protected override void OnExit(ExitEventArgs e) { singleInstance?.Dispose(); base.OnExit(e); }
}

internal static class WindowTheme
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaSystemBackdropType = 38;
    private const int DwmwcpRound = 2;
    private const int DwmsbtNone = 1;
    private const int DwmsbtMainWindow = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr handle, ref Margins margins);

    internal static bool PreviewRenderMode { get; set; }
    internal static Func<int> OsBuildProvider { get; set; } = () => Environment.OSVersion.Version.Build;
    internal static Func<bool> TransparencyEnabledProvider { get; set; } = ReadSystemTransparency;

    private static readonly DependencyProperty MicaActiveProperty = DependencyProperty.RegisterAttached(
        "MicaActive", typeof(bool), typeof(WindowTheme), new PropertyMetadata(false));

    internal static bool IsMicaActive(Window window) => (bool)window.GetValue(MicaActiveProperty);

    internal static bool ShouldEnableMica(bool allowMica) =>
        allowMica && !PreviewRenderMode && OsBuildProvider() >= 22621 && TransparencyEnabledProvider();

    internal static bool TryApplyDwm(IntPtr handle, bool isDark, bool allowMica)
    {
        if (handle == IntPtr.Zero) return false;
        try
        {
            var dark = isDark ? 1 : 0;
            _ = DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));

            if (OsBuildProvider() >= 22000)
            {
                var corner = DwmwcpRound;
                _ = DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref corner, sizeof(int));
            }

            if (ShouldEnableMica(allowMica))
            {
                var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                var extendResult = DwmExtendFrameIntoClientArea(handle, ref margins);
                var backdrop = DwmsbtMainWindow;
                var backdropResult = DwmSetWindowAttribute(handle, DwmwaSystemBackdropType, ref backdrop, sizeof(int));
                if (extendResult == 0 && backdropResult == 0) return true;
            }

            if (OsBuildProvider() >= 22621)
            {
                var none = DwmsbtNone;
                _ = DwmSetWindowAttribute(handle, DwmwaSystemBackdropType, ref none, sizeof(int));
            }
            return false;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or SEHException or ExternalException)
        {
            return false;
        }
    }

    public static void Apply(Window window, bool allowMica = false)
    {
        DialogChrome.Initialize();
        void Update()
        {
            var handle = new WindowInteropHelper(window).Handle;
            var mica = TryApplyDwm(handle, ThemeManager.IsDark, allowMica);
            window.SetValue(MicaActiveProperty, mica);
            if (mica)
                window.Background = Brushes.Transparent;
            else
                window.SetResourceReference(Window.BackgroundProperty, "Background");
        }
        HwndSource? source = null;
        IntPtr Hook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message is 0x001A or 0x031A)
            {
                ThemeManager.RefreshSystem();
                Update();
            }
            return IntPtr.Zero;
        }
        window.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            source = HwndSource.FromHwnd(handle);
            source?.AddHook(Hook);
            Update();
        };
        ThemeManager.Changed += Update;
        window.Closed += (_, _) => { ThemeManager.Changed -= Update; source?.RemoveHook(Hook); };
    }

    private static bool ReadSystemTransparency()
    {
        try { return Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1) is int value && value != 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }
}

internal static class Preview
{
    // Only self-authored UI is started; no original binary, stored queue or network is accessed.
    public static async Task RenderAsync(string directory)
    {
        var previousPreviewMode = WindowTheme.PreviewRenderMode;
        WindowTheme.PreviewRenderMode = true;
        try
        {
            await RenderCoreAsync(directory);
        }
        finally { WindowTheme.PreviewRenderMode = previousPreviewMode; }
    }

    private static async Task RenderCoreAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        File.Delete(Path.Combine(directory, "render-error.txt"));
        File.Delete(Path.Combine(directory, "result.txt"));
        var bindingErrors = new BindingErrorListener();
        System.Diagnostics.PresentationTraceSources.DataBindingSource.Listeners.Add(bindingErrors);
        System.Diagnostics.PresentationTraceSources.DataBindingSource.Switch.Level = System.Diagnostics.SourceLevels.Error;
        ThemeManager.Apply(ThemeMode.Dark);
        var window = new MainWindow(preview: true);
        window.Show(); window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Capture(window, Path.Combine(directory, "01-empty.png"));
        var vm = window.ViewModel;
        var examples = new[]
        {
            ("旅行摄影集 · 京都.zip", 2_840_000_000L, 1_740_000_000L, TransferState.Downloading, 21_400_000d),
            ("产品设计参考资料.pdf", 138_000_000L, 138_000_000L, TransferState.Verifying, 0d),
            ("开源工具与文档.zip", 760_000_000L, 260_000_000L, TransferState.Paused, 0d)
        };
        foreach (var (name, size, completed, state, speed) in examples)
            vm.Items.Add(new TransferItem { Remote = new("PREVIEW1", "", name, size), Destination = Path.Combine("C:\\Downloads", name), State = state, Completed = completed, Verification = 72, Speed = speed });
        vm.SeedPreviewSpeedHistory([2_100_000, 4_800_000, 9_500_000, 14_200_000, 12_800_000, 17_600_000, 21_400_000, 19_200_000, 23_100_000, 20_400_000, 22_000_000, 21_400_000]);
        vm.Inform("界面预览 · 以下任务仅用于展示布局，不会发起下载。");
        vm.RefreshPreview();
        window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Capture(window, Path.Combine(directory, "02-queue-preview.png"));
        window.Width = 940; window.Height = 650; window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var navigationBottom = window.NavigationScroll.TranslatePoint(new Point(0, window.NavigationScroll.ActualHeight), window).Y;
        if (navigationBottom > window.QuotaPanel.TranslatePoint(new Point(), window).Y + 1) throw new InvalidOperationException("最小窗口的导航与配额卡片重叠。");
        Capture(window, Path.Combine(directory, "03-compact.png"));
        window.Width = 1210; window.Height = 810;
        vm.Items[0].State = TransferState.Repairing; vm.Items[0].Verification = 35; vm.Items[0].ActivityDetail = "优先复核分块 5/6（曾发生断流），已替换 1 个差异块";
        vm.RefreshPreview(); window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Capture(window, Path.Combine(directory, "06-repair-preview.png"));
        // Capture embedded Import Studio (empty, filmstrip list, studio split, lightbox, dark & light)
        vm.DismissNotice.Execute(null);
        window.OpenAdd();
        window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Capture(window, Path.Combine(directory, "04-add.png"));

        var fixtureRoot = Path.GetFullPath(Path.Combine(directory, "..", "tests"));
        var synthetic = Directory.GetDirectories(fixtureRoot, "run-*").Where(p => File.Exists(Path.Combine(p, "synthetic-frame-0.jpg"))).OrderByDescending(Directory.GetLastWriteTimeUtc).First();
        var videoFrames = new List<MegaModern.Core.PreviewFrame>();
        foreach (var (i, seconds) in new[] { (0, 3d), (1, 13.8), (2, 24.6), (3, 35.4), (4, 46.2), (5, 57d) })
            videoFrames.Add(new(seconds, await File.ReadAllBytesAsync(Path.Combine(synthetic, $"synthetic-frame-{i}.jpg"))));
        using var videoMetrics = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(synthetic, "video-preview-result.json")));
        var videoBytes = videoMetrics.RootElement.GetProperty("NetworkBytes").GetInt64();
        var previewResult = new MegaModern.Core.VideoPreviewResult(60, videoFrames, videoBytes);

        var studio = vm.ImportStudio;
        studio.LoadFiles([
            new("PREVIEW1", "", "色彩测试视频 · 布局展示.mp4", 44_859_084, "FOLD1", "旅行影像/精选"),
            new("PREVIEW2", "", "素材使用说明.pdf", 123_456, "FOLD1", "文档资料"),
            new("PREVIEW3", "", "轻音乐.flac", 26_000_000, "FOLD1", "旅行影像/配乐"),
            new("PREVIEW4", "", "参考素材.zip", 88_000_000, "FOLD1", "文档资料"),
            new("PREVIEW5", "", "工具安装包.exe", 20_000_000)
        ]);
        studio.LinkEntryExpanded = false;
        studio.Rows[0].Result = previewResult;
        studio.Rows[0].PreviewBytes = videoBytes;
        studio.Rows[0].PreviewStatus = "完成 · 6 张截图";
        studio.StatusText = "界面预览 · 截图来自本地生成的测试视频，不是用户文件。";
        studio.FocusedRow = studio.Rows[0];
        window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Capture(window, Path.Combine(directory, "07-video-preview.png"));

        studio.ViewLayout = ImportViewLayout.Studio;
        window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Capture(window, Path.Combine(directory, "09-gallery-dark.png"));

        window.Lightbox.Open(studio.Rows[0], 1);
        window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Capture(window, Path.Combine(directory, "32-lightbox-dark.png"));
        window.Lightbox.Close();

        ThemeManager.Apply(ThemeMode.Light);
        window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Capture(window, Path.Combine(directory, "10-gallery-light.png"));

        studio.ViewLayout = ImportViewLayout.List;
        studio.NavMode = ImportNavMode.FolderTree;
        window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Capture(window, Path.Combine(directory, "11-add-light.png"));

        studio.NavMode = ImportNavMode.Categories;
        vm.ActiveWorkspace = WorkspaceMode.Queue;
        window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Capture(window, Path.Combine(directory, "12-main-light.png"));

        var previousStates = vm.Items.Select(item => item.State).ToArray(); vm.Items[0].State = TransferState.Downloading; vm.Items[2].State = TransferState.Queued;
        vm.RefreshPreview(); window.UpdateLayout(); Capture(window, Path.Combine(directory, "13-overall-progress.png"));
        for (var i = 0; i < previousStates.Length; i++) vm.Items[i].State = previousStates[i];

        ThemeManager.Apply(ThemeMode.Dark);
        vm.ActiveWorkspace = WorkspaceMode.Import;
        window.Width = 940; window.Height = 700; window.UpdateLayout();
        Capture(window, Path.Combine(directory, "08-video-compact.png"));
        studio.ClearList();
        vm.ActiveWorkspace = WorkspaceMode.Queue;
        window.Width = 1280; window.Height = 820;

        vm.ActiveWorkspace = WorkspaceMode.Preferences;
        ThemeManager.Apply(ThemeMode.Dark);
        window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Capture(window, Path.Combine(directory, "05-settings.png"));
        ThemeManager.Apply(ThemeMode.Light);
        window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Capture(window, Path.Combine(directory, "14-settings-light.png"));
        window.Width = 940; window.Height = 650;
        window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Capture(window, Path.Combine(directory, "33-settings-narrow.png"));
        window.Width = 1280; window.Height = 820;
        vm.ActiveWorkspace = WorkspaceMode.Queue;
        ThemeManager.Apply(ThemeMode.Dark);
        window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        await UiVerification.RunAsync(directory, vm);
        if (bindingErrors.Errors.Count > 0) throw new InvalidOperationException("WPF 数据绑定错误：" + string.Join("\n", bindingErrors.Errors));
        System.Diagnostics.PresentationTraceSources.DataBindingSource.Listeners.Remove(bindingErrors);
        await window.ClosePreviewAsync();
        File.WriteAllText(Path.Combine(directory, "result.txt"), "通过：主窗口、最小布局、新建下载、截图查看及深浅主题设置已渲染，界面回归通过。未访问真实 MEGA、用户下载文件或实际队列；仅读取 Windows 应用配色，不修改系统设置。");
    }
    internal static void Capture(Window window, string path)
    {
        var dpi = VisualTreeHelper.GetDpi(window);
        var image = new RenderTargetBitmap((int)(window.ActualWidth * dpi.DpiScaleX), (int)(window.ActualHeight * dpi.DpiScaleY), 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        image.Render(window); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(path); encoder.Save(stream);
    }
}
