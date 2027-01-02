using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using MegaModern.Core;

namespace MegaModern.App;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; Notify(name); return true;
    }
}

public sealed class ActionCommand(Action<object?> action, Func<object?, bool>? canExecute = null) : ICommand
{
    public bool CanExecute(object? parameter) => canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => action(parameter);
    public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
}

public enum TransferState { Queued, Resolving, Downloading, Verifying, Pausing, Paused, Completed, Failed, Quota, Repairing }

public sealed class TransferItem : Observable
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required RemoteFile Remote { get; set; }
    public required string Destination { get; init; }
    public DateTimeOffset Added { get; init; } = DateTimeOffset.Now;
    public string? BatchId { get; set; }
    public string? BatchTitle { get; set; }
    public int SortOrder { get; set; }
    private bool isGroupedChild;
    public bool IsGroupedChild { get => isGroupedChild; set => Set(ref isGroupedChild, value); }
    public System.Collections.ObjectModel.ObservableCollection<TransferLogEntry> Events { get; } = [];
    private TransferState state;
    private long completed;
    private double speed;
    private double verification;
    private string error = "";
    private string activityDetail = "";
    private bool isRemoving;
    private bool isDragging;
    private bool isSourceCopied;
    private int copyFeedbackVersion;
    public bool IsRemoving { get => isRemoving; set { if (Set(ref isRemoving, value)) { Refresh(); CommandManager.InvalidateRequerySuggested(); } } }
    public bool IsDragging { get => isDragging; set => Set(ref isDragging, value); }
    public bool IsSourceCopied { get => isSourceCopied; private set { if (Set(ref isSourceCopied, value)) Notify(nameof(CopySourceLabel)); } }
    public string CopySourceLabel => isSourceCopied ? "✓ 已复制" : "复制来源";
    public async void MarkCopiedTransient(int durationMs = 1600)
    {
        var version = unchecked(++copyFeedbackVersion);
        IsSourceCopied = true;
        if (durationMs <= 0) return;
        await Task.Delay(durationMs);
        if (copyFeedbackVersion == version) IsSourceCopied = false;
    }
    internal void ClearCopiedState() { unchecked { copyFeedbackVersion++; } IsSourceCopied = false; }
    public TransferState State { get => state; set { if (Set(ref state, value)) Refresh(); } }
    public long Completed { get => completed; set { if (Set(ref completed, value)) Refresh(); } }
    public double Speed { get => speed; set { if (Set(ref speed, value)) Refresh(); } }
    public double Verification { get => verification; set { if (Set(ref verification, value)) Refresh(); } }
    public string Error
    {
        get => error;
        set
        {
            if (Set(ref error, value))
            {
                if (!string.IsNullOrWhiteSpace(value)) RecordEvent("错误", UserText.Compact(value));
                Notify(nameof(Detail)); Notify(nameof(DetailsText)); Notify(nameof(HasError)); Notify(nameof(HasRepairOrVerifyDetail));
            }
        }
    }
    public string ActivityDetail
    {
        get => activityDetail;
        set
        {
            if (Set(ref activityDetail, value))
            {
                if (!string.IsNullOrWhiteSpace(value) && State is TransferState.Repairing or TransferState.Verifying)
                    RecordEvent(State == TransferState.Repairing ? "修复" : "校验", UserText.Compact(value));
                Notify(nameof(Detail)); Notify(nameof(DetailsText)); Notify(nameof(HasRepairOrVerifyDetail));
            }
        }
    }
    public bool HasError => !string.IsNullOrWhiteSpace(Error);
    public bool HasRepairOrVerifyDetail => !string.IsNullOrWhiteSpace(ActivityDetail) || State is TransferState.Repairing or TransferState.Verifying;
    public string RepairSummaryText => !string.IsNullOrWhiteSpace(ActivityDetail) ? ActivityDetail : State == TransferState.Repairing ? "正在复核分块数据…" : State == TransferState.Verifying ? "正在执行 Meta-MAC 完整性校验…" : "暂无异常修复记录";
    public string SourceDisplay => Remote.FolderHandle is null ? $"https://mega.nz/file/{Remote.Handle}" : $"公开文件夹 {Remote.FolderHandle}" + (string.IsNullOrEmpty(RelativeDirectory) ? "" : $" / {RelativeDirectory}");
    public string AddedText => Added.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    internal void RecordEvent(string category, string message)
    {
        if (Events.Count > 0 && Events[0].Category == category && Events[0].Message == message) return;
        Events.Insert(0, new(DateTimeOffset.Now.ToString("HH:mm:ss"), category, message));
        while (Events.Count > 12) Events.RemoveAt(Events.Count - 1);
    }
    public string Name => Remote.Name;
    public FileCategory Category => AddFileRow.Classify(Name);
    public System.Windows.Media.Brush CategoryBrush => ThemeManager.GetBrush(Category switch
    {
        FileCategory.Video => "CatVideo", FileCategory.Audio => "CatAudio", FileCategory.Archive => "CatArchive",
        FileCategory.Document => "CatDocument", FileCategory.Application => "CatApp", FileCategory.Image => "CatImage", _ => "CatOther"
    });
    public System.Windows.Media.Brush CategorySoftBrush => ThemeManager.GetBrush(Category switch
    {
        FileCategory.Video => "CatVideoSoft", FileCategory.Audio => "CatAudioSoft", FileCategory.Archive => "CatArchiveSoft",
        FileCategory.Document => "CatDocumentSoft", FileCategory.Application => "CatAppSoft", FileCategory.Image => "CatImageSoft", _ => "CatOtherSoft"
    });
    public string Extension => System.IO.Path.GetExtension(Name).TrimStart('.').ToUpperInvariant() is { Length: > 0 } ext ? ext[..Math.Min(ext.Length, 4)] : "FILE";
    public string CategoryGlyph => AddFileRow.CategoryGlyphFor(Category);
    public string RelativeDirectory => Remote.RelativeDirectory ?? "";
    public double Percentage => Remote.Size == 0 ? (State is TransferState.Completed ? 100 : 0) : Math.Clamp(Completed * 100d / Remote.Size, 0, 100);
    public double ProgressValue => State == TransferState.Repairing ? Verification : Percentage;
    public string ProgressText => State == TransferState.Repairing ? $"修复 {Verification:0}%" : State == TransferState.Verifying ? $"校验 {Verification:0}%" : $"{Percentage:0.0}%";
    public string SizeText => $"{Format.Bytes(Completed)} / {Format.Bytes(Remote.Size)}";
    public string SpeedText => State is TransferState.Downloading or TransferState.Repairing && Speed > 0 ? Format.Bytes((long)Speed) + "/s" : "—";
    public string StatusText => State switch
    {
        TransferState.Queued => "等待下载", TransferState.Resolving => "准备下载", TransferState.Downloading => "正在下载",
        TransferState.Verifying => "正在校验", TransferState.Pausing => "正在暂停", TransferState.Paused => "已暂停",
        TransferState.Completed => "已完成", TransferState.Quota => "等待配额", TransferState.Repairing => "自动修复中", _ => "需要处理"
    };
    public string StatusColor => ThemeManager.ColorText(State switch
    {
        TransferState.Completed => "Success", TransferState.Failed or TransferState.Quota or TransferState.Repairing => "Warning",
        TransferState.Downloading or TransferState.Verifying => "Accent", _ => "Muted"
    });
    public System.Windows.Media.Brush StatusBrush => ThemeManager.GetBrush(State switch
    {
        TransferState.Completed => "Success",
        TransferState.Failed or TransferState.Quota or TransferState.Repairing => "Warning",
        TransferState.Downloading or TransferState.Verifying or TransferState.Resolving => "Accent",
        _ => "Muted"
    });
    public System.Windows.Media.Brush StatusSoftBrush => ThemeManager.GetBrush(State switch
    {
        TransferState.Completed => "SuccessSoft",
        TransferState.Failed or TransferState.Quota or TransferState.Repairing => "WarningSoft",
        TransferState.Downloading or TransferState.Verifying or TransferState.Resolving => "AccentSoft",
        _ => "Sidebar"
    });
    public string StatusGlyph => State switch
    {
        TransferState.Completed => "\uE73E",
        TransferState.Downloading => "\uE896",
        TransferState.Verifying or TransferState.Repairing => "\uE895",
        TransferState.Resolving => "\uE946",
        TransferState.Failed or TransferState.Quota => "\uE7BA",
        TransferState.Paused or TransferState.Pausing => "\uE769",
        _ => "\uE823"
    };
    public string Detail => State switch
    {
        TransferState.Quota => !string.IsNullOrEmpty(ActivityDetail) ? ActivityDetail : !string.IsNullOrEmpty(Error) ? UserText.Compact(Error) : "等待配额恢复",
        TransferState.Failed => !string.IsNullOrEmpty(Error) ? UserText.Compact(Error) : "下载失败，请重试。",
        TransferState.Verifying => "正在校验文件…",
        TransferState.Repairing => "正在修复文件…",
        TransferState.Completed => "下载完成",
        TransferState.Downloading when Speed > 0 => "剩余约 " + Format.Duration((Remote.Size - Completed) / Speed),
        TransferState.Paused => "已暂停",
        TransferState.Pausing => "正在暂停…",
        TransferState.Queued => "等待开始",
        _ => ""
    };
    public string DetailsText => !string.IsNullOrEmpty(Error) && State is not (TransferState.Failed or TransferState.Quota)
        ? Detail + "\n\n上次错误：" + UserText.Compact(Error) : Detail;
    public string ActionLabel => IsRemoving ? "移除中…" : State switch
    {
        TransferState.Completed => "打开位置", TransferState.Downloading or TransferState.Resolving or TransferState.Verifying or TransferState.Repairing => "暂停",
        TransferState.Queued => "暂停", TransferState.Pausing => "暂停中", TransferState.Quota => "暂停等待", TransferState.Failed => "重试", _ => "继续"
    };
    public bool IsActive => State is TransferState.Downloading or TransferState.Resolving or TransferState.Verifying or TransferState.Pausing or TransferState.Repairing;
    public bool IsBusyPhase => State is TransferState.Resolving or TransferState.Verifying or TransferState.Repairing;
    public void Refresh()
    {
        foreach (var property in new[] { nameof(Name), nameof(CategoryBrush), nameof(CategorySoftBrush), nameof(CategoryGlyph), nameof(Percentage), nameof(ProgressValue), nameof(ProgressText), nameof(SizeText), nameof(SpeedText), nameof(StatusText), nameof(StatusColor), nameof(StatusBrush), nameof(StatusSoftBrush), nameof(StatusGlyph), nameof(Detail), nameof(DetailsText), nameof(ActionLabel), nameof(IsActive), nameof(IsBusyPhase), nameof(HasError), nameof(HasRepairOrVerifyDetail), nameof(RepairSummaryText) }) Notify(property);
    }
}

