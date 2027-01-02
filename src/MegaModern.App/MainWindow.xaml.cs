using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MegaModern.Core;

namespace MegaModern.App;

public partial class MainWindow : Window
{
    public MainViewModel ViewModel { get; }
    public PreferencesViewModel Preferences { get; }
    private readonly bool preview;
    private bool canClose;
    private bool shuttingDown;
    private bool dialogOpen;
    private bool exitRequested;
    private bool applyingAppearance;
    private Point dragStartPoint;
    private TransferItem? dragSourceItem;
    private bool externalDropActive;
    private readonly DispatcherTimer geometryTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer externalDragLeaveTimer = new() { Interval = TimeSpan.FromMilliseconds(55) };
    private ITrayIconService? tray;
    private readonly Func<Action, Action, ITrayIconService> trayFactory;
    private readonly Action shutdownApplication;
    public MainWindow(bool preview = false, MainViewModel? viewModel = null) : this(preview, viewModel, null, null) { }
    internal MainWindow(bool preview, MainViewModel? viewModel, Func<Action, Action, ITrayIconService>? trayFactory, Action? shutdownApplication)
    {
        this.preview = preview; ViewModel = viewModel ?? new();
        this.trayFactory = trayFactory ?? ((show, exit) => new TrayIconService(show, exit));
        this.shutdownApplication = shutdownApplication ?? (() => Application.Current.Shutdown());
        InitializeComponent(); DataContext = ViewModel; WindowTheme.Apply(this, allowMica: true);
        Preferences = new PreferencesViewModel(ViewModel, ResetWindowLayout);
        PreferencesHost.DataContext = Preferences;
        Closed += (_, _) => { geometryTimer.Stop(); externalDragLeaveTimer.Stop(); tray?.Dispose(); tray = null; };
        externalDragLeaveTimer.Tick += (_, _) => { externalDragLeaveTimer.Stop(); SetExternalDropOverlay(false); };
        geometryTimer.Tick += async (_, _) => { geometryTimer.Stop(); await PersistGeometryAsync(); };
        LocationChanged += (_, _) => ScheduleGeometrySave();
        SizeChanged += (_, _) => { ScheduleGeometrySave(); UpdateInspectorLayout(); };
        StateChanged += (_, _) => ScheduleGeometrySave();
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.ConfirmRemoval ??= ConfirmRemoval;
        ViewModel.ConfirmBatchRemoval ??= ConfirmBatchRemoval;
        ViewModel.ConfirmDuplicateImport ??= ConfirmDuplicateImport;
        ViewModel.Updater.ApplyHandler ??= ApplyUpdateAndExitAsync;
        ViewModel.ImportStudio.OpenLightboxRequested += (row, index) => Lightbox.Open(row, index);
        SyncQueueDensityTemplate();
        SyncTopBanners();
        SyncQueueOverlays();
        CommandBindings.Add(new(ApplicationCommands.New, (_, _) => OpenAdd()));
        CommandBindings.Add(new(ApplicationCommands.Find, (_, _) =>
        {
            if (ViewModel.IsImportWorkspace) { ImportStudioHost.ImportSearchBox.Focus(); ImportStudioHost.ImportSearchBox.SelectAll(); }
            else { SearchBox.Focus(); SearchBox.SelectAll(); }
        }));
    }
    private void AddClick(object sender, RoutedEventArgs e) => OpenAdd();
    private void EmptyActionClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsSearchEmpty || ViewModel.IsFilteredCategoryEmpty) ViewModel.EmptyActionCommand.Execute(null);
        else OpenAdd();
    }
    internal void OpenAdd(string? text = null)
    {
        ViewModel.ImportStudio.SyncDefaultDirectory(ViewModel.Settings.DownloadDirectory);
        ViewModel.ActiveWorkspace = WorkspaceMode.Import;
        if (!string.IsNullOrWhiteSpace(text))
            ViewModel.ImportStudio.PrepareIncomingLinks(text, autoParse: false);
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (ImportStudioHost.LinkEntryPanel.Visibility == Visibility.Visible) ImportStudioHost.LinksBox.Focus();
        });
    }
    private void OnImportBackRequested()
    {
        ViewModel.ActiveWorkspace = WorkspaceMode.Queue;
        NavAll.IsChecked = ViewModel.Filter == "全部任务";
    }
    private void OnWindowActivated(object? sender, EventArgs e)
    {
        if (preview) return;
        try { if (Clipboard.ContainsText()) ViewModel.CheckClipboardText(Clipboard.GetText()); }
        catch { }
    }
    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Lightbox.IsOpen && e.Key == Key.Escape)
        {
            Lightbox.Close();
            e.Handled = true;
            return;
        }
        if (Lightbox.IsOpen) return;
        if (HandleQueueKey(e.Key, Keyboard.Modifiers))
            e.Handled = true;
    }

    internal bool HandleQueueKey(Key key, ModifierKeys modifiers, Func<string?>? clipboardTextProvider = null)
    {
        if (!ViewModel.IsQueueWorkspace) return false;
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase) return false;

        if (modifiers == ModifierKeys.Control)
        {
            if (key == Key.A)
            {
                TransferList.SelectedItems.Clear();
                foreach (var item in ViewModel.QueueEntries.OfType<TransferItem>()) TransferList.SelectedItems.Add(item);
                return true;
            }
            if (key == Key.V)
            {
                string? clipText = null;
                try { clipText = clipboardTextProvider is not null ? clipboardTextProvider() : (Clipboard.ContainsText() ? Clipboard.GetText() : null); }
                catch { }
                if (!string.IsNullOrWhiteSpace(clipText) && MegaLink.ExtractCandidates(clipText).Any(c => { try { _ = MegaLink.Parse(c); return true; } catch { return false; } }))
                {
                    OpenAdd(clipText);
                    return true;
                }
                return false;
            }
            return false;
        }

        if (modifiers != ModifierKeys.None) return false;

        if (key == Key.Escape)
        {
            if (SpeedLimitPopup.IsOpen || ConcurrencyPopup.IsOpen)
            {
                SpeedLimitPopup.IsOpen = false;
                ConcurrencyPopup.IsOpen = false;
                return true;
            }
            if (TransferList.SelectedItems.Count >= 2 || ViewModel.HasMultiSelection)
            {
                TransferList.UnselectAll();
                ViewModel.UpdateSelection([]);
                return true;
            }
            if (ViewModel.InspectorOpen)
            {
                ViewModel.InspectorOpen = false;
                return true;
            }
            return false;
        }

        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.ButtonBase btn && FindAncestor<ListBox>(btn) != TransferList)
            return false;

        switch (key)
        {
            case Key.Space:
                if (ViewModel.SelectedCount == 0 && ViewModel.SelectedTransfer is null) return false;
                ViewModel.TogglePauseResumeSelection();
                return true;
            case Key.Delete:
                if (ViewModel.HasMultiSelection) { ViewModel.RemoveSelected.Execute(null); return true; }
                if (ViewModel.SelectedTransfer is { } toRemove) { ViewModel.RemoveItem.Execute(toRemove); return true; }
                return false;
            case Key.Enter:
                if (ViewModel.SelectedTransfer is not { } primary) return false;
                if (primary.State == TransferState.Completed) ViewModel.LocateItemFile(primary);
                else ViewModel.OpenInspectorFor(primary);
                return true;
            default:
                return false;
        }
    }
    internal void ResetWindowLayout()
    {
        applyingAppearance = true;
        try { WindowSizing.Apply(this, 1440, 900, maximized: false, left: null, top: null); }
        finally { applyingAppearance = false; }
    }
    private void MinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseClick(object sender, RoutedEventArgs e) => Close();
    internal bool TryHideToTray()
    {
        if (exitRequested || ViewModel.Settings.CloseAction != WindowCloseAction.HideToTray) return false;
        tray ??= trayFactory(RestoreFromTray, RequestExit);
        tray.EnsureVisible(); Hide(); return true;
    }
    internal void RestoreFromTray() { Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate(); }
    internal void RequestExit() { exitRequested = true; Close(); }
    private async Task ApplyUpdateAndExitAsync(UpdateLaunchPlan plan)
    {
        if (shuttingDown) return;
        exitRequested = true;
        shuttingDown = true;
        IsEnabled = false;
        geometryTimer.Stop();
        await PersistGeometryAsync();
        await ViewModel.ShutdownAsync();
        UpdateInstaller.LaunchUpdater(plan);
        canClose = true;
        Close();
        shutdownApplication();
    }
    private bool? ConfirmRemoval(TransferItem item, bool deleteFiles) => ConfirmBatchRemoval([item], deleteFiles);
    private bool? ConfirmBatchRemoval(IReadOnlyList<TransferItem> items, bool deleteFiles)
    {
        if (dialogOpen) return null;
        dialogOpen = true;
        try { var dialog = new RemoveTaskWindow(items, deleteFiles) { Owner = this }; return dialog.ShowDialog() == true ? dialog.DeleteLocalFiles : null; }
        finally { dialogOpen = false; }
    }
    private DuplicateImportAction ConfirmDuplicateImport(IReadOnlyList<DuplicateFileNotice> duplicates, int newCount)
    {
        if (dialogOpen) return DuplicateImportAction.Cancel;
        dialogOpen = true;
        try { var dialog = new DuplicateFilesWindow(duplicates, newCount) { Owner = this }; dialog.ShowDialog(); return dialog.SelectedAction; }
        finally { dialogOpen = false; }
    }
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.IsCompactView) or nameof(MainViewModel.Settings)) SyncQueueDensityTemplate();
        if (e.PropertyName == nameof(MainViewModel.InspectorOpen)) SyncInspectorVisibility();
        if (e.PropertyName == nameof(MainViewModel.HasMultiSelection)) FluentMotion.AnimateVisibility(BatchActionBar, ViewModel.HasMultiSelection, offsetY: 18);
        if (e.PropertyName is nameof(MainViewModel.HasClipboardBanner) or nameof(MainViewModel.ShowUpdateBanner)) SyncTopBanners();
        if (e.PropertyName == nameof(MainViewModel.Filter) && ViewModel.IsQueueWorkspace) SyncSidebarFilterRadio();
        if (e.PropertyName == nameof(MainViewModel.ActiveWorkspace))
        {
            PlayActiveWorkspaceEntrance();
            UpdateInspectorLayout();
            if (ViewModel.IsQueueWorkspace) SyncSidebarFilterRadio();
        }
    }
    private void SyncQueueDensityTemplate()
    {
        if (Resources["QueueRowSelector"] is QueueRowTemplateSelector selector)
        {
            selector.IsCompact = ViewModel.IsCompactView;
            TransferList.ItemTemplateSelector = null;
            TransferList.ItemTemplateSelector = selector;
        }
    }
    private void SyncQueueOverlays()
    {
        FluentMotion.AnimateVisibility(BatchActionBar, ViewModel.HasMultiSelection, offsetY: 18);
        SyncInspectorVisibility();
    }
    private void SyncInspectorVisibility()
    {
        if (ViewModel.InspectorOpen)
        {
            UpdateInspectorLayout();
            FluentMotion.AnimateVisibility(InspectorDrawer, visible: true, offsetX: 28, offsetY: 0);
        }
        else
        {
            FluentMotion.AnimateVisibility(InspectorDrawer, visible: false, offsetX: 28, offsetY: 0, onCollapsed: UpdateInspectorLayout);
        }
    }
    private void UpdateInspectorLayout()
    {
        if (InspectorDrawer is null || InspectorColumn is null) return;
        var narrow = ActualWidth > 0 && ActualWidth < 1160;
        if (narrow)
        {
            Grid.SetColumn(InspectorDrawer, 0);
            InspectorDrawer.HorizontalAlignment = HorizontalAlignment.Right;
            InspectorColumn.Width = new GridLength(0);
            InspectorDrawer.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 22, ShadowDepth = 4, Opacity = 0.35, Color = Colors.Black };
            if (ToastHost is not null) ToastHost.Margin = new Thickness(0, 0, 24, 48);
        }
        else
        {
            Grid.SetColumn(InspectorDrawer, 1);
            InspectorDrawer.HorizontalAlignment = HorizontalAlignment.Stretch;
            InspectorColumn.Width = GridLength.Auto;
            InspectorDrawer.Effect = null;
            if (ToastHost is not null) ToastHost.Margin = new Thickness(0, 0, ViewModel.InspectorOpen && ViewModel.IsQueueWorkspace ? 352 : 24, 48);
        }
    }
    private void SpeedLimitCapsuleClick(object sender, RoutedEventArgs e)
    {
        CustomSpeedBox.Text = ViewModel.Settings.SpeedLimitKB.ToString();
        SpeedLimitPopup.IsOpen = !SpeedLimitPopup.IsOpen;
    }
    private void ToastBorderMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ToastMessage toast }) ViewModel.SetToastHovered(toast, true);
    }
    private void ToastBorderMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ToastMessage toast }) ViewModel.SetToastHovered(toast, false);
    }
    private void ConcurrencyCapsuleClick(object sender, RoutedEventArgs e) => ConcurrencyPopup.IsOpen = !ConcurrencyPopup.IsOpen;
    private void ClosePopupsClick(object sender, RoutedEventArgs e) { SpeedLimitPopup.IsOpen = false; ConcurrencyPopup.IsOpen = false; }
    private void ApplyCustomSpeedClick(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(CustomSpeedBox.Text.Trim(), out var kb) && kb is >= 0 and <= 1_000_000)
        {
            SpeedLimitPopup.IsOpen = false;
            _ = ViewModel.ApplySpeedLimitAsync(kb);
        }
        else ViewModel.Inform("限速请输入 0–1,000,000 KB/s。", ToastSeverity.Warning);
    }
    private void CustomSpeedKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; ApplyCustomSpeedClick(sender, e); }
    }
    private void TransferListSelectionChanged(object sender, SelectionChangedEventArgs e)
        => ViewModel.UpdateSelection(TransferList.SelectedItems.Cast<object>());
    private void ClearSelectionClick(object sender, RoutedEventArgs e) => TransferList.UnselectAll();
    private void TransferListMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src && FindAncestor<System.Windows.Controls.Primitives.ButtonBase>(src) is not null) return;
        if (FindAncestorDataContext<TransferItem>(e.OriginalSource as DependencyObject) is { } item)
        {
            ViewModel.ExecuteDoubleClick(item);
            e.Handled = true;
        }
    }
    private void TransferListPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        dragStartPoint = e.GetPosition(TransferList);
        dragSourceItem = FindAncestorDataContext<TransferItem>(e.OriginalSource as DependencyObject);
    }
    private void TransferListPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || dragSourceItem is null) return;
        if (e.OriginalSource is DependencyObject src && FindAncestor<System.Windows.Controls.Primitives.ButtonBase>(src) is not null) return;
        var pos = e.GetPosition(TransferList);
        if (Math.Abs(pos.X - dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var item = dragSourceItem;
        dragSourceItem = null;
        item.IsDragging = true;
        try
        {
            DragDrop.DoDragDrop(TransferList, new DataObject("MegaModern.TransferItem", item), DragDropEffects.Move);
        }
        finally
        {
            item.IsDragging = false;
            ClearDragInsertIndicator();
        }
    }
    internal bool UpdateDragInsertIndicator(TransferItem target, bool insertAfter)
    {
        if (TransferList.ItemContainerGenerator.ContainerFromItem(target) is not ListBoxItem container || container.ActualHeight <= 0)
        {
            ClearDragInsertIndicator();
            return false;
        }
        var targetY = container.TranslatePoint(new Point(0, insertAfter ? container.ActualHeight - 1 : -4), TransferList).Y;
        DragInsertTranslate.Y = Math.Clamp(targetY, 0, Math.Max(0, TransferList.ActualHeight - 8));
        DragInsertIndicator.Visibility = Visibility.Visible;
        return true;
    }
    internal void ClearDragInsertIndicator() => DragInsertIndicator.Visibility = Visibility.Collapsed;
    private (TransferItem? Target, bool InsertAfter) ResolveReorderDropTarget(DragEventArgs e)
    {
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is { DataContext: TransferItem target } container && container.ActualHeight > 0)
        {
            var localY = e.GetPosition(container).Y;
            return (target, localY > container.ActualHeight * 0.5);
        }
        if (ViewModel.QueueEntries.OfType<TransferItem>().LastOrDefault() is { } tail)
            return (tail, true);
        return (null, false);
    }
    private void TransferListDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("MegaModern.TransferItem"))
        {
            e.Effects = DragDropEffects.Move;
            if (e.Data.GetData("MegaModern.TransferItem") is TransferItem source)
            {
                var (target, insertAfter) = ResolveReorderDropTarget(e);
                if (target is not null && !ReferenceEquals(source, target)) UpdateDragInsertIndicator(target, insertAfter);
                else ClearDragInsertIndicator();
            }
            e.Handled = true;
        }
    }
    private void TransferListDragLeave(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("MegaModern.TransferItem")) ClearDragInsertIndicator();
    }
    private async void TransferListDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent("MegaModern.TransferItem")) return;
        e.Handled = true;
        var (target, insertAfter) = ResolveReorderDropTarget(e);
        ClearDragInsertIndicator();
        if (e.Data.GetData("MegaModern.TransferItem") is TransferItem source && target is not null)
        {
            source.IsDragging = false;
            await ViewModel.MoveTransferAsync(source, target, insertAfter);
        }
    }
    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null) { if (current is T match) return match; current = VisualTreeHelper.GetParent(current); }
        return null;
    }
    private static T? FindAncestorDataContext<T>(DependencyObject? current) where T : class
    {
        while (current is not null) { if (current is FrameworkElement { DataContext: T data }) return data; current = VisualTreeHelper.GetParent(current); }
        return null;
    }
    public void ApplyAppearance()
    {
        applyingAppearance = true;
        try
        {
            var settings = ViewModel.Settings;
            ThemeManager.Apply(settings.Theme);
            WindowSizing.Apply(this, settings.WindowWidth, settings.WindowHeight, settings.StartMaximized, settings.WindowLeft, settings.WindowTop);
        }
        finally { applyingAppearance = false; }
    }
    private void ScheduleGeometrySave()
    {
        if (preview || applyingAppearance || !IsLoaded || WindowState == WindowState.Minimized || shuttingDown) return;
        geometryTimer.Stop(); geometryTimer.Start();
    }
    private Task PersistGeometryAsync()
    {
        if (preview || WindowState == WindowState.Minimized) return Task.CompletedTask;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (bounds.IsEmpty || double.IsNaN(bounds.Width) || double.IsNaN(bounds.Height)) return Task.CompletedTask;
        return ViewModel.SaveWindowGeometryAsync(bounds.Width, bounds.Height, WindowState == WindowState.Maximized, bounds.Left, bounds.Top);
    }
    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (canClose || preview) return;
        geometryTimer.Stop();
        if (!exitRequested && ViewModel.Settings.CloseAction == WindowCloseAction.HideToTray)
        {
            e.Cancel = true;
            try { TryHideToTray(); } catch (Exception error) { ViewModel.Inform("无法创建托盘图标，窗口已保留：" + error.Message, ToastSeverity.Warning); Show(); }
            _ = PersistGeometryAsync();
            return;
        }
        e.Cancel = true;
        if (shuttingDown) return;
        shuttingDown = true;
        IsEnabled = false;
        await PersistGeometryAsync();
        await ViewModel.ShutdownAsync();
        canClose = true; Close(); shutdownApplication();
    }
    internal async Task ClosePreviewAsync() { canClose = true; await ViewModel.ShutdownAsync(); Close(); }
    private void SyncSidebarFilterRadio()
    {
        switch (ViewModel.Filter)
        {
            case "进行中": NavActive.IsChecked = true; break;
            case "已暂停": NavPaused.IsChecked = true; break;
            case "已完成": NavCompleted.IsChecked = true; break;
            case "需要处理": NavAttention.IsChecked = true; break;
            default: NavAll.IsChecked = true; break;
        }
    }
    private void SyncTopBanners()
    {
        FluentMotion.AnimateVisibility(ClipboardBanner, ViewModel.HasClipboardBanner, offsetY: -8);
        FluentMotion.AnimateVisibility(UpdateBanner, ViewModel.ShowUpdateBanner, offsetY: -8);
    }
    private void PlayActiveWorkspaceEntrance()
    {
        UIElement target = ViewModel.ActiveWorkspace switch
        {
            WorkspaceMode.Import => ImportStudioHost,
            WorkspaceMode.Preferences => PreferencesHost,
            _ => WorkspaceGrid
        };
        FluentMotion.PlayEntrance(target, fromOffsetY: 10);
    }
    internal bool IsExternalDropOverlayVisible => externalDropActive && ExternalDropOverlay.Visibility == Visibility.Visible;
    internal static bool IsExternalImportData(IDataObject? data)
        => data is not null && !data.GetDataPresent("MegaModern.TransferItem") &&
           (data.GetDataPresent(DataFormats.UnicodeText) || data.GetDataPresent(DataFormats.Text) || data.GetDataPresent(DataFormats.FileDrop));
    internal void HandleExternalDragOver(IDataObject? data)
    {
        if (!IsExternalImportData(data)) return;
        externalDragLeaveTimer.Stop();
        SetExternalDropOverlay(true);
    }
    internal void HandleExternalDragLeave(bool immediate = false)
    {
        externalDragLeaveTimer.Stop();
        if (immediate || !FluentMotion.ShouldAnimate) SetExternalDropOverlay(false);
        else externalDragLeaveTimer.Start();
    }
    private void SetExternalDropOverlay(bool visible)
    {
        if (externalDropActive == visible && (visible ? ExternalDropOverlay.Visibility == Visibility.Visible : ExternalDropOverlay.Visibility == Visibility.Collapsed)) return;
        externalDropActive = visible;
        FluentMotion.AnimateVisibility(ExternalDropOverlay, visible, offsetY: 0, collapsedScale: 0.985);
    }
    private void OnWindowPreviewDragOver(object sender, DragEventArgs e) => HandleExternalDragOver(e.Data);
    private void OnWindowPreviewDragLeave(object sender, DragEventArgs e) => HandleExternalDragLeave();
    private void OnWindowPreviewDrop(object sender, DragEventArgs e) { externalDragLeaveTimer.Stop(); SetExternalDropOverlay(false); }
    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("MegaModern.TransferItem")) return;
        var supported = IsExternalImportData(e.Data);
        e.Effects = supported ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true;
    }
    private void OnDrop(object sender, DragEventArgs e)
    {
        externalDragLeaveTimer.Stop();
        SetExternalDropOverlay(false);
        if (e.Data.GetDataPresent("MegaModern.TransferItem")) return;
        try
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var paths = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (paths.Length > 10) throw new IOException("一次最多导入 10 个链接文本文件。");
                var texts = paths.Select(path =>
                {
                    if (!Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase) || new FileInfo(path).Length > 1024 * 1024)
                        throw new IOException("请拖入小于 1 MB 的 .txt 链接文件。");
                    return File.ReadAllText(path);
                });
                OpenAdd(string.Join(Environment.NewLine, texts));
            }
            else if (e.Data.GetDataPresent(DataFormats.UnicodeText)) OpenAdd((string)e.Data.GetData(DataFormats.UnicodeText));
        }
        catch (Exception ex) { ViewModel.Inform(ex.Message); }
    }
}
