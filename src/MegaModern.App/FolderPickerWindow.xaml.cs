using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MegaModern.App;

public sealed record FolderEntry(string Name, string Path);
public partial class FolderPickerWindow : Window
{
    private int navigation;
    private bool closed;
    internal string CurrentPath { get; private set; } = "";
    public string SelectedPath { get; private set; } = "";
    public FolderPickerWindow(string initialPath)
    {
        InitializeComponent(); WindowTheme.Apply(this); WindowSizing.Apply(this, 820, 600, false);
        var places = new List<FolderEntry>();
        void AddPlace(string name, Environment.SpecialFolder folder)
        { var path = Environment.GetFolderPath(folder); if (!string.IsNullOrEmpty(path)) places.Add(new(name, path)); }
        AddPlace("用户文件夹", Environment.SpecialFolder.UserProfile); AddPlace("桌面", Environment.SpecialFolder.DesktopDirectory); AddPlace("文档", Environment.SpecialFolder.MyDocuments);
        places.AddRange(DriveInfo.GetDrives().Select(drive => new FolderEntry(drive.Name, drive.Name)));
        PlacesList.ItemsSource = places;
        Loaded += async (_, _) =>
        {
            if (!await NavigateAsync(initialPath) && !closed)
                await NavigateAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        };
        Closed += (_, _) => { closed = true; navigation++; };
    }
    internal async Task<bool> NavigateAsync(string path)
    {
        var version = ++navigation; ChooseButton.IsEnabled = false; ErrorText.Text = "正在读取…";
        try
        {
            if (!System.IO.Path.IsPathFullyQualified(path)) throw new IOException();
            var fullPath = System.IO.Path.GetFullPath(path);
            var folders = await Task.Run(() => Directory.EnumerateDirectories(fullPath)
                .Select(folder => new FolderEntry(System.IO.Path.GetFileName(folder), folder))
                .OrderBy(folder => folder.Name, StringComparer.CurrentCultureIgnoreCase).ToArray());
            if (closed || version != navigation) return false;
            CurrentPath = fullPath; AddressBox.Text = fullPath; FoldersList.ItemsSource = folders;
            EmptyText.Visibility = folders.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpButton.IsEnabled = Directory.GetParent(fullPath) is not null;
            ErrorText.Text = ""; ChooseButton.IsEnabled = true; return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            if (!closed && version == navigation) { ErrorText.Text = "无法打开目录，请检查路径和访问权限。"; ChooseButton.IsEnabled = CurrentPath.Length > 0; }
            return false;
        }
    }
    private async void GoClick(object sender, RoutedEventArgs e) => await NavigateAsync(AddressBox.Text.Trim());
    private async void AddressKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; await NavigateAsync(AddressBox.Text.Trim()); } }
    private async void UpClick(object sender, RoutedEventArgs e) { if (Directory.GetParent(CurrentPath) is { } parent) await NavigateAsync(parent.FullName); }
    private async void PlaceChanged(object sender, SelectionChangedEventArgs e) { if (PlacesList.SelectedItem is FolderEntry folder) await NavigateAsync(folder.Path); }
    private async void FolderDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(FoldersList, e.OriginalSource as DependencyObject) is ListBoxItem { Content: FolderEntry folder }) await NavigateAsync(folder.Path);
    }
    private async void FolderKeyDown(object sender, KeyEventArgs e)
    { if (e.Key == Key.Enter && FoldersList.SelectedItem is FolderEntry folder) { e.Handled = true; await NavigateAsync(folder.Path); } }
    private async void ChooseClick(object sender, RoutedEventArgs e)
    {
        if (!string.Equals(AddressBox.Text.Trim(), CurrentPath, StringComparison.OrdinalIgnoreCase) && !await NavigateAsync(AddressBox.Text.Trim())) return;
        SelectedPath = FoldersList.SelectedItem is FolderEntry folder ? folder.Path : CurrentPath;
        if (SelectedPath.Length > 0) DialogResult = true;
    }
    private void NewFolderClick(object sender, RoutedEventArgs e) { NewFolderPanel.Visibility = Visibility.Visible; NewFolderBox.Focus(); }
    internal async Task CreateFolderAsync(string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.') || CurrentPath.Length == 0)
        { ErrorText.Text = "请输入有效的文件夹名称。"; return; }
        try
        {
            var path = System.IO.Path.Combine(CurrentPath, name);
            if (Directory.Exists(path)) { ErrorText.Text = "文件夹已存在。"; return; }
            await Task.Run(() => Directory.CreateDirectory(path));
            if (closed) return;
            if (await NavigateAsync(CurrentPath)) FoldersList.SelectedItem = FoldersList.Items.Cast<FolderEntry>().FirstOrDefault(folder => folder.Path == path);
            NewFolderPanel.Visibility = Visibility.Collapsed; NewFolderBox.Clear();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { if (!closed) ErrorText.Text = "无法创建文件夹，请检查名称和目录权限。"; }
    }
    private async void CreateFolderClick(object sender, RoutedEventArgs e) => await CreateFolderAsync(NewFolderBox.Text);
}
