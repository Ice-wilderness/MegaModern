using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Data;
using MegaModern.Core;

namespace MegaModern.App;

public enum ImportNavMode { Categories, FolderTree }
public enum ImportViewLayout { List, Studio }
public enum ImportSortMode { Original, SizeDesc, SizeAsc, NameAsc }
public enum MinSizeOption { Any, Mb10, Mb100, Mb500 }

public sealed class ImportFolderNode(string name, string fullPath) : Observable
{
    public string Name { get; } = name;
    public string FullPath { get; } = fullPath;
    public ObservableCollection<ImportFolderNode> Children { get; } = [];
    public List<AddFileRow> DirectFiles { get; } = [];
    private bool? isChecked = true;
    private bool isExpanded = true;
    private int fileCount;
    private bool updating;

    public bool? IsChecked
    {
        get => isChecked;
        set
        {
            if (updating) return;
            var target = value ?? false;
            if (!Set(ref isChecked, target)) return;
            ApplyCheckedRecursive(target);
            CheckedChanged?.Invoke();
        }
    }
    public bool IsExpanded { get => isExpanded; set => Set(ref isExpanded, value); }
    public int FileCount { get => fileCount; private set { if (Set(ref fileCount, value)) Notify(nameof(Label)); } }
    public string Label => $"{Name}  ({FileCount})";
    public event Action? CheckedChanged;

    private void ApplyCheckedRecursive(bool value)
    {
        foreach (var file in DirectFiles) file.Included = value;
        foreach (var child in Children) child.SetCheckedFromParent(value);
    }

    private void SetCheckedFromParent(bool value)
    {
        updating = true;
        try
        {
            Set(ref isChecked, value, nameof(IsChecked));
            ApplyCheckedRecursive(value);
        }
        finally { updating = false; }
    }

    public int SyncStateFromFiles()
    {
        var total = DirectFiles.Count;
        var checkedCount = DirectFiles.Count(f => f.Included);
        foreach (var child in Children)
        {
            var childTotal = child.SyncStateFromFiles();
            total += childTotal;
            checkedCount += child.CountCheckedRecursive();
        }
        FileCount = total;
        bool? computed = total == 0 ? false : checkedCount == 0 ? false : checkedCount == total ? true : null;
        updating = true;
        try { Set(ref isChecked, computed, nameof(IsChecked)); }
        finally { updating = false; }
        return total;
    }

    private int CountCheckedRecursive() => DirectFiles.Count(f => f.Included) + Children.Sum(c => c.CountCheckedRecursive());
    public IEnumerable<AddFileRow> AllFiles() => DirectFiles.Concat(Children.SelectMany(c => c.AllFiles()));
}

public sealed class ImportStudioViewModel : Observable
{
    private readonly Func<IMegaApi> apiFactory;
    private readonly Func<RemoteFile, IProgress<VideoPreviewProgress>?, CancellationToken, Task<VideoPreviewResult>>? previewRunner;
    private readonly Action<MegaException>? quotaError;
    private readonly Func<IReadOnlyList<RemoteFile>, string, bool, string?, Task> submitDownloads;
    private readonly Func<int, Task>? onPreviewConcurrencyChanged;
    private readonly Func<(string Title, bool Warning)>? quotaStatusProvider;
    private readonly Func<string, TransferState?>? queueStateLookup;
    private readonly Action<string>? notifyInfo;

    private CancellationTokenSource parseCts = new();
    private int activePreviews;
    private TaskCompletionSource previewSlotChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly LinkedList<AddFileRow> previewQueue = new();
    private readonly Dictionary<AddFileRow, (CancellationTokenSource Cts, Task Work)> jobs = [];

    private sealed record ParseRequest(int Number, MegaLink? Link, string? Error);
    private sealed record ParseFailure(ParseRequest Request, string Message);
    private IReadOnlyList<ParseFailure> parseFailures = [];

    private string linksText = "";
    private string directoryPath;
    private bool directoryCustomized;
    private bool syncingDirectory;
    private bool startImmediately = true;
    private int previewConcurrency = 2;
    private bool working;
    private bool disposed;
    private bool linkEntryExpanded = true;
    private string statusText = "预览会消耗流量，每个视频最多 48 MiB。";
    private ImportNavMode navMode = ImportNavMode.Categories;
    private ImportViewLayout viewLayout = ImportViewLayout.List;
    private FileCategory selectedCategory = FileCategory.All;
    private ImportFolderNode? selectedFolderNode;
    private string searchQuery = "";
    private MinSizeOption minSize = MinSizeOption.Any;
    private ImportSortMode sortMode = ImportSortMode.Original;
    private AddFileRow? focusedRow;

