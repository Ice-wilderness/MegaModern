using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MegaModern.Core;

namespace MegaModern.App;

internal static class PreviewBrowserVerification
{
    public static async Task RunAsync(string output, Action<bool, string> check)
    {
        var root = Path.Combine(output, "browser-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var store = new AppStore(Path.Combine(root, "settings"));
        await File.WriteAllTextAsync(Path.Combine(root, "old-settings.json"), "{\"DownloadDirectory\":\"C:\\\\Downloads\"}");
        Directory.CreateDirectory(store.Root); File.Copy(Path.Combine(root, "old-settings.json"), Path.Combine(store.Root, "settings.json"));
        check((await store.LoadSettingsAsync()).PreviewConnections == 3, "旧设置缺少单视频连接数时默认 3 条，保持兼容");
        var config = new AppSettings(root, Theme: ThemeMode.Light, PreviewConcurrency: 2, PreviewConnections: 8);
        await store.SaveSettingsAsync(config);
        check((await store.LoadSettingsAsync()).PreviewConnections == 8, "单视频读取连接数可保存并重新读取");
        foreach (var invalid in new[] { 0, 9 })
        {
            await store.SaveSettingsAsync(config with { PreviewConnections = invalid }); var rejected = false;
            try { await store.LoadSettingsAsync(); } catch (IOException) { rejected = true; }
            check(rejected, $"设置文件拒绝单视频读取连接数 {invalid}");
        }
        await store.SaveSettingsAsync(config);
        var settingsVm = new MainViewModel(store, () => new LocalApi()); await settingsVm.InitializeAsync();
        var prefVm = new PreferencesViewModel(settingsVm, () => { });
        await prefVm.SetPreviewConnectionsAsync(0);
        var invalidLow = prefVm.HasValidationError && prefVm.ValidationError.Contains("1–8");
        await prefVm.SetPreviewConnectionsAsync(9);
        var invalidHigh = prefVm.HasValidationError && prefVm.ValidationError.Contains("1–8");
        await prefVm.SetPreviewConnectionsAsync(6);
        await prefVm.SetPreviewConcurrencyAsync(4);
        check(invalidLow && invalidHigh && settingsVm.Settings.PreviewConnections == 6 && settingsVm.Settings.PreviewConcurrency == 4 && settingsVm.Settings.Connections == config.Connections,
            "内嵌偏好界面校验并保存预览连接数，独立于批量并发和下载连接数");
        await settingsVm.ShutdownAsync();
        var reopened = new MainViewModel(store, () => new LocalApi()); await reopened.InitializeAsync();
        check(reopened.Settings.PreviewConnections == 6 && reopened.Settings.PreviewConcurrency == 4, "偏好经实际保存路径持久化，重新启动仍保留预览连接数"); await reopened.ShutdownAsync();
        var prefHost = new MainWindow(preview: true, viewModel: settingsVm);
        ThemeManager.Apply(ThemeMode.Light); settingsVm.ActiveWorkspace = WorkspaceMode.Preferences; prefHost.Show(); await IdleAsync(prefHost);
        Preview.Capture(prefHost, Path.Combine(output, "27-preview-connections-light.png")); prefHost.Close();

        // Phase 3 Media Import Studio: embedded workspace persistence, folder tree tri-state, filters, filmstrip scrubbing, split studio keyboard flow, in-page Lightbox
        var sampleFolder = Directory.GetDirectories(Path.GetFullPath(Path.Combine(output, "..", "tests")), "run-*")
            .Where(path => File.Exists(Path.Combine(path, "synthetic-frame-0.jpg"))).OrderByDescending(Directory.GetLastWriteTimeUtc).First();
        var frames = new List<PreviewFrame>();
        for (var i = 0; i < 6; i++) frames.Add(new(i * 9 + 3, await File.ReadAllBytesAsync(Path.Combine(sampleFolder, $"synthetic-frame-{i}.jpg"))));
        var ready = new VideoPreviewResult(60, frames, 1024 * 1024);

        var studioVm = new MainViewModel(new AppStore(Path.Combine(root, "studio-state")), () => new LocalApi());
        await studioVm.InitializeAsync();
        var main = new MainWindow(preview: true, viewModel: studioVm);
        try
        {
            ThemeManager.Apply(ThemeMode.Dark);
            main.Show(); main.OpenAdd(); await IdleAsync(main);
            var studio = studioVm.ImportStudio;
            studio.LoadFiles([
                new("ST0001", "", "视频 01 · 大片.mp4", 600_000_000, "FLD1", "系列A/正片"),
                new("ST0002", "", "视频 02 · 花絮.mp4", 150_000_000, "FLD1", "系列A/花絮"),
                new("ST0003", "", "视频 03 · 预告.mp4", 20_000_000, "FLD1", "系列B"),
                new("ST0004", "", "说明文档.pdf", 5_000_000, "FLD1", "系列B")
            ]);
            studio.LinkEntryExpanded = false;
            studio.Rows[0].Result = ready; studio.Rows[0].PreviewStatus = "完成 · 6 张截图";
            studio.Rows[1].Result = ready; studio.Rows[1].PreviewStatus = "完成 · 6 张截图";
            studio.Rows[2].Result = ready; studio.Rows[2].PreviewStatus = "完成 · 6 张截图";

            // Workspace switch preserves parsed rows & selection
            studioVm.ActiveWorkspace = WorkspaceMode.Queue; await IdleAsync(main);
            studioVm.ActiveWorkspace = WorkspaceMode.Import; await IdleAsync(main);
            check(studio.Rows.Count == 4 && studio.Rows[0].CanViewPreview, "在下载队列与内嵌导入工作区之间切换时完整保留已解析列表与预览结果");

            // Folder tree tri-state cascading check
            studio.NavMode = ImportNavMode.FolderTree;
            var rootNode = studio.FolderTree.Single();
            var seriesA = rootNode.Children.Single(c => c.Name == "系列A");
            seriesA.IsChecked = false;
            check(!studio.Rows[0].Included && !studio.Rows[1].Included && studio.Rows[2].Included && rootNode.IsChecked is null,
                "目录树取消子文件夹同步取消其全部子文件，父节点自动呈现半选态");
            seriesA.IsChecked = true;
            check(studio.Rows.All(r => r.Included) && rootNode.IsChecked == true, "目录树重新勾选子文件夹恢复全选态");
            studio.NavMode = ImportNavMode.Categories;

            // Tri-state SelectAll header & Shift-range selection check
            check(studio.AllVisibleSelected == true, "初始全选时三态全选复选框为勾选状态");
            studio.AllVisibleSelected = false;
            check(studio.AllVisibleSelected == false && studio.SelectedVisibleCount == 0, "点击三态全选复选框可一键取消当前全选");
            studio.ApplyRangeSelection(studio.Rows[0], studio.Rows[2], true);
            check(studio.Rows[0].Included && studio.Rows[1].Included && studio.Rows[2].Included && !studio.Rows[3].Included && studio.AllVisibleSelected is null,
                "Shift 区间连选同步勾选范围文件，三态表头自动切换为半选态");
            studio.AllVisibleSelected = true;
            check(studio.AllVisibleSelected == true && studio.SelectedVisibleCount == 4, "半选状态下点击三态表头可一键全选当前列表");

            // Search + MinSize + Sort filter only affects visible selection
            studio.MinSize = MinSizeOption.Mb100;
            check(studio.VisibleRows.Count() == 2, "最小体积筛选（≥100 MB）准确过滤出大体积视频");
            studio.SelectNoneVisible();
            check(!studio.Rows[0].Included && !studio.Rows[1].Included && studio.Rows[2].Included && studio.Rows[3].Included, "筛选后取消选择仅影响当前可见项，不误改被筛除项");
            studio.SelectAllVisible();
            studio.MinSize = MinSizeOption.Any;
            studio.SortMode = ImportSortMode.SizeAsc;
            check(studio.VisibleRows.First().File.Handle == "ST0004", "按体积升序排序实时生效");
            studio.SortMode = ImportSortMode.Original;

            // Quota warning integration in footer
            studioVm.ReportQuota(new MegaException("配额受限", quota: true, retryAfterSeconds: 600));
            check(studio.HasQuotaWarning && studio.QuotaWarningText.Contains("配额"), "导入底部操作栏实时联动当前配额预警状态");

            // Filmstrip hover scrubbing switches frame index 0..5 with zero network calls
            var filmstrip = new FilmstripPreviewControl { Tiles = studio.Rows[0].Tiles };
            filmstrip.ScrubToNormalized(0.05); check(filmstrip.ActiveFrameIndex == 0, "胶片条左侧悬停显示第 1 帧");
            filmstrip.ScrubToNormalized(0.85); check(filmstrip.ActiveFrameIndex == 5, "胶片条右侧悬停实时扫帧至第 6 帧且无网络请求");

            // Split Studio keyboard workflow: Up/Down, Space toggle included, Delete remove & focus next, Enter opens Lightbox
            studio.ViewLayout = ImportViewLayout.Studio;
            studio.FocusedRow = studio.Rows[0];
            await IdleAsync(main);
            Preview.Capture(main, Path.Combine(output, "24-browser-dark.png"));

            SendKey(main.ImportStudioHost, Key.Down);
            check(ReferenceEquals(studio.FocusedRow, studio.Rows[1]), "选片台 ↓ 键切换至下一个文件");
            SendKey(main.ImportStudioHost, Key.Space);
            check(!studio.Rows[1].Included, "选片台 Space 键快速切换当前视频勾选状态而不删除行");
            SendKey(main.ImportStudioHost, Key.Enter);
            await IdleAsync(main);
            check(main.Lightbox.IsOpen && main.Lightbox.CurrentIndex == 0, "选片台 Enter 键在当前主窗口内打开页内 Lightbox 灯箱");

            // Lightbox frame navigation, zoom, Esc closes only Lightbox (including animated path check)
            SendKey(main.Lightbox, Key.Right);
            check(main.Lightbox.CurrentIndex == 1, "灯箱内 → 键切换下一张预览帧");
            main.Lightbox.SetZoom(2.0);
            check(Math.Abs(main.Lightbox.ZoomLevel - 2.0) < 0.01, "灯箱支持多倍率缩放查看细节");
            var prevPreviewForLightbox = WindowTheme.PreviewRenderMode;
            var prevSysForLightbox = FluentMotion.SystemAnimationProvider;
            try
            {
                WindowTheme.PreviewRenderMode = false; FluentMotion.SystemAnimationProvider = () => true;
                main.Lightbox.Navigate(1);
                main.Lightbox.SetZoom(1.5);
                check(main.Lightbox.CurrentIndex == 2 && Math.Abs(main.Lightbox.ZoomLevel - 1.5) < 0.01, "启用动效时灯箱平滑切帧与缓动插值缩放保持索引与目标倍率同步");
            }
            finally { WindowTheme.PreviewRenderMode = prevPreviewForLightbox; FluentMotion.SystemAnimationProvider = prevSysForLightbox; }
            SendKey(main.Lightbox, Key.Escape);
            await IdleAsync(main);
            check(!main.Lightbox.IsOpen && studioVm.IsImportWorkspace && ReferenceEquals(studio.FocusedRow, studio.Rows[1]),
                "Esc 仅关闭页内灯箱，焦点完整保留在原选片台视频上");

            SendKey(main.ImportStudioHost, Key.Delete);
            check(studio.Rows.Count == 3 && ReferenceEquals(studio.FocusedRow, studio.Rows[1]), "选片台 Delete 键移除当前项并自动聚焦下一项");

            ThemeManager.Apply(ThemeMode.Light); await IdleAsync(main);
            Preview.Capture(main, Path.Combine(output, "23-browser-light.png"));
            main.Width = 940; main.Height = 680; await IdleAsync(main);
            Preview.Capture(main, Path.Combine(output, "25-browser-compact.png"));

            studio.ClearList(); await IdleAsync(main);
            check(studio.FocusedRow is null && main.ImportStudioHost.StudioEmptyText.Visibility == Visibility.Visible, "清空列表后选片台展示空状态");
            Preview.Capture(main, Path.Combine(output, "26-browser-empty.png"));

            await studioVm.ShutdownAsync();
        }
        finally { main.Close(); }
    }

    private static void SendKey(FrameworkElement source, Key key)
    {
        var presentation = PresentationSource.FromVisual(source) ?? throw new InvalidOperationException("测试窗口未加载。");
        var preview = new KeyEventArgs(Keyboard.PrimaryDevice, presentation, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        source.RaiseEvent(preview);
        if (!preview.Handled) source.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, presentation, Environment.TickCount, key) { RoutedEvent = Keyboard.KeyDownEvent });
    }
    private static Task IdleAsync(Window window) => window.Dispatcher.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.ApplicationIdle).Task;
    private sealed class LocalApi : IMegaApi
    {
        public Task<IReadOnlyList<RemoteFile>> ExpandAsync(MegaLink link, CancellationToken ct) => throw new NotSupportedException();
        public Task<ResolvedFile> ResolveAsync(RemoteFile file, CancellationToken ct) => throw new NotSupportedException();
    }
}
