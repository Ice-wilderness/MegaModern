using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MegaModern.Core;

namespace MegaModern.App;

public sealed record PreviewTile(BitmapSource? Image, string Timestamp, string Message);

public enum FileCategory { All, Video, Audio, Archive, Document, Application, Image, Other }

public sealed class FileCategoryRow(FileCategory category, string name) : Observable
{
    public FileCategory Category { get; } = category;
    private int count;
    public int Count { get => count; set { if (Set(ref count, value)) Notify(nameof(Label)); } }
    public string Label => name + "  " + Count;
}

public sealed class AddFileRow(RemoteFile file) : Observable
{
    public RemoteFile File { get; } = file;
    public FileCategory Category { get; } = Classify(file.Name);
    public bool IsVideo => Category == FileCategory.Video;
    private bool included = true, previewBusy;
    private TransferState? queuedState;
    private string previewStatus = "尚未生成", previewDetail = "";
    private long previewBytes;
    private VideoPreviewResult? result;
    private IReadOnlyList<PreviewTile> tiles = [];

    public bool Included { get => included; set => Set(ref included, value); }
    public TransferState? QueuedState
    {
        get => queuedState;
        set
        {
            if (Set(ref queuedState, value))
            {
                Notify(nameof(IsInQueue));
                Notify(nameof(QueueStatusBadgeText));
                Notify(nameof(QueueStatusBrush));
                Notify(nameof(QueueStatusSoftBrush));
            }
        }
    }
    public bool IsInQueue => queuedState is not null;
    public string QueueStatusBadgeText => queuedState switch
    {
        TransferState.Completed => "已在列表 · 已完成",
        TransferState.Downloading => "已在列表 · 下载中",
        TransferState.Queued => "已在列表 · 等待下载",
        TransferState.Resolving => "已在列表 · 准备下载",
        TransferState.Verifying => "已在列表 · 校验中",
        TransferState.Repairing => "已在列表 · 修复中",
        TransferState.Paused or TransferState.Pausing => "已在列表 · 已暂停",
        TransferState.Quota => "已在列表 · 等待配额",
        TransferState.Failed => "已在列表 · 需要处理",
        _ => ""
    };
    public Brush QueueStatusBrush => ThemeManager.GetBrush(queuedState switch
    {
        TransferState.Completed => "Success",
        TransferState.Failed or TransferState.Quota or TransferState.Repairing => "Warning",
        TransferState.Downloading or TransferState.Verifying or TransferState.Resolving => "Accent",
        _ => "Warning"
    });
    public Brush QueueStatusSoftBrush => ThemeManager.GetBrush(queuedState switch
    {
        TransferState.Completed => "SuccessSoft",
        TransferState.Failed or TransferState.Quota or TransferState.Repairing => "WarningSoft",
        TransferState.Downloading or TransferState.Verifying or TransferState.Resolving => "AccentSoft",
        _ => "WarningSoft"
    });
    public bool PreviewBusy
    {
        get => previewBusy;
        set
        {
            if (Set(ref previewBusy, value))
            {
                Notify(nameof(CanGenerate)); Notify(nameof(GenerateLabel)); Notify(nameof(CanViewPreview));
            }
        }
    }
    public bool CanGenerate => IsVideo && !PreviewBusy;
    public string GenerateLabel => PreviewBusy ? "生成中…" : Result is null ? "生成预览" : "重新生成";
    public string PreviewStatus { get => IsVideo ? previewStatus : "—"; set => Set(ref previewStatus, value); }
    public string PreviewDetail { get => previewDetail; set => Set(ref previewDetail, value); }
    public long PreviewBytes { get => previewBytes; set { if (Set(ref previewBytes, value)) Notify(nameof(PreviewTraffic)); } }
    public string PreviewTraffic => IsVideo && PreviewBytes > 0 ? "预览流量 " + Format.Bytes(PreviewBytes) : "";
    public VideoPreviewResult? Result
    {
        get => result;
        set
        {
            result = value;
            tiles = value is null ? [] : value.Frames.Select(ToTile).ToArray();
            foreach (var p in new[] { nameof(Result), nameof(Tiles), nameof(CoverImage), nameof(DurationText), nameof(HasPreview), nameof(HasCompletePreview), nameof(GenerateLabel), nameof(CanViewPreview) })
                Notify(p);
        }
    }
    public IReadOnlyList<PreviewTile> Tiles => tiles;
    public BitmapSource? CoverImage => tiles.Skip(1).FirstOrDefault(t => t.Image is not null)?.Image ?? tiles.FirstOrDefault(t => t.Image is not null)?.Image;
    public string DurationText => result is { Duration: > 0 } ? TimeSpan.FromSeconds(result.Duration).ToString(@"hh\:mm\:ss") : "";
    public DateTimeOffset LastViewed { get; set; }
    public bool HasPreview => Result?.Frames.Any(f => f.Jpeg is not null) == true;
    public bool HasCompletePreview => Result is not null && Tiles.Count == VideoPreview.FrameCount && Tiles.All(t => t.Image is not null);
    public bool CanViewPreview => IsVideo && HasPreview && !PreviewBusy;
    public string Size => Format.Bytes(File.Size);
    public string RelativeDirectory => File.RelativeDirectory ?? "";
    public string Extension => Path.GetExtension(File.Name).TrimStart('.').ToUpperInvariant() is { Length: > 0 } ext ? ext[..Math.Min(ext.Length, 4)] : "FILE";
    public string CategoryGlyph => CategoryGlyphFor(Category);
    public static string CategoryGlyphFor(FileCategory category) => category switch
    {
        FileCategory.Video => "\uE714",
        FileCategory.Audio => "\uE8D6",
        FileCategory.Archive => "\uE7B8",
        FileCategory.Document => "\uE8A5",
        FileCategory.Application => "\uE950",
        FileCategory.Image => "\uEB9F",
        _ => "\uE7C3"
    };
    public string TypeLabel => Category switch
    {
        FileCategory.Video => "视频", FileCategory.Audio => "音频", FileCategory.Archive => "压缩包",
        FileCategory.Document => "文档", FileCategory.Application => "应用", FileCategory.Image => "图片", _ => "其他"
    };
    public Brush CategoryBrush => ThemeManager.GetBrush(Category switch
    {
        FileCategory.Video => "CatVideo", FileCategory.Audio => "CatAudio", FileCategory.Archive => "CatArchive",
        FileCategory.Document => "CatDocument", FileCategory.Application => "CatApp", FileCategory.Image => "CatImage", _ => "CatOther"
    });
    public Brush CategorySoftBrush => ThemeManager.GetBrush(Category switch
    {
        FileCategory.Video => "CatVideoSoft", FileCategory.Audio => "CatAudioSoft", FileCategory.Archive => "CatArchiveSoft",
        FileCategory.Document => "CatDocumentSoft", FileCategory.Application => "CatAppSoft", FileCategory.Image => "CatImageSoft", _ => "CatOtherSoft"
    });