    public ObservableCollection<AddFileRow> Rows { get; } = [];
    public ICollectionView FilesView { get; }
    public ObservableCollection<FileCategoryRow> Categories { get; } =
    [
        new(FileCategory.All, "全部"), new(FileCategory.Video, "视频"), new(FileCategory.Audio, "音频"),
        new(FileCategory.Archive, "压缩包"), new(FileCategory.Document, "文档"), new(FileCategory.Application, "应用"),
        new(FileCategory.Image, "图片"), new(FileCategory.Other, "其他")
    ];
    public ObservableCollection<ImportFolderNode> FolderTree { get; } = [];
    public int[] PreviewConcurrencyOptions { get; } = Enumerable.Range(1, 8).ToArray();

    public event Action<AddFileRow, int>? OpenLightboxRequested;
    public event Action<string, string>? ShowFailuresRequested;
    public event Action? ImportCompleted;

    public ImportStudioViewModel(
        Func<IMegaApi> apiFactory,
        string defaultDirectory,
        Func<RemoteFile, IProgress<VideoPreviewProgress>?, CancellationToken, Task<VideoPreviewResult>>? previewRunner,
        Action<MegaException>? quotaError,
        Func<IReadOnlyList<RemoteFile>, string, bool, string?, Task> submitDownloads,
        int previewConcurrency = 2,
        Func<int, Task>? onPreviewConcurrencyChanged = null,
        Func<(string Title, bool Warning)>? quotaStatusProvider = null,
        Func<string, TransferState?>? queueStateLookup = null,
        Action<string>? notifyInfo = null)
    {
        this.apiFactory = apiFactory;
        this.directoryPath = defaultDirectory;
        this.previewRunner = previewRunner;
        this.quotaError = quotaError;
        this.submitDownloads = submitDownloads;
        this.previewConcurrency = Math.Clamp(previewConcurrency, 1, 8);
        this.onPreviewConcurrencyChanged = onPreviewConcurrencyChanged;
        this.quotaStatusProvider = quotaStatusProvider;
        this.queueStateLookup = queueStateLookup;
        this.notifyInfo = notifyInfo;

        FilesView = CollectionViewSource.GetDefaultView(Rows);
        FilesView.Filter = MatchesFilter;
        ThemeManager.Changed += RefreshRowThemes;
    }

    public string LinksText
    {
        get => linksText;
        set
        {
            if (Set(ref linksText, value))
            {
                if (!working) parseFailures = [];
                NotifyState();
            }
        }
    }
    public string DirectoryPath
    {
        get => directoryPath;
        set
        {
            if (Set(ref directoryPath, value) && !syncingDirectory)
                directoryCustomized = !string.IsNullOrWhiteSpace(value);
        }
    }
    public bool StartImmediately
    {
        get => startImmediately;
        set
        {
            if (Set(ref startImmediately, value)) Notify(nameof(SubmitButtonText));
        }
    }
    private int parseCompletedCount;
    private int parseTotalCount;
    public int PreviewConcurrency
    {
        get => previewConcurrency;
        set
        {
            var clamped = Math.Clamp(value, 1, 8);
            if (Set(ref previewConcurrency, clamped))
            {
                WakePreviewQueue();
                if (onPreviewConcurrencyChanged is not null) _ = onPreviewConcurrencyChanged(clamped);
            }
        }
    }
    public bool IsWorking { get => working; private set { if (Set(ref working, value)) NotifyState(); } }
    public bool LinkEntryExpanded { get => linkEntryExpanded; set { if (Set(ref linkEntryExpanded, value)) Notify(nameof(LinkSummaryVisible)); } }
    public bool LinkSummaryVisible => !LinkEntryExpanded;
    public string StatusText { get => statusText; set => Set(ref statusText, value); }
    public ImportNavMode NavMode
    {
        get => navMode;
        set
        {
            if (Set(ref navMode, value))
            {
                Notify(nameof(IsCategoriesNav)); Notify(nameof(IsFolderTreeNav));
                if (value == ImportNavMode.FolderTree) RebuildFolderTree();
                RefreshView();
            }
        }
    }
    public bool IsCategoriesNav { get => navMode == ImportNavMode.Categories; set { if (value) NavMode = ImportNavMode.Categories; } }
    public bool IsFolderTreeNav { get => navMode == ImportNavMode.FolderTree; set { if (value) NavMode = ImportNavMode.FolderTree; } }
    public ImportViewLayout ViewLayout
    {
        get => viewLayout;
        set
        {
            if (Set(ref viewLayout, value))
            {
                Notify(nameof(IsListLayout)); Notify(nameof(IsStudioLayout));
                if (value == ImportViewLayout.Studio && FocusedRow is null)
                    FocusedRow = VisibleRows.FirstOrDefault(r => r.IsVideo) ?? VisibleRows.FirstOrDefault();
            }
        }
    }
    public bool IsListLayout { get => viewLayout == ImportViewLayout.List; set { if (value) ViewLayout = ImportViewLayout.List; } }
    public bool IsStudioLayout { get => viewLayout == ImportViewLayout.Studio; set { if (value) ViewLayout = ImportViewLayout.Studio; } }
    public FileCategory SelectedCategory { get => selectedCategory; set { if (Set(ref selectedCategory, value)) RefreshView(); } }
    public ImportFolderNode? SelectedFolderNode { get => selectedFolderNode; set { if (Set(ref selectedFolderNode, value)) RefreshView(); } }
    public string SearchQuery { get => searchQuery; set { if (Set(ref searchQuery, value)) RefreshView(); } }
    public MinSizeOption MinSize { get => minSize; set { if (Set(ref minSize, value)) RefreshView(); } }
    public ImportSortMode SortMode { get => sortMode; set { if (Set(ref sortMode, value)) ApplySort(); } }
    public AddFileRow? FocusedRow
    {
        get => focusedRow;
        set
        {
            if (Set(ref focusedRow, value))
            {
                if (value is not null) value.LastViewed = DateTimeOffset.UtcNow;
                Notify(nameof(HasFocusedRow));
                Notify(nameof(FocusedSummary));
                Notify(nameof(StudioCounterText));
            }
        }
    }
    public bool HasFocusedRow => focusedRow is not null;
    public string FocusedSummary => focusedRow is null ? ""
        : focusedRow.Result is { } r
            ? $"{focusedRow.Size} · 时长 {TimeSpan.FromSeconds(r.Duration):hh\\:mm\\:ss} · {r.Frames.Count(f => f.Jpeg is not null)}/6 张截图" + (focusedRow.PreviewBytes > 0 ? $" · {focusedRow.PreviewTraffic}" : "")
            : $"{focusedRow.TypeLabel} · {focusedRow.Size} · {focusedRow.PreviewStatus}";
    public string StudioCounterText
    {
        get
        {
            var visible = VisibleRows.ToArray();
            if (visible.Length == 0 || focusedRow is null) return "0 / 0";
            var index = Array.IndexOf(visible, focusedRow);
            return $"{Math.Max(0, index + 1)} / {visible.Length}";
        }
    }