public sealed record TransferLogEntry(string Time, string Category, string Message);

public sealed class TransferGroupHeader(string batchId, string title) : Observable
{
    public string BatchId { get; } = batchId;
    public string Title { get; } = title;
    private bool isExpanded = true;
    private int totalCount;
    private int completedCount;
    private long totalBytes;
    private long completedBytes;
    private double speed;
    private bool hasActive;
    private bool hasPausedOrFailed;
    public bool IsExpanded { get => isExpanded; set { if (Set(ref isExpanded, value)) Notify(nameof(ChevronGlyph)); } }
    public string ChevronGlyph => IsExpanded ? "\uE70D" : "\uE76C";
    public int TotalCount { get => totalCount; private set => Set(ref totalCount, value); }
    public int CompletedCount { get => completedCount; private set => Set(ref completedCount, value); }
    public double Progress => totalBytes <= 0 ? (completedCount == totalCount && totalCount > 0 ? 100 : 0) : Math.Clamp(completedBytes * 100d / totalBytes, 0, 100);
    public string SummaryText => $"{CompletedCount} / {TotalCount} 个文件 · {Format.Bytes(completedBytes)} / {Format.Bytes(totalBytes)}";
    public string SpeedText => speed > 0 ? Format.Bytes((long)speed) + "/s" : $"{Progress:0.0}%";
    public bool HasActive => hasActive;
    public bool HasPausedOrFailed => hasPausedOrFailed;
    public void UpdateFrom(IReadOnlyList<TransferItem> members)
    {
        TotalCount = members.Count;
        CompletedCount = members.Count(m => m.State == TransferState.Completed);
        totalBytes = members.Sum(m => m.Remote.Size);
        completedBytes = members.Sum(m => m.State == TransferState.Completed ? m.Remote.Size : Math.Clamp(m.Completed, 0, m.Remote.Size));
        speed = members.Sum(m => m.Speed);
        hasActive = members.Any(m => m.IsActive || m.State is TransferState.Queued or TransferState.Quota);
        hasPausedOrFailed = members.Any(m => m.State is TransferState.Paused or TransferState.Failed or TransferState.Quota);
        foreach (var p in new[] { nameof(Progress), nameof(SummaryText), nameof(SpeedText), nameof(HasActive), nameof(HasPausedOrFailed) }) Notify(p);
    }
}

