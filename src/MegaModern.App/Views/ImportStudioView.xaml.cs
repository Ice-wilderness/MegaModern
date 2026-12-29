using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MegaModern.App;

public partial class ImportStudioView : UserControl
{
    public event Action? BackRequested;
    private AddFileRow? lastCheckedRow;

    public ImportStudioView() => InitializeComponent();

    private ImportStudioViewModel? ViewModel => DataContext as ImportStudioViewModel;

    private async void ParseClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.ParseAsync();
    }
    private async void PasteClipboardClick(object sender, RoutedEventArgs e) => await PasteAndParseAsync();
    internal async Task<bool> PasteAndParseAsync(Func<string?>? clipboardProvider = null)
    {
        if (ViewModel is null || ViewModel.IsWorking) return false;
        string? text = null;
        try { text = clipboardProvider is not null ? clipboardProvider() : (Clipboard.ContainsText() ? Clipboard.GetText() : null); }
        catch { }
        if (string.IsNullOrWhiteSpace(text)) return false;
        ViewModel.LinksText = text.Trim();
        if (!ViewModel.CanParse) return false;
        await ViewModel.ParseAsync();
        return true;
    }
    private void LinksBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            e.Handled = true;
            if (ViewModel is { CanParse: true }) _ = ViewModel.ParseAsync();
        }
    }
    private async void RetryParseClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.RetryParseAsync();
    }
    private void ParseErrorsClick(object sender, RoutedEventArgs e) => ViewModel?.ShowParseFailures();
    private void EditLinksClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        ViewModel.LinkEntryExpanded = true;
        LinksBox.Focus();
        LinksBox.SelectAll();
    }
    private void ClearListClick(object sender, RoutedEventArgs e) { lastCheckedRow = null; ViewModel?.ClearList(); }
    private void RemoveSelectedClick(object sender, RoutedEventArgs e) => ViewModel?.RemoveSelectedVisible();
    private void RowCheckBoxClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || sender is not CheckBox { Tag: AddFileRow row } cb) return;
        var state = cb.IsChecked == true;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 && lastCheckedRow is not null && !ReferenceEquals(lastCheckedRow, row))
            ViewModel.ApplyRangeSelection(lastCheckedRow, row, state);
        lastCheckedRow = row;
    }
    private void PreviewClick(object sender, RoutedEventArgs e) => ViewModel?.BatchGeneratePreview();
    private void StopPreviewClick(object sender, RoutedEventArgs e) => ViewModel?.StopAllPreviews();
    private void GenerateRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: AddFileRow row }) _ = ViewModel?.QueuePreviewAsync(row);
    }
    private void CancelRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: AddFileRow row }) ViewModel?.CancelPreview(row);
    }
    private void RemoveRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: AddFileRow row }) ViewModel?.RemoveRows([row]);
    }
    private void OpenInStudioClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || sender is not Button { Tag: AddFileRow row }) return;
        ViewModel.FocusedRow = row;
        ViewModel.ViewLayout = ImportViewLayout.Studio;
    }
    private void OnRowFilmstripClicked(int frameIndex)
    {
        if (ViewModel is null) return;
        // Find owning AddFileRow via FocusedRow or hovered element
        if (Mouse.DirectlyOver is FrameworkElement fe)
        {
            DependencyObject? cur = fe;
            while (cur is not null)
            {
                if (cur is FilmstripPreviewControl { Tag: AddFileRow row }) { ViewModel.RequestLightbox(row, frameIndex); return; }
                cur = System.Windows.Media.VisualTreeHelper.GetParent(cur);
            }
        }
        if (ViewModel.FocusedRow is { } focused) ViewModel.RequestLightbox(focused, frameIndex);
    }
    private void StudioPrevClick(object sender, RoutedEventArgs e) => ViewModel?.MoveFocus(-1);
    private void StudioNextClick(object sender, RoutedEventArgs e) => ViewModel?.MoveFocus(1);
    private void StudioRemoveClick(object sender, RoutedEventArgs e) => ViewModel?.RemoveFocused();
    private void GenerateFocusedClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.FocusedRow is { } row) _ = ViewModel.QueuePreviewAsync(row);
    }
    private void StudioFrameClicked(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel?.FocusedRow is not { } row || sender is not FrameworkElement { DataContext: PreviewTile tile }) return;
        var idx = row.Tiles.ToList().IndexOf(tile);
        ViewModel.RequestLightbox(row, Math.Max(0, idx));
    }
    private void CategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is not null && CategoryList.SelectedItem is FileCategoryRow cat) ViewModel.SelectedCategory = cat.Category;
    }
    private void FolderTreeSelectedChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (ViewModel is not null) ViewModel.SelectedFolderNode = e.NewValue as ImportFolderNode;
    }
    private void MinSizeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is not null && MinSizeBox.SelectedIndex >= 0) ViewModel.MinSize = (MinSizeOption)MinSizeBox.SelectedIndex;
    }
    private void SortModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is not null && SortModeBox.SelectedIndex >= 0) ViewModel.SortMode = (ImportSortMode)SortModeBox.SelectedIndex;
    }
    private void BrowseClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        var picker = new FolderPickerWindow(ViewModel.DirectoryPath) { Owner = Window.GetWindow(this) };
        if (picker.ShowDialog() == true) ViewModel.DirectoryPath = picker.SelectedPath;
    }
    private void BackToQueueClick(object sender, RoutedEventArgs e) => BackRequested?.Invoke();
    private async void ImportClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.SubmitAsync();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is null || !ViewModel.IsStudioLayout) return;
        if (Keyboard.FocusedElement is TextBox) return;
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        switch (e.Key)
        {
            case Key.Up:
                ViewModel.MoveFocus(-1); e.Handled = true; break;
            case Key.Down:
                ViewModel.MoveFocus(1); e.Handled = true; break;
            case Key.Space:
                ViewModel.ToggleFocusedIncluded(); e.Handled = true; break;
            case Key.Delete:
                ViewModel.RemoveFocused(); e.Handled = true; break;
            case Key.Enter:
                if (ViewModel.FocusedRow is { CanViewPreview: true } row) { ViewModel.RequestLightbox(row, 0); e.Handled = true; }
                break;
        }
    }
}