    public IEnumerable<AddFileRow> VisibleRows => FilesView.Cast<AddFileRow>();
    public bool CanParse => !working && !string.IsNullOrWhiteSpace(LinksText);
    public bool CanPasteClipboard => !working;
    public string ParseButtonLabel => working ? "正在解析…" : "解析并添加";
    public int ParseCompletedCount => parseCompletedCount;
    public int ParseTotalCount => parseTotalCount;
    public double ParseProgressPercent => parseTotalCount <= 0 ? 0.0 : Math.Clamp(parseCompletedCount * 100.0 / parseTotalCount, 4.0, 100.0);
    public string ParseProgressText => working && parseTotalCount > 0 ? $"正在并发解析 {parseCompletedCount} / {parseTotalCount} 个分享链接…" : "";
    public string SubmitButtonText
    {
        get
        {
            var included = Rows.Where(r => r.Included).ToArray();
            if (included.Length == 0) return StartImmediately ? "下载所选文件" : "加入下载队列";
            var totalBytes = included.Sum(r => r.File.Size);
            var prefix = StartImmediately ? "下载所选" : "仅加入队列";
            return $"{prefix}（{included.Length} 项 · {Format.Bytes(totalBytes)}）";
        }
    }
    public bool CanImport => !working && Rows.Any(r => r.Included);
    public bool CanBatchPreview => previewRunner is not null && VisibleRows.Any(r => r.Included && r.CanGenerate);
    public bool CanStopPreview => jobs.Count > 0;
    public bool HasVisibleRows => VisibleRows.Any();
    public bool HasSelectedVisible => VisibleRows.Any(r => r.Included);
    public int SelectedVisibleCount => VisibleRows.Count(r => r.Included);
    public int VisibleCount => VisibleRows.Count();
    public bool? AllVisibleSelected
    {
        get
        {
            var visible = VisibleRows.ToArray();
            if (visible.Length == 0) return false;
            var checkedCount = visible.Count(r => r.Included);
            if (checkedCount == 0) return false;
            if (checkedCount == visible.Length) return true;
            return null;
        }
        set
        {
            // Tri-state header click: if currently all selected -> unselect all; otherwise -> select all
            var allCurrentlySelected = AllVisibleSelected == true;
            if (allCurrentlySelected) SelectNoneVisible();
            else SelectAllVisible();
        }
    }
    public string SelectAllHeaderText => VisibleCount == 0 ? "全选" : $"已选 {SelectedVisibleCount} / {VisibleCount}";
    public string RemoveSelectedLabel => SelectedVisibleCount > 0 ? $"移除已选 ({SelectedVisibleCount})" : "移除已选";
    public string BatchPreviewLabel
    {
        get
        {
            var count = VisibleRows.Count(NeedsBatchPreview);
            return count > 0 ? $"生成预览 ({count})" : "生成预览";
        }
    }
    public bool CanClearList => !working && Rows.Count > 0;
    public bool HasParseFailures => parseFailures.Count > 0;
    public string LinkSummaryText => $"待下载列表 · {Rows.Count} 个文件";
    public string PreviewQueueText => jobs.Count > 0 ? $"预览任务 {jobs.Count} 个" : "";
    public string SelectionSummaryText
    {
        get
        {
            var included = Rows.Where(r => r.Included).ToArray();
            var bytes = included.Sum(r => r.File.Size);
            var inQueue = Rows.Count(r => r.IsInQueue);
            var queuePart = inQueue > 0 ? $" · {inQueue} 个已在下载列表" : "";
            return Rows.Count == 0 ? "粘贴链接并解析后即可筛选文件"
                : $"当前显示 {VisibleRows.Count()} 个 · 已选 {included.Length} / {Rows.Count} 个{queuePart} · 共 {Format.Bytes(bytes)}";
        }
    }
    public string QuotaWarningText
    {
        get
        {
            if (quotaStatusProvider is null || !Rows.Any(r => r.Included)) return "";
            var (title, warning) = quotaStatusProvider();
            return warning ? title : "";
        }
    }
    public bool HasQuotaWarning => !string.IsNullOrEmpty(QuotaWarningText);
    public IReadOnlyList<RemoteFile> LastSubmittedFiles { get; private set; } = [];