public enum ToastSeverity { Info, Success, Warning, Error }
public sealed class ToastMessage : Observable
{
    private readonly double totalDurationMs;
    private double remainingMs;
    private bool isHovered;
    private bool isClosing;
    private readonly Action? onAction;
    private readonly Action<ToastMessage>? requestDismiss;

    public ToastMessage(string message, ToastSeverity severity = ToastSeverity.Info, bool sticky = false,
        string? actionLabel = null, Action? onAction = null, Action<ToastMessage>? requestDismiss = null, double durationMs = 4200)
    {
        Message = message;
        Severity = severity;
        Sticky = sticky;
        ActionLabel = actionLabel;
        this.onAction = onAction;
        this.requestDismiss = requestDismiss;
        totalDurationMs = Math.Max(500, durationMs);
        remainingMs = totalDurationMs;
        ActionCommand = new ActionCommand(_ =>
        {
            this.onAction?.Invoke();
            this.requestDismiss?.Invoke(this);
        }, _ => HasAction);
    }

    public Guid Id { get; } = Guid.NewGuid();
    public string Message { get; }
    public ToastSeverity Severity { get; }
    public bool Sticky { get; }
    public string? ActionLabel { get; }
    public ICommand ActionCommand { get; }
    public bool HasAction => !string.IsNullOrWhiteSpace(ActionLabel) && onAction is not null;
    public bool ShowCountdown => !Sticky;
    public bool IsHovered { get => isHovered; set => Set(ref isHovered, value); }
    public bool IsClosing { get => isClosing; internal set => Set(ref isClosing, value); }
    public double TotalDurationMs => totalDurationMs;
    public double RemainingMs => Sticky ? totalDurationMs : remainingMs;
    public double RemainingRatio => Sticky ? 1.0 : Math.Clamp(remainingMs / totalDurationMs, 0.0, 1.0);
    public double RemainingPercent => RemainingRatio * 100.0;

