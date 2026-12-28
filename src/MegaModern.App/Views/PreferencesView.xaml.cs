using System.Windows;
using System.Windows.Controls;

namespace MegaModern.App;

public partial class PreferencesView : UserControl
{
    public PreferencesView() => InitializeComponent();

    private PreferencesViewModel? ViewModel => DataContext as PreferencesViewModel;

    private async void ResetLayoutClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.ResetWindowLayoutAsync();
    }
    private void OpenDownloadsClick(object sender, RoutedEventArgs e) => ViewModel?.OpenDownloadsDirectory();
    private async void ChooseDirectoryClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        var picker = new FolderPickerWindow(ViewModel.DownloadDirectory) { Owner = Window.GetWindow(this) };
        if (picker.ShowDialog() == true) await ViewModel.ApplyDownloadDirectoryAsync(picker.SelectedPath);
    }
    private async void ParallelDecClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.SetParallelFilesAsync(ViewModel.ParallelFiles - 1);
    }
    private async void ParallelIncClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.SetParallelFilesAsync(ViewModel.ParallelFiles + 1);
    }
    private async void ConnectionsDecClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.SetConnectionsAsync(ViewModel.Connections - 1);
    }
    private async void ConnectionsIncClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.SetConnectionsAsync(ViewModel.Connections + 1);
    }
    private async void PreviewConcurrencyDecClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.SetPreviewConcurrencyAsync(ViewModel.PreviewConcurrency - 1);
    }
    private async void PreviewConcurrencyIncClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.SetPreviewConcurrencyAsync(ViewModel.PreviewConcurrency + 1);
    }
    private async void PreviewConnectionsDecClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.SetPreviewConnectionsAsync(ViewModel.PreviewConnections - 1);
    }
    private async void PreviewConnectionsIncClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.SetPreviewConnectionsAsync(ViewModel.PreviewConnections + 1);
    }
    private async void ApplySpeedClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.ApplySpeedLimitTextAsync(SpeedLimitBox.Text);
    }
    private async void SpeedPresetClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: string kb }) await ViewModel.ApplySpeedLimitTextAsync(kb);
    }
    private async void SaveAppKeyClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.ApplyApplicationKeyAsync();
    }
    private void OpenDataDirectoryClick(object sender, RoutedEventArgs e) => ViewModel?.OpenDataDirectory();
    private async void CheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.Updater.CheckAsync(silent: false);
    }
    private async void InstallUpdateClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.Updater.DownloadAndApplyAsync();
    }
    private void CancelUpdateClick(object sender, RoutedEventArgs e) => ViewModel?.Updater.CancelDownload();
    private void OpenReleasesClick(object sender, RoutedEventArgs e) => ViewModel?.Updater.OpenReleasesPage();
}