    public void PrepareIncomingLinks(string text, bool autoParse = false)
    {
        LinksText = text;
        LinkEntryExpanded = true;
        if (autoParse && CanParse) _ = ParseAsync();
    }

    public void SyncDefaultDirectory(string directory, bool force = false)
    {
        if (string.IsNullOrWhiteSpace(directory)) return;
        if (!force && directoryCustomized && !string.IsNullOrWhiteSpace(DirectoryPath)) return;
        syncingDirectory = true;
        try { DirectoryPath = directory; directoryCustomized = false; }
        finally { syncingDirectory = false; }
    }

    public Task ParseAsync() => ParseBatchAsync(retryFailed: false);
    public Task RetryParseAsync() => ParseBatchAsync(retryFailed: true);

    private async Task ParseBatchAsync(bool retryFailed)
    {
        if (working || disposed) return;
        try
        {
            ParseRequest[] requests;
            if (retryFailed) requests = parseFailures.Select(f => f.Request).ToArray();
            else
            {
                var candidates = MegaLink.ExtractCandidates(LinksText);
                var unique = new HashSet<string>();
                var pending = new List<ParseRequest>();
                for (var i = 0; i < candidates.Count; i++)
                {
                    try { var link = MegaLink.Parse(candidates[i]); if (unique.Add(link.Canonical)) pending.Add(new(i + 1, link, null)); }
                    catch (FormatException error) { pending.Add(new(i + 1, null, error.Message)); }
                }
                requests = pending.ToArray();
            }
            if (requests.Length == 0) return;
            if (requests.Length > 100) throw new FormatException("一次最多解析 100 个分享链接。");
            parseCompletedCount = 0;
            parseTotalCount = requests.Length;
            IsWorking = true;
            StatusText = $"正在解析 0 / {requests.Length} 个链接…";
            NotifyParseProgress();
            var results = new IReadOnlyList<RemoteFile>?[requests.Length];
            var errors = new string?[requests.Length];
            MegaException? quota = null;
            using var slots = new SemaphoreSlim(4, 4);
            var api = apiFactory();
            var token = parseCts.Token;
            await Task.WhenAll(requests.Select(async (request, index) =>
            {
                await slots.WaitAsync(token);
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (request.Link is null) errors[index] = request.Error;
                    else
                    {
                        try
                        {
                            var files = await api.ExpandAsync(request.Link, token);
                            if (files.Count == 0) throw new IOException("没有找到可下载的文件。");
                            results[index] = files;
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                        catch (Exception error)
                        {
                            errors[index] = FriendlyError(error);
                            if (error is MegaException { Quota: true } blocked) quota ??= blocked;
                        }
                    }
                }
                finally
                {
                    slots.Release();
                    var done = Interlocked.Increment(ref parseCompletedCount);
                    if (!disposed)
                    {
                        StatusText = $"正在解析 {done} / {requests.Length} 个链接…";
                        NotifyParseProgress();
                    }
                }
            }));
            token.ThrowIfCancellationRequested();
            if (disposed) return;
            LoadFiles(results.Where(files => files is not null).SelectMany(files => files!));
            parseFailures = requests.Select((request, index) => errors[index] is { } message ? new ParseFailure(request, message) : null).OfType<ParseFailure>().ToArray();
            if (quota is not null) quotaError?.Invoke(quota);
            var inQueueCount = Rows.Count(r => r.IsInQueue);
            if (parseFailures.Count == 0)
            {
                StatusText = inQueueCount > 0
                    ? $"其中 {inQueueCount} 个文件已在下载列表中（已默认取消勾选）。"
                    : "预览会消耗流量，每个视频最多 48 MiB。";
            }
            else
            {
                var baseStatus = $"解析完成：{requests.Length - parseFailures.Count} 个成功，{parseFailures.Count} 个失败";
                StatusText = inQueueCount > 0
                    ? $"{baseStatus}；其中 {inQueueCount} 个文件已在下载列表中（已默认取消勾选）。"
                    : baseStatus + "。";
            }
            LinkEntryExpanded = Rows.Count == 0;
        }
        catch (OperationCanceledException) when (parseCts.IsCancellationRequested) { }
        catch (Exception ex) { ShowError(ex); }
        finally { parseCompletedCount = 0; parseTotalCount = 0; IsWorking = false; if (!disposed) { NotifyParseProgress(); NotifyState(); } }
    }