    public void RefreshTheme()
    {
        Notify(nameof(CategoryBrush));
        Notify(nameof(CategorySoftBrush));
        Notify(nameof(QueueStatusBrush));
        Notify(nameof(QueueStatusSoftBrush));
    }

    internal static PreviewTile ToTile(PreviewFrame frame)
    {
        BitmapImage? bitmap = null;
        var message = UserText.Compact(frame.Error ?? "");
        if (frame.Jpeg is { } bytes)
        {
            try
            {
                using var stream = new MemoryStream(bytes);
                bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 480;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
            }
            catch (Exception error) when (error is NotSupportedException or FileFormatException)
            {
                bitmap = null;
                message = "截图无法显示，可重新生成。";
            }
        }
        return new(bitmap, TimeSpan.FromSeconds(frame.Seconds).ToString(@"hh\:mm\:ss"), message);
    }

    internal static FileCategory Classify(string name)
    {
        if (VideoPreview.IsCandidate(name)) return FileCategory.Video;
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (new[] { ".mp3", ".flac", ".wav", ".m4a", ".aac", ".opus", ".ogg", ".wma", ".aiff", ".alac" }.Contains(ext)) return FileCategory.Audio;
        if (new[] { ".zip", ".7z", ".rar", ".tar", ".gz", ".bz2", ".xz", ".zst", ".tgz" }.Contains(ext)) return FileCategory.Archive;
        if (new[] { ".pdf", ".txt", ".md", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".csv", ".rtf", ".epub", ".odt" }.Contains(ext)) return FileCategory.Document;
        if (new[] { ".exe", ".msi", ".msix", ".appx", ".apk", ".dmg", ".deb", ".rpm", ".appimage", ".bat", ".cmd", ".ps1" }.Contains(ext)) return FileCategory.Application;
        if (new[] { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".tiff", ".avif", ".heic", ".svg" }.Contains(ext)) return FileCategory.Image;
        return FileCategory.Other;
    }
}
