using System.Windows;
using System.Windows.Media;
using MegaModern.Core;

namespace MegaModern.App;

public sealed record DuplicateFileEntry(
    string FileName,
    string DetailText,
    string Destination,
    string StatusText,
    Brush StatusBrush,
    Brush StatusSoftBrush);

public partial class DuplicateFilesWindow : Window
{
    private readonly DuplicateImportAction confirmAction;

    public DuplicateImportAction SelectedAction { get; private set; } = DuplicateImportAction.Cancel;

    public DuplicateFilesWindow(IReadOnlyList<DuplicateFileNotice> duplicates, int newCount)
    {
        InitializeComponent();
        WindowTheme.Apply(this);

        confirmAction = newCount > 0 ? DuplicateImportAction.SkipDuplicates : DuplicateImportAction.OpenQueue;

        if (newCount > 0)
        {
            Title = "发现已在下载列表中的文件 · MegaModern";
            HeadingText.Text = $"有 {duplicates.Count} 个文件已在下载列表中";
            SummaryText.Text = $"本次共提交 {duplicates.Count + newCount} 个文件，其中 {newCount} 个为新文件，{duplicates.Count} 个已在下载列表中（不会重复创建任务）。";
            CancelButton.Content = "取消";
            ConfirmButton.Content = $"跳过重复并添加 {newCount} 个新文件";
        }
        else
        {
            Title = "文件已在下载列表中 · MegaModern";
            HeadingText.Text = duplicates.Count == 1 ? "该文件已在下载列表中" : $"所选的 {duplicates.Count} 个文件均已在下载列表中";
            SummaryText.Text = "以下文件已存在于下载列表中，不会重复创建相同任务。";
            CancelButton.Content = "留在此页";
            ConfirmButton.Content = "前往下载队列";
        }

        DuplicateList.ItemsSource = duplicates.Select(item =>
        {
            var existing = item.ExistingItem;
            var detail = existing.State == TransferState.Completed
                ? Format.Bytes(existing.Remote.Size)
                : $"{existing.SizeText} · {existing.ProgressText}";
            return new DuplicateFileEntry(
                existing.Name,
                detail,
                existing.Destination,
                existing.StatusText,
                existing.StatusBrush,
                existing.StatusSoftBrush);
        }).ToArray();

        var hasCompleted = duplicates.Any(d => d.ExistingItem.State == TransferState.Completed);
        var hasResumable = duplicates.Any(d => d.ExistingItem.State is TransferState.Paused or TransferState.Failed or TransferState.Quota);
        HintText.Text = (hasCompleted, hasResumable) switch
        {
            (true, true) => "已完成文件如需重新下载，请先在下载队列中移除原记录；已暂停或异常任务可在下载队列中直接继续。",
            (true, false) => "如需重新下载已完成的文件，可先在下载队列中移除原记录后再添加。",
            (false, true) => "已暂停或异常任务可直接在下载队列中继续，无需重复添加。",
            _ => "这些文件已在当前下载队列中处理。"
        };
    }

    private void CancelClick(object sender, RoutedEventArgs e)
    {
        SelectedAction = DuplicateImportAction.Cancel;
        DialogResult = false;
    }

    private void ConfirmClick(object sender, RoutedEventArgs e)
    {
        SelectedAction = confirmAction;
        DialogResult = true;
    }
}