    private void NotifyParseProgress()
    {
        Notify(nameof(ParseCompletedCount));
        Notify(nameof(ParseTotalCount));
        Notify(nameof(ParseProgressPercent));
        Notify(nameof(ParseProgressText));
    }

    public void LoadFiles(IEnumerable<RemoteFile> files)
    {
        var existing = Rows.Select(r => r.File.Identity).ToHashSet();
        foreach (var file in files)
        {
            if (!existing.Add(file.Identity)) continue;
            var row = new AddFileRow(file);
            if (queueStateLookup?.Invoke(file.Identity) is { } queuedState)
            {
                row.QueuedState = queuedState;
                row.Included = false;
            }
            row.PropertyChanged += RowChanged;
            Rows.Add(row);
        }
        SyncQueueStates(notify: false);
        UpdateCategories();
        RebuildFolderTree();
        RefreshView();
        FocusedRow ??= VisibleRows.FirstOrDefault();
    }

    public void SyncQueueStates(bool notify = true)
    {
        if (queueStateLookup is null || disposed) return;
        var changed = false;
        foreach (var row in Rows)
        {
            var latest = queueStateLookup(row.File.Identity);
            if (row.QueuedState != latest)
            {
                row.QueuedState = latest;
                changed = true;
            }
        }
        if (changed && notify) NotifyState();
    }

    public void ShowParseFailures()
    {
        if (parseFailures.Count == 0) return;
        var text = string.Join("\n\n", parseFailures.Select(f => $"第 {f.Request.Number} 个链接：{f.Message}"));
        if (ShowFailuresRequested is not null) ShowFailuresRequested(text, "链接解析失败");
        else MessageWindow.ShowMessage(text, "链接解析失败");
    }

    public void SelectAllVisible() { foreach (var row in VisibleRows.ToArray()) row.Included = true; SyncFolderTreeStates(); NotifyState(); }
    public void SelectNoneVisible() { foreach (var row in VisibleRows.ToArray()) row.Included = false; SyncFolderTreeStates(); NotifyState(); }
    public void ApplyRangeSelection(AddFileRow anchor, AddFileRow target, bool included)
    {
        var visible = VisibleRows.ToArray();
        var a = Array.IndexOf(visible, anchor);
        var b = Array.IndexOf(visible, target);
        if (a < 0 || b < 0) return;
        var start = Math.Min(a, b);
        var end = Math.Max(a, b);
        for (var i = start; i <= end; i++) visible[i].Included = included;
        SyncFolderTreeStates();
        NotifyState();
    }
    public void RemoveVisible() => RemoveRows(VisibleRows.ToArray());
    public void RemoveSelectedVisible() => RemoveRows(VisibleRows.Where(r => r.Included).ToArray());

    public void ClearList()
    {
        if (working) return;
        RemoveRows(Rows.ToArray());
        LastSubmittedFiles = [];
        LinkEntryExpanded = true;
        StatusText = "已清空列表。";
        NotifyState();
    }

