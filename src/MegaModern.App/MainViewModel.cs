using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Shell;
using System.Windows.Threading;
using MegaModern.Core;

namespace MegaModern.App;

public enum DuplicateImportAction { Cancel, SkipDuplicates, OpenQueue }
public sealed record DuplicateFileNotice(TransferItem ExistingItem, RemoteFile IncomingFile);
public readonly record struct AddFilesResult(int AddedCount, int DuplicateCount, bool Cancelled, bool OpenQueue);

public sealed class MainViewModel : Observable
{
    private readonly AppStore store;
    private readonly Func<IMegaApi>? apiFactory;
    private readonly HttpClient http;
    private readonly Func<IReadOnlyList<string>, Task> deleteLocalFiles;
    public Func<TransferItem, bool, bool?>? ConfirmRemoval { get; set; }
    public Func<IReadOnlyList<TransferItem>, bool, bool?>? ConfirmBatchRemoval { get; set; }
    public Func<IReadOnlyList<DuplicateFileNotice>, int, DuplicateImportAction>? ConfirmDuplicateImport { get; set; }
    internal Action<TransferItem>? LocateFileHandler { get; set; }
    private readonly BandwidthGate bandwidth = new();
    private readonly double[] speedRing = new double[60];
    private double[] speedHistorySnapshot = new double[60];
    private readonly Dictionary<string, TransferGroupHeader> groupHeaders = [];
    private readonly List<TransferItem> selectedTransfers = [];
    private TransferItem? selectedTransfer;
    private bool inspectorOpen;
    private WorkspaceMode activeWorkspace = WorkspaceMode.Queue;
    private string? pendingClipboardText;
    private string? dismissedClipboardHash;
    private int clipboardLinkCount;
    private bool hasClipboardBanner;
    private ImportStudioViewModel? importStudio;
    private readonly Dictionary<Guid, (CancellationTokenSource Cts, Task Work)> running = [];
    private readonly Dictionary<Guid, TaskCompletionSource> pendingRemovals = [];
    private CancellationTokenSource? heartbeatCts;
    private Task? heartbeatWork;
    private readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private long lastToastTickTimestamp;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly CancellationTokenSource lifetime = new();
    private readonly QuotaWait quotaWait = new();
    private double quotaBlockInitialSeconds;
    private QuotaEstimate? quotaEstimate;
    private RemoteFile? quotaFile;
    private Task? quotaWork;
    private CancellationTokenSource? quotaCancellation;
    private bool queryingQuota;
    private bool networkDirty;
    private int networkVersion;
    private DateTimeOffset lastQuotaQuery, lastSave;
    private long sessionBytes;
    private bool closing;
    private bool saving;
    private bool clearingCompleted;
    private bool initialized;
    private bool persistenceHealthy = true;
    private bool storageBlocked;
    private readonly SemaphoreSlim persistence = new(1, 1);
    private string search = "";
    private string filter = "全部任务";
    private string notice = "";
    private bool noticeVisible;
    private AppSettings settings = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "MegaModern"));

    public ObservableCollection<TransferItem> Items { get; } = [];
    public ObservableCollection<object> QueueEntries { get; } = [];
    public ObservableCollection<ToastMessage> Toasts { get; } = [];
    public ICollectionView TasksView { get; }
    public ActionCommand ItemAction { get; }
    public ActionCommand RemoveItem { get; }
    public ActionCommand ShowDetails { get; }
    public ActionCommand CopySource { get; }
    public ActionCommand OpenItemFolder { get; }
    public ActionCommand PrioritizeItem { get; }
    public ActionCommand PauseAll { get; }
    public ActionCommand ResumeAll { get; }
    public ActionCommand ClearCompleted { get; }
    public ActionCommand OpenDownloads { get; }
    public ActionCommand EmptyActionCommand { get; }
    public ActionCommand DismissNotice { get; }
    public ActionCommand DismissToast { get; }
    public ActionCommand FilterCommand { get; }
    public ActionCommand RefreshQuota { get; }
    public ActionCommand ToggleCompactView { get; }
    public ActionCommand ToggleGroupByBatch { get; }
    public ActionCommand ToggleInspector { get; }
    public ActionCommand CloseInspector { get; }
    public ActionCommand ToggleGroupExpand { get; }
    public ActionCommand PauseGroup { get; }
    public ActionCommand ResumeGroup { get; }
    public ActionCommand RemoveGroup { get; }
    public ActionCommand ResumeSelected { get; }
    public ActionCommand PauseSelected { get; }
    public ActionCommand PrioritizeSelected { get; }
    public ActionCommand RemoveSelected { get; }
    public ActionCommand SetSpeedLimitPreset { get; }
    public ActionCommand AdjustParallelFiles { get; }
    public ActionCommand AdjustConnections { get; }
    public ActionCommand OpenImportWorkspace { get; }
    public ActionCommand OpenPreferencesWorkspace { get; }
    public ActionCommand AcceptClipboardLinks { get; }
    public ActionCommand DismissClipboardBanner { get; }
    public ActionCommand OpenUpdateSettings { get; }
    public ActionCommand StartUpdateFromBanner { get; }
    public ActionCommand DismissUpdateBanner { get; }
    public UpdateViewModel Updater { get; }
    public string AppVersionText => Updater.CurrentVersionText;
    public bool ShowUpdateBanner => Updater.HasUpdateBanner && !HasClipboardBanner;
    public ImportStudioViewModel ImportStudio => importStudio ??= CreateImportStudio();

    public MainViewModel(AppStore? store = null, Func<IMegaApi>? apiFactory = null, HttpMessageHandler? transport = null,
        Func<IReadOnlyList<string>, Task>? deleteLocalFiles = null, Func<IUpdateService>? updateServiceFactory = null)
    {
        this.store = store ?? new(); this.apiFactory = apiFactory;
        this.deleteLocalFiles = deleteLocalFiles ?? WindowsRecycleBin.DeleteAsync;
        Updater = new UpdateViewModel(this.store.Root, Inform, () => Items.Any(t => t.IsActive), updateServiceFactory);
        Updater.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(UpdateViewModel.HasUpdateBanner) or nameof(UpdateViewModel.HasBadgeDot))
                Notify(nameof(ShowUpdateBanner));
        };
        http = new(transport ?? new SocketsHttpHandler { MaxConnectionsPerServer = 128, PooledConnectionLifetime = TimeSpan.FromMinutes(5), AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"MegaModern/{Updater.CurrentVersion}");
        TasksView = CollectionViewSource.GetDefaultView(Items);
        TasksView.Filter = Matches;
        ItemAction = new(p => { if (p is TransferItem item) Act(item); }, p => p is TransferItem { IsRemoving: false });
        RemoveItem = new(p => { if (p is TransferItem item) _ = RemoveAsync(item); }, p => p is TransferItem { IsRemoving: false });
        ShowDetails = new(p => { if (p is TransferItem item) OpenInspectorFor(item); });
        CopySource = new(p => Safe(() =>
        {
            if (p is TransferItem item)
            {
                Clipboard.SetText(item.Remote.FolderHandle is null ? $"https://mega.nz/file/{item.Remote.Handle}#{item.Remote.Key}" : $"文件夹内文件：{item.Name}\n保存位置：{item.Destination}");
                item.MarkCopiedTransient();
                Inform("已复制到剪贴板。", ToastSeverity.Success);
            }
        }));
        OpenItemFolder = new(p =>
        {
            if (p is TransferItem item) LocateItemFile(item);
        });
        PrioritizeItem = new(p => { if (p is TransferItem item) _ = PrioritizeAsync([item]); }, p => p is TransferItem { IsRemoving: false });
        PauseAll = new(_ => { foreach (var item in Items.Where(t => t.IsActive || t.State is TransferState.Queued or TransferState.Quota).ToArray()) Pause(item); Update(); }, _ => CanPauseAll);
        ResumeAll = new(_ => { foreach (var item in Items.Where(t => !t.IsRemoving && t.State is (TransferState.Paused or TransferState.Failed or TransferState.Quota))) { item.Error = ""; item.State = TransferState.Queued; } Update(); if (quotaWait.IsBlocked) StartQuotaCheck(true); Pump(); }, _ => CanResumeAll);
        ClearCompleted = new(p => { _ = ClearCompletedAsync(); }, _ => !closing && !storageBlocked && !clearingCompleted && Items.Any(t => t.State == TransferState.Completed && !t.IsRemoving));
        OpenDownloads = new(_ => OpenDirectory(settings.DownloadDirectory));
        EmptyActionCommand = new(_ => ExecuteEmptyRecovery());
        DismissNotice = new(_ => { NoticeVisible = false; StopToastTimer(); Toasts.Clear(); });
        DismissToast = new(p => { if (p is ToastMessage toast) DismissToastCore(toast); });
        FilterCommand = new(p => { ActiveWorkspace = WorkspaceMode.Queue; Filter = p as string ?? "全部任务"; });
        OpenImportWorkspace = new(_ => { ImportStudio.SyncDefaultDirectory(settings.DownloadDirectory); ActiveWorkspace = WorkspaceMode.Import; });
        OpenPreferencesWorkspace = new(_ => ActiveWorkspace = WorkspaceMode.Preferences);
        AcceptClipboardLinks = new(_ =>
        {
            if (string.IsNullOrWhiteSpace(pendingClipboardText)) return;
            var text = pendingClipboardText;
            dismissedClipboardHash = ComputeShortHash(text);
            ClearClipboardBanner();
            ImportStudio.SyncDefaultDirectory(settings.DownloadDirectory);
            ActiveWorkspace = WorkspaceMode.Import;
            ImportStudio.PrepareIncomingLinks(text, autoParse: true);
        });
        DismissClipboardBanner = new(_ =>
        {
            if (!string.IsNullOrWhiteSpace(pendingClipboardText)) dismissedClipboardHash = ComputeShortHash(pendingClipboardText);
            ClearClipboardBanner();
        });
        OpenUpdateSettings = new(_ => ActiveWorkspace = WorkspaceMode.Preferences);
        StartUpdateFromBanner = new(_ =>
        {
            ActiveWorkspace = WorkspaceMode.Preferences;
            _ = Updater.DownloadAndApplyAsync();
        });
        DismissUpdateBanner = new(_ => Updater.DismissBanner());
        ToggleCompactView = new(_ => _ = SetQueueDensityAsync(IsCompactView ? QueueDensity.Comfortable : QueueDensity.Compact));
        ToggleGroupByBatch = new(_ => _ = SetGroupByBatchAsync(!GroupByBatch));
        ToggleInspector = new(_ =>
        {
            if (InspectorOpen) InspectorOpen = false;
            else
            {
                SelectedTransfer ??= TasksView.Cast<TransferItem>().FirstOrDefault() ?? Items.FirstOrDefault();
                InspectorOpen = SelectedTransfer is not null;
            }
        });
        CloseInspector = new(_ => InspectorOpen = false);
        ToggleGroupExpand = new(p => { if (p is TransferGroupHeader header) { header.IsExpanded = !header.IsExpanded; RebuildQueueEntries(); } });
        PauseGroup = new(p => { if (p is TransferGroupHeader header) { foreach (var item in GroupMembers(header.BatchId).Where(t => t.IsActive || t.State is TransferState.Queued or TransferState.Quota).ToArray()) Pause(item); Update(); } });
        ResumeGroup = new(p => { if (p is TransferGroupHeader header) { foreach (var item in GroupMembers(header.BatchId).Where(t => !t.IsRemoving && t.State is (TransferState.Paused or TransferState.Failed or TransferState.Quota))) { item.Error = ""; item.State = TransferState.Queued; } Update(); if (quotaWait.IsBlocked) StartQuotaCheck(true); Pump(); } });
        RemoveGroup = new(p => { if (p is TransferGroupHeader header) _ = RemoveBatchAsync(GroupMembers(header.BatchId).ToArray()); });
        ResumeSelected = new(_ => { foreach (var item in selectedTransfers.Where(t => !t.IsRemoving && t.State is (TransferState.Paused or TransferState.Failed or TransferState.Quota)).ToArray()) { item.Error = ""; item.State = TransferState.Queued; } Update(); if (quotaWait.IsBlocked) StartQuotaCheck(true); Pump(); Inform("已继续选中任务。", ToastSeverity.Success); }, _ => selectedTransfers.Count > 0);
        PauseSelected = new(_ => { foreach (var item in selectedTransfers.Where(t => t.IsActive || t.State is TransferState.Queued or TransferState.Quota).ToArray()) Pause(item); Update(); Inform("已暂停选中任务。"); }, _ => selectedTransfers.Count > 0);
        PrioritizeSelected = new(_ => _ = PrioritizeAsync(selectedTransfers.ToArray()), _ => selectedTransfers.Count > 0);
        RemoveSelected = new(_ => _ = RemoveBatchAsync(selectedTransfers.ToArray()), _ => selectedTransfers.Count > 0);
        SetSpeedLimitPreset = new(p => { if (p is string text && int.TryParse(text, out var kb)) _ = ApplySpeedLimitAsync(kb); else if (p is int v) _ = ApplySpeedLimitAsync(v); });
        AdjustParallelFiles = new(p => { if (p is string text && int.TryParse(text, out var delta)) _ = ApplyQuickConcurrencyAsync(Math.Clamp(settings.ParallelFiles + delta, 1, 5), settings.Connections); });
        AdjustConnections = new(p => { if (p is string text && int.TryParse(text, out var delta)) _ = ApplyQuickConcurrencyAsync(settings.ParallelFiles, Math.Clamp(settings.Connections + delta, 1, 8)); });
        ThemeManager.Changed += RefreshTheme;
        RefreshQuota = new(_ => StartQuotaCheck(true), _ => !queryingQuota && initialized && !closing);
        toastTimer.Tick += (_, _) => FlushToastTimer();
    }

    public string Search { get => search; set { if (Set(ref search, value)) { TasksView.Refresh(); RebuildQueueEntries(); EmptyChanged(); } } }
    public string Filter { get => filter; set { if (Set(ref filter, value)) { TasksView.Refresh(); RebuildQueueEntries(); EmptyChanged(); } } }
    public string Notice { get => notice; private set => Set(ref notice, value); }
    public bool NoticeVisible { get => noticeVisible; set => Set(ref noticeVisible, value); }
    public AppSettings Settings => settings;
    public string DataDirectory => store.Root;
    public IReadOnlyList<double> SpeedHistory => speedHistorySnapshot;
    public bool IsCompactView => settings.QueueDensity == QueueDensity.Compact;
    public bool GroupByBatch => settings.GroupByBatch;
    public string DensityLabel => IsCompactView ? "紧凑列表" : "舒适卡片";
    public string GroupLabel => GroupByBatch ? "按批次分组" : "平铺列表";
    public TransferItem? SelectedTransfer { get => selectedTransfer; set { if (Set(ref selectedTransfer, value)) { Notify(nameof(HasSelectedTransfer)); if (value is null) InspectorOpen = false; } } }
    public bool HasSelectedTransfer => selectedTransfer is not null;
    public bool InspectorOpen { get => inspectorOpen; set => Set(ref inspectorOpen, value); }
    public int SelectedCount => selectedTransfers.Count;
    public bool HasMultiSelection => selectedTransfers.Count >= 2;
    public string SelectedSummary => $"已选 {selectedTransfers.Count} 个任务";
    public int ParallelFilesValue => settings.ParallelFiles;
    public int ConnectionsValue => settings.Connections;
    public bool CanDecreaseParallel => settings.ParallelFiles > 1;
    public bool CanIncreaseParallel => settings.ParallelFiles < 5;
    public bool CanDecreaseConnections => settings.Connections > 1;
    public bool CanIncreaseConnections => settings.Connections < 8;
    public WorkspaceMode ActiveWorkspace
    {
        get => activeWorkspace;
        set
        {
            if (Set(ref activeWorkspace, value))
            {
                Notify(nameof(IsQueueWorkspace));
                Notify(nameof(IsImportWorkspace));
                Notify(nameof(IsPreferencesWorkspace));
                if (value == WorkspaceMode.Import) importStudio?.SyncQueueStates();
            }
        }
    }
    public bool IsQueueWorkspace => activeWorkspace == WorkspaceMode.Queue;
    public bool IsImportWorkspace => activeWorkspace == WorkspaceMode.Import;
    public bool IsPreferencesWorkspace => activeWorkspace == WorkspaceMode.Preferences;
    public bool HasClipboardBanner { get => hasClipboardBanner; private set { if (Set(ref hasClipboardBanner, value)) Notify(nameof(ShowUpdateBanner)); } }
    public int ClipboardLinkCount { get => clipboardLinkCount; private set { if (Set(ref clipboardLinkCount, value)) Notify(nameof(ClipboardBannerText)); } }
    public string ClipboardBannerText => $"检测到剪贴板中有 {ClipboardLinkCount} 条 MEGA 链接";
    public bool IsEmpty => TasksView.IsEmpty;
    public bool IsSearchEmpty => IsEmpty && !string.IsNullOrWhiteSpace(Search);
    public bool IsFilteredCategoryEmpty => IsEmpty && string.IsNullOrWhiteSpace(Search) && Items.Count > 0 && Filter != "全部任务";
    public string EmptyGlyph => IsSearchEmpty ? "\uE721" : IsFilteredCategoryEmpty ? (Filter == "已完成" ? "\uE73E" : Filter == "需要处理" ? "\uE946" : "\uE8FD") : "\uE896";
    public string EmptyTitle => !string.IsNullOrWhiteSpace(Search) ? "没有匹配的文件" : Items.Count == 0 ? "暂无下载任务" : $"暂无“{Filter}”任务";
    public string EmptyDescription => !string.IsNullOrWhiteSpace(Search)
        ? $"未找到包含“{Search.Trim()}”的任务，可更换关键词或清空搜索条件。"
        : Items.Count == 0 ? "添加 MEGA 分享链接以开始高速下载与视频选片。" : "当前状态分类下没有任务，可切回全部任务查看其他下载进度。";
    public string EmptyHint => Items.Count == 0 ? "支持单文件、公开文件夹与 .txt 批量链接文件" : $"当前队列共有 {Items.Count} 个任务";
    public string EmptyActionLabel => IsSearchEmpty ? "清空搜索" : IsFilteredCategoryEmpty ? "查看全部任务" : "新建下载";
    public bool CanPauseAll => !closing && Items.Any(t => !t.IsRemoving && (t.IsActive || t.State is TransferState.Queued or TransferState.Quota));
    public bool CanResumeAll => !closing && !storageBlocked && Items.Any(t => !t.IsRemoving && t.State is TransferState.Paused or TransferState.Failed or TransferState.Quota);
    public int TotalCount => Items.Count;
    public int ActiveCount => Items.Count(t => t.IsActive || t.State == TransferState.Queued);
    public int PausedCount => Items.Count(t => t.State == TransferState.Paused);
    public int CompletedCount => Items.Count(t => t.State == TransferState.Completed);
    public int AttentionCount => Items.Count(t => t.State is TransferState.Failed or TransferState.Quota);
    public bool HasTotalItems => TotalCount > 0;
    public bool HasActiveItems => ActiveCount > 0;
    public bool HasPausedItems => PausedCount > 0;
    public bool HasCompletedItems => CompletedCount > 0;
    public bool HasAttentionItems => AttentionCount > 0;
    public string TotalSpeed => Format.Bytes((long)Items.Sum(t => t.Speed)) + "/s";
    public string RemainingSize => Format.Bytes(Items.Where(t => t.State != TransferState.Completed).Sum(t => Math.Max(0, t.Remote.Size - t.Completed)));
    public string CompletedSize => Format.Bytes(Items.Where(t => t.State == TransferState.Completed).Sum(t => t.Remote.Size));
    public string ConnectionSummary => $"{settings.ParallelFiles} 个并行任务 · 每文件 {settings.Connections} 条连接";
    public string LimitSummary => settings.SpeedLimitKB == 0 ? "不限速" : $"全局限速 {Format.Bytes(settings.SpeedLimitKB * 1024L)}/s";
    public string SessionTraffic => "本次已接收 " + Format.Bytes(Interlocked.Read(ref sessionBytes));
    public string QuotaTitle => queryingQuota ? "正在查询配额…" : quotaWait.IsBlocked ? "配额已用尽" : quotaEstimate?.State switch
    {
        QuotaState.Sufficient => "预计配额足够", QuotaState.Low => "预计接近限额", QuotaState.Insufficient => "预计队列配额不足", _ => "配额状态未知"
    };
    public string QuotaDescription => quotaWait.IsBlocked
        ? quotaWait.ExpectedRetryAt is not null ? quotaWait.Remaining > TimeSpan.Zero ? "约 " + Format.Duration(quotaWait.Remaining.TotalSeconds) + "后复查" : "等待复查"
            : "恢复时间未知"
        : quotaEstimate is null ? "添加文件后可查询" : "更新于 " + quotaEstimate.CheckedAt.ToLocalTime().ToString("HH:mm:ss");
    public string QuotaTooltip => "配额和恢复时间为预估。更换网络后可刷新。\n接收流量仅统计本软件，包含预览和重试。";
    public bool IsQuotaQuerying => queryingQuota;
    public System.Windows.Media.Brush QuotaIndicatorBrush => ThemeManager.GetBrush(
        quotaWait.IsBlocked || quotaEstimate?.State is QuotaState.Insufficient or QuotaState.Low ? "Warning" :
        quotaEstimate?.State == QuotaState.Sufficient ? "Success" :
        queryingQuota ? "Accent" : "Muted");
    public double QuotaBarValue
    {
        get
        {
            if (quotaWait.IsBlocked)
            {
                if (quotaWait.ExpectedRetryAt is not null && quotaBlockInitialSeconds > 0)
                    return Math.Clamp((1.0 - quotaWait.Remaining.TotalSeconds / quotaBlockInitialSeconds) * 100.0, 8.0, 98.0);
                return 24.0;
            }
            return quotaEstimate?.State switch
            {
                QuotaState.Sufficient => 100.0,
                QuotaState.Low => 38.0,
                QuotaState.Insufficient => 14.0,
                _ => queryingQuota ? 50.0 : 0.0
            };
        }
    }
    public double OverallProgress
    {
        get
        {
            if (Items.Count == 0) return 0;
            if (Items.All(t => t.State == TransferState.Completed)) return 100;
            var total = Items.Sum(t => (double)t.Remote.Size);
            return total > 0 ? Math.Clamp(Items.Sum(t => (double)Math.Clamp(t.Completed, 0, t.Remote.Size)) * 100 / total, 0, 99.9) : 0;
        }
    }
    public string OverallProgressText => $"总进度  {OverallProgress:0.0}%";
    public TaskbarItemProgressState TaskbarProgressState
    {
        get
        {
            if (Items.Count == 0 || Items.All(t => t.State == TransferState.Completed)) return TaskbarItemProgressState.None;
            if (Items.Any(t => t.State is TransferState.Failed or TransferState.Quota)) return TaskbarItemProgressState.Error;
            if (Items.Any(t => t.IsActive || t.State == TransferState.Queued)) return TaskbarItemProgressState.Normal;
            if (Items.Any(t => t.State is TransferState.Paused or TransferState.Pausing)) return TaskbarItemProgressState.Paused;
            return TaskbarItemProgressState.None;
        }
    }
    public double TaskbarProgressValue
    {
        get
        {
            if (TaskbarProgressState == TaskbarItemProgressState.None) return 0;
            var value = OverallProgress / 100.0;
            return TaskbarProgressState == TaskbarItemProgressState.Error ? Math.Max(0.08, value) : Math.Clamp(value, 0, 1);
        }
    }
    public string OverallEta
    {
        get
        {
            var pending = Items.Where(t => t.State != TransferState.Completed).ToArray();
            if (Items.Count == 0) return "预计剩余 —";
            if (pending.Length == 0) return "全部完成";
            if (pending.Any(t => t.State == TransferState.Quota)) return "等待配额，暂无法估算";
            if (pending.Any(t => t.State == TransferState.Failed)) return "有失败任务，暂无法估算";
            if (pending.Any(t => t.State is TransferState.Paused or TransferState.Pausing)) return "有暂停任务，暂无法估算";
            if (pending.Any(t => t.State == TransferState.Repairing)) return "正在修复，暂无法估算";
            var remaining = pending.Sum(t => (double)Math.Max(0, t.Remote.Size - t.Completed));
            if (remaining == 0) return "传输完成，正在校验";
            var rate = pending.Where(t => t.State == TransferState.Downloading).Sum(t => t.Speed);
            return rate > 0 ? "预计剩余约 " + Format.Duration(remaining / rate) : "预计剩余 —";
        }
    }

    private bool Matches(object item)
    {
        var task = (TransferItem)item;
        var match = Filter switch
        {
            "进行中" => task.IsActive || task.State == TransferState.Queued,
            "已暂停" => task.State == TransferState.Paused,
            "已完成" => task.State == TransferState.Completed,
            "需要处理" => task.State is TransferState.Failed or TransferState.Quota,
            _ => true
        };
        return match && (string.IsNullOrWhiteSpace(Search) || task.Name.Contains(Search, StringComparison.CurrentCultureIgnoreCase));
    }

    public async Task InitializeAsync()
    {
        try { settings = await store.LoadSettingsAsync(); }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        { Inform("设置读取失败，已使用默认设置。原设置已保留：" + e.Message); }
        try
        {
            var saved = await store.LoadQueueAsync();
            var ordered = saved.Select((item, index) => (item, index)).OrderBy(x => x.item.SortOrder == 0 ? x.index : x.item.SortOrder).ThenBy(x => x.index);
            foreach (var (item, index) in ordered)
            {
                if (item.Remote is null || string.IsNullOrWhiteSpace(item.Destination)) throw new IOException("队列中存在无效任务。");
                var restored = new TransferItem { Id = item.Id, Remote = item.Remote, Destination = item.Destination, Added = item.Added,
                    BatchId = item.BatchId, BatchTitle = item.BatchTitle, SortOrder = index,
                    State = item.State == TransferState.Completed ? TransferState.Completed : TransferState.Paused,
                    Completed = item.Completed, Error = item.Error };
                Attach(restored);
            }
            if (Items.Any(t => t.State == TransferState.Paused)) Inform("已恢复下载列表。");
        }
        catch (Exception e) when (e is IOException or CryptographicException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            Items.Clear();
            var original = Path.Combine(store.Root, "queue.dat");
            try { if (File.Exists(original)) File.Move(original, original + ".unreadable-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss")); }
            catch (Exception move) when (move is IOException or UnauthorizedAccessException) { storageBlocked = true; }
            Inform("原队列无法读取，已保留以便恢复。数据目录：" + store.Root + "。原因：" + e.Message, ToastSeverity.Error, sticky: true);
        }
        bandwidth.BytesPerSecond = settings.SpeedLimitKB * 1024L;
        FluentMotion.UserEnabled = settings.EnableAnimations;
        ThemeManager.Apply(settings.Theme);
        if (importStudio is not null)
        {
            importStudio.SyncDefaultDirectory(settings.DownloadDirectory, force: true);
            importStudio.PreviewConcurrency = settings.PreviewConcurrency;
        }
        initialized = true; NetworkChange.NetworkAddressChanged += NetworkChanged; StartHeartbeat(); Update();
    }

    private void StartHeartbeat()
    {
        heartbeatCts?.Cancel();
        heartbeatCts?.Dispose();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        heartbeatCts = cts;
        heartbeatWork = RunHeartbeatAsync(cts.Token);
    }

    private async Task RunHeartbeatAsync(CancellationToken ct)
    {
        using var period = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await period.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (ct.IsCancellationRequested || closing) break;
                await dispatcher.InvokeAsync(async () =>
                {
                    if (!initialized || closing) return;
                    RecordSpeedSample();
                    QuotaChanged();
                    if (networkDirty || quotaWait.CheckDue || !quotaWait.IsBlocked && DateTimeOffset.UtcNow - lastQuotaQuery >= TimeSpan.FromMinutes(1)) StartQuotaCheck(networkDirty);
                    if (!saving && DateTimeOffset.UtcNow - lastSave >= TimeSpan.FromSeconds(3)) { lastSave = DateTimeOffset.UtcNow; await PersistAsync(); }
                }, DispatcherPriority.Normal, ct).Task.Unwrap().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    public IMegaApi CreateApi() => apiFactory?.Invoke() ?? new MegaApi(http, settings.ApplicationKey);

    private void CountBytes(int bytes) => Interlocked.Add(ref sessionBytes, bytes);
    private void QuotaChanged()
    {
        foreach (var property in new[] { nameof(SessionTraffic), nameof(QuotaTitle), nameof(QuotaDescription), nameof(QuotaTooltip), nameof(IsQuotaQuerying), nameof(QuotaIndicatorBrush), nameof(QuotaBarValue) }) Notify(property);
        foreach (var item in Items.Where(t => t.State == TransferState.Quota))
            item.ActivityDetail = QuotaDescription + "";
        importStudio?.NotifyState();
        CommandManager.InvalidateRequerySuggested();
    }
    public void ReportQuota(MegaException error, RemoteFile? file = null)
    {
        quotaBlockInitialSeconds = Math.Max(1.0, error.RetryAfterSeconds ?? 300);
        quotaWait.Block(error.RetryAfterSeconds); quotaFile = file ?? quotaFile; QuotaChanged();
    }
    public async Task<VideoPreviewResult> PreviewVideoAsync(RemoteFile file, IProgress<VideoPreviewProgress>? progress, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
        var api = CreateApi();
        try
        {
            var resolved = await api.ResolveAsync(file, linked.Token);
            long previewBytes = 0;
            var reader = new MegaRangeReader(http, resolved, bandwidth: bandwidth, receivedBytes: count =>
            {
                CountBytes(count); progress?.Report(new("正在生成预览…", Interlocked.Add(ref previewBytes, count)));
            }, refresh: token => api.ResolveAsync(file, token), connectionCount: settings.PreviewConnections);
            return await new VideoPreview(Path.Combine(AppContext.BaseDirectory, "media", "ffmpeg.exe")).CreateAsync(reader, progress, linked.Token);
        }
        catch (MegaException error) when (error.Quota) { ReportQuota(error, file); throw; }
        finally { QuotaChanged(); }
    }
    private void NetworkChanged(object? sender, EventArgs e)
    {
        dispatcher.BeginInvoke(() =>
        {
            if (closing) return;
            networkVersion++; networkDirty = true; quotaCancellation?.Cancel(); quotaEstimate = null; quotaWait.InvalidateNetwork(); QuotaChanged();
        });
    }
    private void StartQuotaCheck(bool force)
    {
        if (!initialized || closing || queryingQuota) return;
        if (force) { networkVersion++; quotaWait.InvalidateNetwork(); quotaEstimate = null; }
        networkDirty = false; quotaWork = CheckQuotaAsync(force);
    }
    private async Task CheckQuotaAsync(bool force)
    {
        using var queryCancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); quotaCancellation = queryCancel;
        queryingQuota = true; var version = networkVersion; lastQuotaQuery = DateTimeOffset.UtcNow; QuotaChanged();
        try
        {
            var api = CreateApi();
            if (quotaWait.IsBlocked && (force || quotaWait.CheckDue))
            {
                var sample = Items.FirstOrDefault(t => t.State is TransferState.Quota or TransferState.Queued)?.Remote ?? quotaFile;
                if (sample is not null)
                {
                    var resolved = await api.ResolveAsync(sample, queryCancel.Token);
                    await MegaAccessProbe.CheckAsync(http, resolved, CountBytes, queryCancel.Token);
                    if (version != networkVersion || closing) return;
                    quotaWait.Clear();
                    foreach (var item in Items.Where(t => t.State == TransferState.Quota)) { item.Error = ""; item.ActivityDetail = ""; item.State = TransferState.Queued; }
                    Pump();
                }
                else quotaWait.DeferCheck();
            }
            if (quotaWait.IsBlocked) return;
            var selection = Items.Where(t => t.State is not (TransferState.Completed or TransferState.Failed or TransferState.Pausing))
                .Select(t => new QuotaSelection(t.Remote, t.Completed)).ToArray();
            var estimate = await api.EstimateQuotaAsync(selection, queryCancel.Token);
            if (version == networkVersion && !closing) quotaEstimate = estimate;
        }
        catch (OperationCanceledException) when (queryCancel.IsCancellationRequested) { }
        catch (MegaException e) when (e.Quota)
        {
            if (version == networkVersion) ReportQuota(e);
        }
        catch (Exception)
        {
            if (version == networkVersion)
            {
                if (quotaWait.IsBlocked) quotaWait.DeferCheck();
                quotaEstimate = new(QuotaState.Unknown, DateTimeOffset.UtcNow, "本次查询未成功，请检查网络后刷新。");
            }
        }
        finally { quotaCancellation = null; queryingQuota = false; QuotaChanged(); }
    }

    public async Task<AddFilesResult> AddAsync(IEnumerable<RemoteFile> files, string directory, bool start, string? batchTitle = null)
    {
        if (closing || storageBlocked)
        {
            Inform("队列文件不可写或应用正在关闭，暂时无法添加任务。", ToastSeverity.Warning);
            return new(0, 0, Cancelled: true, OpenQueue: false);
        }
        var existingByIdentity = new Dictionary<string, TransferItem>(StringComparer.Ordinal);
        foreach (var item in Items) existingByIdentity.TryAdd(item.Remote.Identity, item);

        var seenIncoming = new HashSet<string>(StringComparer.Ordinal);
        var duplicates = new List<DuplicateFileNotice>();
        var incoming = new List<RemoteFile>();
        foreach (var file in files)
        {
            if (!seenIncoming.Add(file.Identity)) continue;
            if (existingByIdentity.TryGetValue(file.Identity, out var existing))
                duplicates.Add(new(existing, file));
            else
                incoming.Add(file);
        }

        if (duplicates.Count > 0 && ConfirmDuplicateImport is not null)
        {
            var action = ConfirmDuplicateImport(duplicates, incoming.Count);
            if (action == DuplicateImportAction.Cancel)
                return new(0, duplicates.Count, Cancelled: true, OpenQueue: false);
            if (action == DuplicateImportAction.OpenQueue)
            {
                ActiveWorkspace = WorkspaceMode.Queue;
                return new(0, duplicates.Count, Cancelled: false, OpenQueue: true);
            }
        }

        var reserved = Items.Select(t => t.Destination).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var useBatch = incoming.Count >= 2 || incoming.Any(f => !string.IsNullOrEmpty(f.FolderHandle));
        var sharedBatchId = useBatch ? Guid.NewGuid().ToString("N")[..10] : null;
        var resolvedBatchTitle = batchTitle;
        if (useBatch && string.IsNullOrWhiteSpace(resolvedBatchTitle))
        {
            var firstDir = incoming.Select(f => f.RelativeDirectory?.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()).FirstOrDefault(d => !string.IsNullOrEmpty(d));
            resolvedBatchTitle = !string.IsNullOrEmpty(firstDir) ? firstDir : $"批量导入 · {incoming.Count} 个文件";
        }
        var count = 0;
        foreach (var file in incoming)
        {
            var destination = SafePaths.Unique(SafePaths.Under(directory, file.RelativeDirectory, file.Name), reserved);
            reserved.Add(destination);
            Attach(new TransferItem { Remote = file, Destination = destination, BatchId = sharedBatchId, BatchTitle = resolvedBatchTitle, SortOrder = Items.Count, State = start ? TransferState.Queued : TransferState.Paused });
            count++;
        }
        Update();
        if (count == 0)
        {
            var duplicateMessage = duplicates.Count == 1
                ? $"文件已在下载列表中（当前状态：{duplicates[0].ExistingItem.StatusText}）。"
                : $"所选的 {duplicates.Count} 个文件均已在下载列表中。";
            Inform(duplicateMessage, ToastSeverity.Warning);
        }
        else if (duplicates.Count > 0)
        {
            var mixedMessage = $"已添加 {count} 个任务，跳过 {duplicates.Count} 个已在列表中的文件。";
            if (ActiveWorkspace != WorkspaceMode.Queue)
                InformWithAction(mixedMessage, ToastSeverity.Info, "查看队列", () => ActiveWorkspace = WorkspaceMode.Queue);
            else
                Inform(mixedMessage, ToastSeverity.Info);
        }
        else if (ActiveWorkspace != WorkspaceMode.Queue)
            InformWithAction($"已添加 {count} 个任务到下载队列。", ToastSeverity.Success, "查看队列", () => ActiveWorkspace = WorkspaceMode.Queue);
        else
            Inform($"已添加 {count} 个任务。", ToastSeverity.Success);
        if (count > 0) { await PersistAsync(); Pump(); StartQuotaCheck(false); }
        return new(count, duplicates.Count, Cancelled: false, OpenQueue: false);
    }

    private void Attach(TransferItem item)
    {
        item.PropertyChanged += OnItemChanged; Items.Add(item);
    }
    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TransferItem.State)) { TasksView.Refresh(); Update(); }
        if (e.PropertyName is nameof(TransferItem.Completed) or nameof(TransferItem.Speed)) { UpdateStatistics(); UpdateGroupStats(); }
    }

    public async Task ApplySettingsAsync(AppSettings updated, bool notifyToast = true)
    {
        var previous = settings;
        var directoryChanged = !string.Equals(previous.DownloadDirectory, updated.DownloadDirectory, StringComparison.OrdinalIgnoreCase);
        settings = updated;
        FluentMotion.UserEnabled = settings.EnableAnimations;
        ThemeManager.Apply(settings.Theme);
        try
        {
            await store.SaveSettingsAsync(updated);
        }
        catch
        {
            settings = previous;
            FluentMotion.UserEnabled = previous.EnableAnimations;
            ThemeManager.Apply(previous.Theme);
            throw;
        }
        Notify(nameof(Settings));
        NotifyQuickSettingProperties();
        if (importStudio is not null)
        {
            if (directoryChanged) importStudio.SyncDefaultDirectory(settings.DownloadDirectory, force: true);
            if (importStudio.PreviewConcurrency != settings.PreviewConcurrency)
                importStudio.PreviewConcurrency = settings.PreviewConcurrency;
        }
        bandwidth.BytesPerSecond = settings.SpeedLimitKB * 1024L;
        Update(); Pump();
        if (notifyToast) Inform("设置已保存。", ToastSeverity.Success);
    }

    public Task ApplySpeedLimitAsync(int speedLimitKb)
    {
        var clamped = Math.Clamp(speedLimitKb, 0, 1_000_000);
        return ApplySettingsAsync(settings with { SpeedLimitKB = clamped }, notifyToast: false).ContinueWith(_ =>
            dispatcher.BeginInvoke(() => Inform(clamped == 0 ? "已取消下载限速。" : $"全局限速已调整为 {Format.Bytes(clamped * 1024L)}/s。", ToastSeverity.Success)));
    }

    public Task ApplyQuickConcurrencyAsync(int parallelFiles, int connections)
    {
        var p = Math.Clamp(parallelFiles, 1, 5);
        var c = Math.Clamp(connections, 1, 8);
        return ApplySettingsAsync(settings with { ParallelFiles = p, Connections = c }, notifyToast: false);
    }

    public async Task SetQueueDensityAsync(QueueDensity density)
    {
        if (settings.QueueDensity == density) return;
        settings = settings with { QueueDensity = density };
        Notify(nameof(Settings)); Notify(nameof(IsCompactView)); Notify(nameof(DensityLabel));
        if (initialized && !closing && !storageBlocked) { try { await store.SaveSettingsAsync(settings); } catch (IOException) { } }
    }

    public async Task SetGroupByBatchAsync(bool enabled)
    {
        if (settings.GroupByBatch == enabled) return;
        settings = settings with { GroupByBatch = enabled };
        Notify(nameof(Settings)); Notify(nameof(GroupByBatch)); Notify(nameof(GroupLabel));
        RebuildQueueEntries();
        if (initialized && !closing && !storageBlocked) { try { await store.SaveSettingsAsync(settings); } catch (IOException) { } }
    }

    public void OpenInspectorFor(TransferItem item)
    {
        SelectedTransfer = item;
        InspectorOpen = true;
    }

    public void UpdateSelection(IEnumerable<object> selectedObjects)
    {
        selectedTransfers.Clear();
        selectedTransfers.AddRange(selectedObjects.OfType<TransferItem>().Distinct());
        if (selectedTransfers.Count == 1) SelectedTransfer = selectedTransfers[0];
        else if (selectedTransfers.Count > 1 && (SelectedTransfer is null || !selectedTransfers.Contains(SelectedTransfer)))
            SelectedTransfer = selectedTransfers[0];
        Notify(nameof(SelectedCount)); Notify(nameof(HasMultiSelection)); Notify(nameof(SelectedSummary));
        CommandManager.InvalidateRequerySuggested();
    }

    public void RecordSpeedSample(double? overrideBytesPerSecond = null)
    {
        var current = overrideBytesPerSecond ?? Items.Sum(t => t.Speed);
        Array.Copy(speedRing, 1, speedRing, 0, speedRing.Length - 1);
        speedRing[^1] = Math.Max(0, current);
        speedHistorySnapshot = (double[])speedRing.Clone();
        Notify(nameof(SpeedHistory));
    }

    internal void SeedPreviewSpeedHistory(double[] samples)
    {
        Array.Clear(speedRing);
        var take = Math.Min(samples.Length, speedRing.Length);
        Array.Copy(samples, samples.Length - take, speedRing, speedRing.Length - take, take);
        speedHistorySnapshot = (double[])speedRing.Clone();
        Notify(nameof(SpeedHistory));
    }

    public async Task PrioritizeAsync(IReadOnlyList<TransferItem> targets)
    {
        var valid = targets.Where(t => Items.Contains(t) && !t.IsRemoving).ToArray();
        if (valid.Length == 0) return;
        for (var i = valid.Length - 1; i >= 0; i--)
        {
            var oldIndex = Items.IndexOf(valid[i]);
            if (oldIndex > 0) Items.Move(oldIndex, 0);
        }
        ReindexSortOrder();
        TasksView.Refresh(); Update();
        await PersistAsync(); Pump();
        Inform(valid.Length == 1 ? $"已置顶：{valid[0].Name}" : $"已将 {valid.Length} 个任务移至队首。");
    }

    public async Task MoveTransferAsync(TransferItem source, TransferItem target, bool insertAfter = false)
    {
        if (ReferenceEquals(source, target)) return;
        var from = Items.IndexOf(source);
        var targetIdx = Items.IndexOf(target);
        if (from < 0 || targetIdx < 0) return;
        var desired = insertAfter ? targetIdx + 1 : targetIdx;
        if (from < desired) desired--;
        desired = Math.Clamp(desired, 0, Items.Count - 1);
        if (from == desired) return;
        Items.Move(from, desired);
        ReindexSortOrder();
        TasksView.Refresh(); Update();
        await PersistAsync(); Pump();
    }

    public void LocateItemFile(TransferItem item)
    {
        if (LocateFileHandler is not null) { LocateFileHandler(item); return; }
        Safe(() =>
        {
            if (File.Exists(item.Destination)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.Destination}\"") { UseShellExecute = true });
            else OpenDirectory(Path.GetDirectoryName(item.Destination) ?? settings.DownloadDirectory);
        });
    }

    public void ExecuteDoubleClick(TransferItem item)
    {
        if (item.IsRemoving) return;
        if (item.State == TransferState.Completed) LocateItemFile(item);
        else Act(item);
    }

    public void TogglePauseResumeSelection()
    {
        var targets = selectedTransfers.Count > 0 ? selectedTransfers.Where(t => !t.IsRemoving).ToArray()
            : SelectedTransfer is { IsRemoving: false } single ? [single] : [];
        if (targets.Length == 0) return;
        var activeTargets = targets.Where(t => t.IsActive || t.State is TransferState.Queued or TransferState.Quota).ToArray();
        if (activeTargets.Length > 0)
        {
            foreach (var item in activeTargets) Pause(item);
            Update();
        }
        else
        {
            foreach (var item in targets.Where(t => t.State is TransferState.Paused or TransferState.Failed or TransferState.Quota))
            {
                item.Error = "";
                item.State = TransferState.Queued;
            }
            Update();
            if (quotaWait.IsBlocked) StartQuotaCheck(true);
            Pump();
        }
    }

    private void ReindexSortOrder()
    {
        for (var i = 0; i < Items.Count; i++) Items[i].SortOrder = i;
    }

    private IEnumerable<TransferItem> GroupMembers(string batchId) => Items.Where(i => i.BatchId == batchId);

    private void RebuildQueueEntries()
    {
        var filtered = Items.Where(Matches).ToArray();
        var next = new List<object>(filtered.Length + 8);
        if (!GroupByBatch)
        {
            foreach (var item in filtered) { item.IsGroupedChild = false; next.Add(item); }
        }
        else
        {
            var emittedBatches = new HashSet<string>();
            var batchBuckets = filtered.Where(i => !string.IsNullOrEmpty(i.BatchId))
                .GroupBy(i => i.BatchId!)
                .ToDictionary(g => g.Key, g => g.ToArray());

            foreach (var item in filtered)
            {
                if (!string.IsNullOrEmpty(item.BatchId) && batchBuckets.TryGetValue(item.BatchId, out var members) && members.Length >= 2)
                {
                    if (!emittedBatches.Add(item.BatchId)) continue;
                    if (!groupHeaders.TryGetValue(item.BatchId, out var header))
                        groupHeaders[item.BatchId] = header = new TransferGroupHeader(item.BatchId, item.BatchTitle ?? "批量导入");
                    header.UpdateFrom(members);
                    next.Add(header);
                    if (header.IsExpanded)
                    {
                        foreach (var member in members) { member.IsGroupedChild = true; next.Add(member); }
                    }
                }
                else
                {
                    item.IsGroupedChild = false;
                    next.Add(item);
                }
            }
        }
        if (QueueEntries.Count == next.Count && QueueEntries.SequenceEqual(next)) { UpdateGroupStats(); return; }
        QueueEntries.Clear();
        foreach (var entry in next) QueueEntries.Add(entry);
    }

    private void UpdateGroupStats()
    {
        if (!GroupByBatch || groupHeaders.Count == 0) return;
        foreach (var entry in QueueEntries.OfType<TransferGroupHeader>())
        {
            var members = Items.Where(i => i.BatchId == entry.BatchId && Matches(i)).ToArray();
            if (members.Length > 0) entry.UpdateFrom(members);
        }
    }

    private void NotifyQuickSettingProperties()
    {
        foreach (var p in new[] { nameof(IsCompactView), nameof(GroupByBatch), nameof(DensityLabel), nameof(GroupLabel), nameof(ParallelFilesValue), nameof(ConnectionsValue), nameof(CanDecreaseParallel), nameof(CanIncreaseParallel), nameof(CanDecreaseConnections), nameof(CanIncreaseConnections) })
            Notify(p);
    }

    private void Act(TransferItem item)
    {
        if (item.IsRemoving) return;
        if (item.State == TransferState.Completed)
        {
            LocateItemFile(item);
        }
        else if (item.IsActive || item.State is TransferState.Queued or TransferState.Quota) Pause(item);
        else { item.Error = ""; item.State = TransferState.Queued; if (quotaWait.IsBlocked) StartQuotaCheck(true); Pump(); }
        Update();
    }

    private void Pause(TransferItem item)
    {
        if (running.TryGetValue(item.Id, out var run)) { item.State = TransferState.Pausing; run.Cts.Cancel(); }
        else item.State = TransferState.Paused;
        item.Speed = 0;
    }

    private void Pump()
    {
        if (closing || !initialized || !persistenceHealthy || storageBlocked || quotaWait.IsBlocked) return;
        while (running.Count < settings.ParallelFiles)
        {
            var item = Items.FirstOrDefault(t => t.State == TransferState.Queued && !t.IsRemoving && !running.ContainsKey(t.Id));
            if (item is null) break;
            var cts = new CancellationTokenSource();
            // Register before starting; a continuation will clean up and schedule the next task.
            running[item.Id] = (cts, Task.CompletedTask);
            var work = RunAsync(item, cts.Token);
            running[item.Id] = (cts, work);
        }
        Update();
    }

    private async Task RunAsync(TransferItem item, CancellationToken ct)
    {
        // Ensure Pump has finished recording the Task before any synchronous failure or completion.
        await Task.Yield();
        var startedOnNetwork = networkVersion;
        try
        {
            item.State = TransferState.Resolving; item.Error = "";
            var api = CreateApi();
            var resolved = await api.ResolveAsync(item.Remote, ct);
            if (resolved.File.Identity != item.Remote.Identity) throw new IOException("远端文件大小或密钥发生变化，请移除任务后重新导入。");
            var lastBytes = item.Completed;
            var lastTime = Stopwatch.StartNew();
            var lastPhase = "";
            var progress = new Progress<DownloadProgress>(p =>
            {
                if (!running.ContainsKey(item.Id) || item.State == TransferState.Pausing || ct.IsCancellationRequested) return;
                item.Completed = p.Completed; item.Verification = p.Verification; item.ActivityDetail = p.Detail ?? "";
                item.State = p.Phase == "修复中" ? TransferState.Repairing : p.Phase == "校验中" ? TransferState.Verifying : p.Phase == "检查续传" ? TransferState.Resolving : TransferState.Downloading;
                var measured = p.Phase == "修复中" ? p.RepairBytes : p.Completed;
                if (p.Phase != lastPhase) { lastBytes = measured; lastTime.Restart(); lastPhase = p.Phase; item.Speed = 0; }
                if (p.Phase is "下载中" or "修复中" && lastTime.ElapsedMilliseconds >= 600)
                {
                    item.Speed = Math.Max(0, measured - lastBytes) / lastTime.Elapsed.TotalSeconds;
                    lastBytes = measured; lastTime.Restart();
                }
                if (item.State is not (TransferState.Downloading or TransferState.Repairing)) item.Speed = 0;
            });
            await Task.Run(() => new DownloadEngine(http, bandwidth, CountBytes).DownloadAsync(resolved, item.Destination, item.Id, settings.Connections, progress, ct,
                token => api.ResolveAsync(item.Remote, token)), ct);
            item.Completed = item.Remote.Size; item.Verification = 100; item.State = TransferState.Completed;
            if (!closing)
                _ = dispatcher.BeginInvoke(() => InformWithAction($"下载完成：{item.Name}", ToastSeverity.Success, "打开位置", () => OpenItemFolder.Execute(item)));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { item.State = TransferState.Paused; }
        catch (Exception) when (ct.IsCancellationRequested) { item.State = TransferState.Paused; }
        catch (Exception e)
        {
            if (e is MegaException { Quota: true } quota)
            {
                if (startedOnNetwork == networkVersion) ReportQuota(quota, item.Remote);
                else { quotaWait.Block(null); quotaWait.InvalidateNetwork(); quotaFile = item.Remote; }
            }
            item.State = e is MegaException { Quota: true } ? TransferState.Quota : TransferState.Failed;
            item.Error = e switch
            {
                HttpRequestException => "无法连接 MEGA，请检查网络或系统代理后重试。",
                OperationCanceledException => "连接超时，请重试。",
                UnauthorizedAccessException => "无法写入下载目录，请检查目录权限。",
                _ => UserText.Compact(e.Message)
            };
        }
        finally
        {
            item.Speed = 0;
            if (running.Remove(item.Id, out var run)) run.Cts.Dispose();
            Update();
            await PersistAsync(); Pump();
        }
    }

    internal async Task ClearCompletedAsync()
    {
        if (closing || storageBlocked || clearingCompleted) return;
        var completed = Items.Where(item => item.State == TransferState.Completed && !item.IsRemoving).ToArray();
        if (completed.Length == 0) return;
        clearingCompleted = true;
        try
        {
            foreach (var item in completed) { item.PropertyChanged -= OnItemChanged; Items.Remove(item); }
            Update();
            await PersistAsync();
        }
        finally { clearingCompleted = false; Update(); }
    }

    internal async Task RemoveAsync(TransferItem item)
    {
        if (closing || item.IsRemoving || !Items.Contains(item)) return;
        var choice = ConfirmRemoval?.Invoke(item, settings.DeleteLocalFilesOnRemove);
        if (choice is null) return;
        await ExecuteRemovalAsync([item], choice.Value);
    }

    internal async Task RemoveBatchAsync(IReadOnlyList<TransferItem> targets)
    {
        var valid = targets.Where(item => !item.IsRemoving && Items.Contains(item)).Distinct().ToArray();
        if (closing || valid.Length == 0) return;
        bool? choice;
        if (valid.Length == 1 && ConfirmBatchRemoval is null)
            choice = ConfirmRemoval?.Invoke(valid[0], settings.DeleteLocalFilesOnRemove);
        else if (ConfirmBatchRemoval is not null)
            choice = ConfirmBatchRemoval.Invoke(valid, settings.DeleteLocalFilesOnRemove);
        else
            choice = ConfirmRemoval?.Invoke(valid[0], settings.DeleteLocalFilesOnRemove);
        if (choice is null) return;
        await ExecuteRemovalAsync(valid, choice.Value);
    }

    private async Task ExecuteRemovalAsync(IReadOnlyList<TransferItem> targets, bool deleteFiles)
    {
        var updated = settings with { DeleteLocalFilesOnRemove = deleteFiles };
        await store.SaveSettingsAsync(updated); settings = updated; Notify(nameof(Settings));
        foreach (var item in targets)
        {
            if (closing || item.IsRemoving || !Items.Contains(item)) continue;
            item.IsRemoving = true;
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); pendingRemovals[item.Id] = finished;
            try
            {
                if (running.TryGetValue(item.Id, out var run)) { Pause(item); await run.Work; }
                else if (item.State != TransferState.Completed) Pause(item);
                if (deleteFiles)
                {
                    var paths = TaskLocalFiles.Find(item);
                    if (Items.Any(other => other != item && paths.Contains(other.Destination, StringComparer.OrdinalIgnoreCase))) throw new IOException("其他任务也引用了这个本地文件，请先处理重复路径。");
                    await deleteLocalFiles(paths);
                }
                item.PropertyChanged -= OnItemChanged; Items.Remove(item);
                if (ReferenceEquals(SelectedTransfer, item)) SelectedTransfer = null;
                selectedTransfers.Remove(item);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            { Inform("移除未完成，任务已保留。部分文件可能已移入回收站。原因：" + e.Message, ToastSeverity.Warning, sticky: true); }
            finally { item.IsRemoving = false; pendingRemovals.Remove(item.Id); finished.SetResult(); }
        }
        ReindexSortOrder();
        Update(); await PersistAsync(); Pump();
    }

    private ImportStudioViewModel CreateImportStudio()
    {
        var studio = new ImportStudioViewModel(
            CreateApi,
            settings.DownloadDirectory,
            PreviewVideoAsync,
            e => ReportQuota(e),
            (files, dir, start, batch) => AddAsync(files, dir, start, batch),
            settings.PreviewConcurrency,
            async concurrency =>
            {
                if (concurrency != settings.PreviewConcurrency)
                    await ApplySettingsAsync(settings with { PreviewConcurrency = concurrency }, notifyToast: false);
            },
            () => quotaWait.IsBlocked
                ? ("当前处于配额等待期，可取消“立即开始”先加入队列", true)
                : quotaEstimate?.State switch
                {
                    QuotaState.Insufficient => ("预计当前队列配额不足，建议分批下载", true),
                    QuotaState.Low => ("预计接近匿名配额上限", true),
                    _ => ("", false)
                },
            identity => Items.FirstOrDefault(t => t.Remote.Identity == identity)?.State,
            message => Inform(message, ToastSeverity.Info));
        studio.ImportCompleted += () => ActiveWorkspace = WorkspaceMode.Queue;
        return studio;
    }

    public void CheckClipboardText(string? text)
    {
        if (!settings.ClipboardWatchEnabled || ActiveWorkspace == WorkspaceMode.Import || string.IsNullOrWhiteSpace(text))
        {
            return;
        }
        var hash = ComputeShortHash(text);
        if (hash == dismissedClipboardHash) return;
        var candidates = MegaLink.ExtractCandidates(text);
        var validCount = 0;
        var seen = new HashSet<string>();
        foreach (var candidate in candidates)
        {
            try { var parsed = MegaLink.Parse(candidate); if (seen.Add(parsed.Canonical)) validCount++; }
            catch (FormatException) { }
        }
        if (validCount == 0) { ClearClipboardBanner(); return; }
        pendingClipboardText = text;
        ClipboardLinkCount = validCount;
        HasClipboardBanner = true;
    }

    private void ClearClipboardBanner()
    {
        pendingClipboardText = null;
        ClipboardLinkCount = 0;
        HasClipboardBanner = false;
    }

    private static string ComputeShortHash(string text)
        => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text.Trim())))[..16];

    public async Task ShutdownAsync()
    {
        closing = true; heartbeatCts?.Cancel(); StopToastTimer(); ThemeManager.Changed -= RefreshTheme; NetworkChange.NetworkAddressChanged -= NetworkChanged; lifetime.Cancel();
        if (heartbeatWork is not null) await heartbeatWork;
        heartbeatCts?.Dispose(); heartbeatCts = null;
        Updater.Dispose();
        importStudio?.Dispose();
        foreach (var item in Items.Where(t => t.IsActive || t.State == TransferState.Queued).ToArray()) Pause(item);
        await Task.WhenAll(running.Values.Select(v => v.Work).ToArray());
        await Task.WhenAll(pendingRemovals.Values.Select(removal => removal.Task).ToArray());
        if (quotaWork is not null) await quotaWork;
        await PersistAsync(); http.Dispose(); lifetime.Dispose();
    }

    private async Task PersistAsync()
    {
        if (!initialized || storageBlocked) return;
        await persistence.WaitAsync(); saving = true;
        try { await store.SaveQueueAsync(Items); persistenceHealthy = true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            persistenceHealthy = false;
            foreach (var item in Items.Where(t => t.IsActive || t.State == TransferState.Queued).ToArray()) Pause(item);
            Inform("无法保存队列，已暂停下载。请检查磁盘空间与数据目录权限：" + e.Message, ToastSeverity.Error, sticky: true);
        }
        finally { saving = false; persistence.Release(); }
    }

    public void Inform(string message, ToastSeverity severity = ToastSeverity.Info, bool sticky = false)
        => _ = CreateToast(message, severity, sticky, null, null);

    public ToastMessage InformWithAction(string message, ToastSeverity severity, string actionLabel, Action onAction, bool sticky = false)
        => CreateToast(message, severity, sticky, actionLabel, onAction);

    private ToastMessage CreateToast(string message, ToastSeverity severity, bool sticky, string? actionLabel, Action? onAction)
    {
        Notice = message; NoticeVisible = true;
        FlushToastTimer();
        var toast = new ToastMessage(message, severity, sticky, actionLabel, onAction, DismissToastCore);
        while (Toasts.Count >= 4) Toasts.RemoveAt(0);
        Toasts.Add(toast);
        if (!sticky) StartToastTimer();
        return toast;
    }

    public void SetToastHovered(ToastMessage toast, bool hovered)
    {
        if (toast.IsHovered == hovered) return;
        FlushToastTimer();
        toast.IsHovered = hovered;
    }

    private void StartToastTimer()
    {
        if (closing || WindowTheme.PreviewRenderMode || toastTimer.IsEnabled) return;
        lastToastTickTimestamp = Stopwatch.GetTimestamp();
        toastTimer.Start();
    }

    private void StopToastTimer()
    {
        toastTimer.Stop();
        lastToastTickTimestamp = 0;
    }

    private void FlushToastTimer()
    {
        if (!toastTimer.IsEnabled) return;
        var now = Stopwatch.GetTimestamp();
        var elapsedMs = lastToastTickTimestamp == 0 ? 0.0 : (now - lastToastTickTimestamp) * 1000.0 / Stopwatch.Frequency;
        lastToastTickTimestamp = now;
        if (elapsedMs > 0) TickToasts(elapsedMs);
    }

    internal void TickToasts(double elapsedMs)
    {
        for (var i = Toasts.Count - 1; i >= 0; i--)
        {
            var toast = Toasts[i];
            if (toast.Advance(elapsedMs))
                DismissToastCore(toast);
        }
        if (!Toasts.Any(t => !t.Sticky && !t.IsClosing))
            StopToastTimer();
    }

    private void DismissToastCore(ToastMessage toast)
    {
        if (!Toasts.Contains(toast)) return;
        if (!FluentMotion.ShouldAnimate || closing)
        {
            Toasts.Remove(toast);
            if (!Toasts.Any(t => !t.Sticky && !t.IsClosing)) StopToastTimer();
            return;
        }
        if (toast.IsClosing) return;
        toast.IsClosing = true;
        if (!Toasts.Any(t => !t.Sticky && !t.IsClosing)) StopToastTimer();
        var closeDelay = new DispatcherTimer { Interval = FluentMotion.FastDuration };
        closeDelay.Tick += (_, _) =>
        {
            closeDelay.Stop();
            Toasts.Remove(toast);
            if (!Toasts.Any(t => !t.Sticky && !t.IsClosing)) StopToastTimer();
        };
        closeDelay.Start();
    }
    internal async Task SaveWindowGeometryAsync(double width, double height, bool maximized, double? left, double? top)
    {
        if (closing || !initialized || storageBlocked) return;
        var w = Math.Clamp((int)Math.Round(width), 940, 7680);
        var h = Math.Clamp((int)Math.Round(height), 650, 4320);
        var updated = settings with { WindowWidth = w, WindowHeight = h, StartMaximized = maximized, WindowLeft = left, WindowTop = top };
        if (updated == settings) return;
        settings = updated; Notify(nameof(Settings));
        try { await store.SaveSettingsAsync(updated); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    internal void RefreshPreview() { TasksView.Refresh(); Update(); }
    public void Safe(Action action) { try { action(); } catch (Exception e) { Inform(UserText.Compact(e.Message), ToastSeverity.Warning); } }
    public void OpenDirectory(string directory) => Safe(() => { Directory.CreateDirectory(directory); Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true }); });
    private void UpdateStatistics()
    {
        foreach (var p in new[] { nameof(TotalSpeed), nameof(RemainingSize), nameof(CompletedSize), nameof(OverallProgress), nameof(OverallProgressText), nameof(OverallEta), nameof(TaskbarProgressState), nameof(TaskbarProgressValue) }) Notify(p);
    }
    private void RefreshTheme() { foreach (var item in Items) item.Refresh(); Notify(nameof(QuotaIndicatorBrush)); }
    private void Update()
    {
        RebuildQueueEntries();
        foreach (var p in new[] { nameof(TotalCount), nameof(ActiveCount), nameof(PausedCount), nameof(CompletedCount), nameof(AttentionCount), nameof(HasTotalItems), nameof(HasActiveItems), nameof(HasPausedItems), nameof(HasCompletedItems), nameof(HasAttentionItems), nameof(CanPauseAll), nameof(CanResumeAll), nameof(IsEmpty), nameof(ConnectionSummary), nameof(LimitSummary), nameof(SelectedCount), nameof(HasMultiSelection), nameof(SelectedSummary), nameof(QuotaIndicatorBrush), nameof(QuotaBarValue) }) Notify(p);
        NotifyQuickSettingProperties();
        EmptyChanged(); UpdateStatistics(); CommandManager.InvalidateRequerySuggested();
        importStudio?.SyncQueueStates();
    }
    private void ExecuteEmptyRecovery()
    {
        if (!string.IsNullOrWhiteSpace(Search)) { Search = ""; return; }
        if (Items.Count > 0 && Filter != "全部任务") { Filter = "全部任务"; return; }
        OpenImportWorkspace.Execute(null);
    }
    private void EmptyChanged()
    {
        foreach (var p in new[] { nameof(IsEmpty), nameof(IsSearchEmpty), nameof(IsFilteredCategoryEmpty), nameof(EmptyGlyph), nameof(EmptyTitle), nameof(EmptyDescription), nameof(EmptyHint), nameof(EmptyActionLabel) })
            Notify(p);
    }
}
