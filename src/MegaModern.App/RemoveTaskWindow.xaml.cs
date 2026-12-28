using System.Windows;

namespace MegaModern.App;
public partial class RemoveTaskWindow : Window
{
    public bool DeleteLocalFiles => DeleteFilesCheck.IsChecked == true;
    public RemoveTaskWindow(TransferItem item, bool deleteLocalFiles) : this([item], deleteLocalFiles) { }
    public RemoveTaskWindow(IReadOnlyList<TransferItem> items, bool deleteLocalFiles)
    {
        InitializeComponent(); WindowTheme.Apply(this);
        if (items.Count <= 1 && items.FirstOrDefault() is { } item)
        {
            FileNameText.Text = item.Name; FileNameText.ToolTip = item.Name;
            StateText.Text = item.StatusText + " · " + item.SizeText;
            PathText.Text = item.Destination; PathText.ToolTip = item.Destination;
        }
        else
        {
            Title = $"移除 {items.Count} 个下载任务 · MegaModern";
            FileNameText.Text = $"将移除选中的 {items.Count} 个任务"; FileNameText.ToolTip = FileNameText.Text;
            var total = items.Sum(i => i.Remote.Size);
            StateText.Text = $"共 {Format.Bytes(total)} · 已完成 {items.Count(i => i.State == TransferState.Completed)} 个，未完成 {items.Count(i => i.State != TransferState.Completed)} 个";
            var summary = string.Join("、", items.Take(4).Select(i => i.Name)) + (items.Count > 4 ? $" 等 {items.Count} 项" : "");
            PathText.Text = summary; PathText.ToolTip = string.Join("\n", items.Select(i => i.Destination));
        }
        DeleteFilesCheck.IsChecked = deleteLocalFiles; UpdateChoice();
    }
    private void ChoiceChanged(object sender, RoutedEventArgs e) { if (ConfirmButton is not null) UpdateChoice(); }
    private void UpdateChoice()
    {
        ConfirmButton.Content = DeleteLocalFiles ? "移除并删除文件" : "仅移除任务";
        EffectText.Text = DeleteLocalFiles ? "已下载文件和未完成文件将移至回收站。" : "保留本地文件和未完成文件。";
        EffectText.SetResourceReference(ForegroundProperty, DeleteLocalFiles ? "Warning" : "Muted");
    }
    private void ConfirmClick(object sender, RoutedEventArgs e) => DialogResult = true;
}