    public void RemoveRows(IEnumerable<AddFileRow> rows)
    {
        var targets = rows.Where(Rows.Contains).Distinct().ToArray();
        if (targets.Length == 0) return;
        var visibleBefore = VisibleRows.ToArray();
        var focusedIdx = FocusedRow is null ? -1 : Array.IndexOf(visibleBefore, FocusedRow);
        var focusedRemoved = FocusedRow is not null && targets.Contains(FocusedRow);

        foreach (var row in targets)
        {
            if (jobs.TryGetValue(row, out var work)) work.Cts.Cancel();
            row.PropertyChanged -= RowChanged;
            Rows.Remove(row);
            row.Result = null;
        }
        UpdateCategories();
        RebuildFolderTree();
        RefreshView();

        if (focusedRemoved)
        {
            var remaining = VisibleRows.ToArray();
            FocusedRow = remaining.Length == 0 ? null : remaining[Math.Clamp(focusedIdx, 0, remaining.Length - 1)];
        }
        NotifyState();
    }

    private static bool NeedsBatchPreview(AddFileRow row) => row.Included && row.CanGenerate && !row.HasCompletePreview;

    public void BatchGeneratePreview()
    {
        if (disposed || previewRunner is null) return;
        var candidates = VisibleRows.Where(r => r.Included && r.CanGenerate).ToArray();
        if (candidates.Length == 0) return;

        var skipped = candidates.Where(r => r.HasCompletePreview).ToArray();
        var toQueue = candidates.Where(r => !r.HasCompletePreview).ToArray();

        foreach (var row in toQueue)
            _ = QueuePreviewAsync(row);

        if (skipped.Length > 0)
        {
            var message = toQueue.Length > 0
                ? $"已开始为 {toQueue.Length} 个视频生成预览，跳过 {skipped.Length} 个已完整生成预览的视频。"
                : $"已跳过 {skipped.Length} 个已完整生成预览的视频，如需刷新请单独点击视频的“重新生成”。";
            StatusText = message;
            notifyInfo?.Invoke(message);
        }
    }

    public void StopAllPreviews()
    {
        foreach (var job in jobs.Values.ToArray()) job.Cts.Cancel();
    }

    public void CancelPreview(AddFileRow row)
    {
        if (jobs.TryGetValue(row, out var job)) job.Cts.Cancel();
    }

    internal Task GenerateFirstVideoPreviewAsync() => Rows.FirstOrDefault(r => r.IsVideo) is { } row ? QueuePreviewAsync(row) : Task.CompletedTask;

    public Task QueuePreviewAsync(AddFileRow row)
    {
        if (disposed || previewRunner is null || !row.IsVideo || !Rows.Contains(row)) return Task.CompletedTask;
        if (jobs.TryGetValue(row, out var existing)) return existing.Work;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(parseCts.Token);
        row.PreviewBusy = true; row.PreviewStatus = "排队中"; row.PreviewBytes = 0; row.PreviewDetail = "等待生成预览";
        var work = RunPreviewAsync(row, cts, previewQueue.AddLast(row));
        jobs[row] = (cts, work);
        NotifyState();
        return work;
    }