    public bool Advance(double elapsedMs)
    {
        if (Sticky || IsHovered || IsClosing || elapsedMs <= 0) return false;
        remainingMs = Math.Max(0, remainingMs - elapsedMs);
        Notify(nameof(RemainingPercent));
        return remainingMs <= 0;
    }

    public string Glyph => Severity switch
    {
        ToastSeverity.Success => "\uE73E",
        ToastSeverity.Warning => "\uE7BA",
        ToastSeverity.Error => "\uEA39",
        _ => "\uE946"
    };
    public System.Windows.Media.Brush AccentBrush => ThemeManager.GetBrush(Severity switch
    {
        ToastSeverity.Success => "Success",
        ToastSeverity.Warning => "Warning",
        ToastSeverity.Error => "Danger",
        _ => "Accent"
    });
    public System.Windows.Media.Brush SoftBrush => ThemeManager.GetBrush(Severity switch
    {
        ToastSeverity.Success => "SuccessSoft",
        ToastSeverity.Warning => "WarningSoft",
        ToastSeverity.Error => "DangerSoft",
        _ => "AccentSoft"
    });
}

public static class Format
{
    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = Math.Max(0, bytes); var i = 0;
        while (value >= 1024 && i < units.Length - 1) { value /= 1024; i++; }
        return $"{value:0.#} {units[i]}";
    }
    public static string Duration(double seconds) => seconds >= 3600 ? $"{seconds / 3600:0.#} 小时" : seconds >= 60 ? $"{seconds / 60:0} 分钟" : $"{Math.Max(1, seconds):0} 秒";
}

public enum ThemeMode { System, Light, Dark }
public enum WindowCloseAction { HideToTray, Exit }
public enum QueueDensity { Comfortable, Compact }
public enum WorkspaceMode { Queue, Import, Preferences }
public sealed record AppSettings(string DownloadDirectory, int ParallelFiles = 3, int Connections = 3, int SpeedLimitKB = 0, string ApplicationKey = "",
    ThemeMode Theme = ThemeMode.System, int WindowWidth = 1440, int WindowHeight = 900, bool StartMaximized = false,
    int AddWindowWidth = 1260, int AddWindowHeight = 860, bool AddStartMaximized = false,
    bool DeleteLocalFilesOnRemove = false, WindowCloseAction CloseAction = WindowCloseAction.HideToTray, int PreviewConcurrency = 2, int PreviewConnections = 3,
    double? WindowLeft = null, double? WindowTop = null, QueueDensity QueueDensity = QueueDensity.Comfortable, bool GroupByBatch = true, bool ClipboardWatchEnabled = true,
    bool AutoCheckUpdates = true, bool EnableAnimations = true);
public sealed record SavedTransfer(Guid Id, RemoteFile Remote, string Destination, DateTimeOffset Added, TransferState State, long Completed, string Error,
    string? BatchId = null, string? BatchTitle = null, int SortOrder = 0);