    private async Task RunPreviewAsync(AddFileRow row, CancellationTokenSource cts, LinkedListNode<AddFileRow> entry)
    {
        await Task.Yield();
        var acquired = false;
        bool Current() => !disposed && Rows.Contains(row) && row.PreviewBusy && !cts.IsCancellationRequested && jobs.TryGetValue(row, out var job) && job.Cts == cts;
        try
        {
            while (activePreviews >= PreviewConcurrency || previewQueue.First != entry)
                await previewSlotChanged.Task.WaitAsync(cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            previewQueue.Remove(entry);
            activePreviews++; acquired = true;
            WakePreviewQueue();
            row.PreviewStatus = "生成中";
            var elapsed = Stopwatch.StartNew();
            var progress = new Progress<VideoPreviewProgress>(p =>
            {
                if (!Current()) return;
                row.PreviewBytes = p.NetworkBytes; row.PreviewDetail = p.Message;
                row.PreviewStatus = $"生成中 · {Format.Bytes((long)(p.NetworkBytes / Math.Max(.1, elapsed.Elapsed.TotalSeconds)))}/s";
            });
            var result = await previewRunner!(row.File, progress, cts.Token);
            if (!Current()) return;
            row.Result = result; row.LastViewed = DateTimeOffset.UtcNow; row.PreviewBytes = result.NetworkBytes;
            var ready = row.Tiles.Count(t => t.Image is not null);
            row.PreviewStatus = ready == VideoPreview.FrameCount ? $"完成 · {VideoPreview.FrameCount} 张截图" : ready > 0 ? $"部分完成 · {ready}/{VideoPreview.FrameCount} 张" : "未生成可用截图";
            row.PreviewDetail = string.Join("；", result.Frames.Where(f => f.Error is not null).Select(f => UserText.Compact(f.Error!)).Distinct());
            TrimPreviewCache(row);
            if (ReferenceEquals(FocusedRow, row)) Notify(nameof(FocusedSummary));
        }
        catch (OperationCanceledException) { if (!disposed && Rows.Contains(row)) row.PreviewStatus = "已取消"; }
        catch (Exception ex)
        {
            if (!disposed && Rows.Contains(row))
            {
                row.PreviewStatus = "生成失败"; row.PreviewDetail = FriendlyError(ex);
                if (ex is MegaException { Quota: true } quota) quotaError?.Invoke(quota);
            }
        }
        finally
        {
            if (entry.List is not null) previewQueue.Remove(entry);
            if (acquired) activePreviews--;
            WakePreviewQueue();
            jobs.Remove(row); row.PreviewBusy = false; cts.Dispose();
            if (!disposed) NotifyState();
        }
    }

    private void WakePreviewQueue()
    {
        var changed = previewSlotChanged;
        previewSlotChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
        changed.TrySetResult();
    }

    private void TrimPreviewCache(AddFileRow current)
    {
        static long Size(AddFileRow row) => row.Result?.Frames.Sum(f => (long)(f.Jpeg?.Length ?? 0)) ?? 0;
        var total = Rows.Sum(Size);
        foreach (var row in Rows.Where(r => r != current && r != FocusedRow && r.Result is not null).OrderBy(r => r.LastViewed))
        {
            if (total <= 128L * 1024 * 1024) break;
            total -= Size(row);
            row.Result = null;
            row.PreviewStatus = "请重新生成预览";
        }
    }

    public void MoveFocus(int delta)
    {
        var visible = VisibleRows.ToArray();
        if (visible.Length == 0) { FocusedRow = null; return; }
        var current = FocusedRow is null ? -1 : Array.IndexOf(visible, FocusedRow);
        var next = current < 0 ? 0 : Math.Clamp(current + delta, 0, visible.Length - 1);
        FocusedRow = visible[next];
    }

    public void ToggleFocusedIncluded()
    {
        if (FocusedRow is null) return;
        FocusedRow.Included = !FocusedRow.Included;
        SyncFolderTreeStates();
        NotifyState();
    }

    public void RemoveFocused()
    {
        if (FocusedRow is not null) RemoveRows([FocusedRow]);
    }

    public void RequestLightbox(AddFileRow row, int frameIndex = 0)
    {
        if (!row.CanViewPreview) return;
        FocusedRow = row;
        row.LastViewed = DateTimeOffset.UtcNow;
        OpenLightboxRequested?.Invoke(row, frameIndex);
    }

    public async Task<bool> SubmitAsync()
    {
        try
        {
            if (working) return false;
            var selected = Rows.Where(r => r.Included).Select(r => r.File).ToArray();
            if (selected.Length == 0) throw new IOException("请至少勾选一个文件。");
            if (!Path.IsPathFullyQualified(DirectoryPath.Trim())) throw new IOException("请选择完整的本地保存路径。");
            var fullDir = Path.GetFullPath(DirectoryPath.Trim());
            var submitTask = submitDownloads(selected, fullDir, StartImmediately, null);
            if (submitTask is Task<AddFilesResult> resultTask)
            {
                var outcome = await resultTask;
                if (outcome.Cancelled || outcome.OpenQueue || outcome.AddedCount == 0)
                {
                    SyncQueueStates();
                    return false;
                }
            }
            else
            {
                await submitTask;
            }
            LastSubmittedFiles = selected;
            directoryCustomized = false;
            ClearList();
            ImportCompleted?.Invoke();
            return true;
        }
        catch (Exception ex) { ShowError(ex); return false; }
    }

    public void CancelPendingWork()
    {
        parseCts.Cancel();
        parseCts.Dispose();
        parseCts = new();
        StopAllPreviews();
    }

    public void Dispose()
    {
        disposed = true;
        ThemeManager.Changed -= RefreshRowThemes;
        parseCts.Cancel();
        StopAllPreviews();
        foreach (var row in Rows) row.PropertyChanged -= RowChanged;
    }

    private bool MatchesFilter(object item)
    {
        var row = (AddFileRow)item;
        if (navMode == ImportNavMode.Categories)
        {
            if (selectedCategory != FileCategory.All && row.Category != selectedCategory) return false;
        }
        else if (selectedFolderNode is not null)
        {
            var dir = row.RelativeDirectory.Replace('/', '\\').Trim('\\');
            var target = selectedFolderNode.FullPath;
            if (!string.IsNullOrEmpty(target) && !dir.Equals(target, StringComparison.OrdinalIgnoreCase) &&
                !dir.StartsWith(target + "\\", StringComparison.OrdinalIgnoreCase))
                return false;
        }
        if (!string.IsNullOrWhiteSpace(searchQuery) && !row.File.Name.Contains(searchQuery, StringComparison.CurrentCultureIgnoreCase))
            return false;
        var minBytes = minSize switch { MinSizeOption.Mb10 => 10L * 1024 * 1024, MinSizeOption.Mb100 => 100L * 1024 * 1024, MinSizeOption.Mb500 => 500L * 1024 * 1024, _ => 0L };
        if (row.File.Size < minBytes) return false;
        return true;
    }

    private void ApplySort()
    {
        FilesView.SortDescriptions.Clear();
        switch (sortMode)
        {
            case ImportSortMode.SizeDesc: FilesView.SortDescriptions.Add(new SortDescription("File.Size", ListSortDirection.Descending)); break;
            case ImportSortMode.SizeAsc: FilesView.SortDescriptions.Add(new SortDescription("File.Size", ListSortDirection.Ascending)); break;
            case ImportSortMode.NameAsc: FilesView.SortDescriptions.Add(new SortDescription("File.Name", ListSortDirection.Ascending)); break;
        }
        RefreshView();
    }

    private void RefreshView()
    {
        FilesView.Refresh();
        if (FocusedRow is not null && !VisibleRows.Contains(FocusedRow))
            FocusedRow = VisibleRows.FirstOrDefault();
        NotifyState();
    }

    private void UpdateCategories()
    {
        foreach (var cat in Categories)
            cat.Count = cat.Category == FileCategory.All ? Rows.Count : Rows.Count(r => r.Category == cat.Category);
    }

    private void RebuildFolderTree()
    {
        FolderTree.Clear();
        var root = new ImportFolderNode("全部目录", "");
        root.CheckedChanged += () => { SyncFolderTreeStates(); NotifyState(); };
        var map = new Dictionary<string, ImportFolderNode>(StringComparer.OrdinalIgnoreCase) { [""] = root };

        foreach (var row in Rows)
        {
            var dir = row.RelativeDirectory.Replace('/', '\\').Trim('\\');
            if (string.IsNullOrEmpty(dir))
            {
                root.DirectFiles.Add(row);
                continue;
            }
            var parts = dir.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            var currentPath = "";
            var parent = root;
            foreach (var part in parts)
            {
                currentPath = string.IsNullOrEmpty(currentPath) ? part : currentPath + "\\" + part;
                if (!map.TryGetValue(currentPath, out var node))
                {
                    node = new ImportFolderNode(part, currentPath);
                    node.CheckedChanged += () => { SyncFolderTreeStates(); NotifyState(); };
                    map[currentPath] = node;
                    parent.Children.Add(node);
                }
                parent = node;
            }
            parent.DirectFiles.Add(row);
        }
        root.SyncStateFromFiles();
        FolderTree.Add(root);
        selectedFolderNode = null;
    }

    private void SyncFolderTreeStates()
    {
        foreach (var root in FolderTree) root.SyncStateFromFiles();
    }

    private void RowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (disposed) return;
        if (e.PropertyName is nameof(AddFileRow.Included)) SyncFolderTreeStates();
        if (e.PropertyName is nameof(AddFileRow.Included) or nameof(AddFileRow.PreviewBusy) or nameof(AddFileRow.CanViewPreview) or nameof(AddFileRow.Result))
            NotifyState();
        if (ReferenceEquals(sender, FocusedRow)) Notify(nameof(FocusedSummary));
    }

    private void RefreshRowThemes() { foreach (var row in Rows) row.RefreshTheme(); }
    private static string FriendlyError(Exception ex) => ex switch
    {
        System.Net.Http.HttpRequestException => "无法连接 MEGA，请检查网络后重试。",
        OperationCanceledException => "连接超时，请重试。",
        _ => UserText.Compact(ex.Message)
    };
    private void ShowError(Exception ex) { if (disposed) return; if (ex is MegaException { Quota: true } quota) quotaError?.Invoke(quota); StatusText = FriendlyError(ex); }

    public void NotifyState()
    {
        foreach (var p in new[]
        {
            nameof(CanParse), nameof(CanPasteClipboard), nameof(ParseButtonLabel), nameof(CanImport), nameof(SubmitButtonText),
            nameof(CanBatchPreview), nameof(CanStopPreview),
            nameof(HasVisibleRows), nameof(HasSelectedVisible), nameof(SelectedVisibleCount), nameof(VisibleCount),
            nameof(AllVisibleSelected), nameof(SelectAllHeaderText), nameof(RemoveSelectedLabel), nameof(BatchPreviewLabel),
            nameof(CanClearList), nameof(HasParseFailures),
            nameof(LinkSummaryText), nameof(PreviewQueueText), nameof(SelectionSummaryText),
            nameof(QuotaWarningText), nameof(HasQuotaWarning), nameof(StudioCounterText), nameof(FocusedSummary)
        }) Notify(p);
    }
}
