using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using MegaModern.Core;

if (args.Length < 2)
{
    Console.Error.WriteLine("用法：MegaModern.LiveTests <链接文本文件> <输出目录> [--probe]");
    return 2;
}
var output = Path.GetFullPath(args[1]);
Directory.CreateDirectory(output);
var watch = Stopwatch.StartNew();
try
{
    var link = MegaLink.Parse((await File.ReadAllTextAsync(args[0])).Trim());
    if (link.IsFolder) throw new InvalidOperationException("本验收工具仅针对用户授权的单文件链接。");
    var audit = new RangeAudit(new SocketsHttpHandler { AllowAutoRedirect = false, MaxConnectionsPerServer = 8 });
    using var http = new HttpClient(audit) { Timeout = Timeout.InfiniteTimeSpan };
    http.DefaultRequestHeaders.UserAgent.ParseAdd("MegaModern/0.5");
    var api = new MegaApi(http);
    using var overall = new CancellationTokenSource(TimeSpan.FromMinutes(15));
    var remote = (await api.ExpandAsync(link, overall.Token)).Single();
    Console.WriteLine($"已解析文件：{Path.GetExtension(remote.Name)}；{remote.Size:N0} 字节；HTTPS 直链。");
    await AtomicFile.WriteJsonAsync(Path.Combine(output, "probe.json"), new
    {
        utc = DateTimeOffset.UtcNow, bytes = remote.Size, extension = Path.GetExtension(remote.Name), identity = remote.Identity,
        scope = "用户提供的单个公开文件；不执行下载内容；不保存直链或分享密钥", metadataResolved = true
    });
    if (args.Contains("--inspect-video"))
    {
        var source = await api.ResolveAsync(remote, overall.Token);
        var reader = new MegaRangeReader(http, source, 8L * 1024 * 1024);
        var atoms = new List<object>(); string? firstHeader = null;
        for (long position = 0, count = 0; position <= remote.Size - 16 && count < 128; count++)
        {
            byte[] header;
            try { header = await reader.ReadAsync(position, 16, overall.Token); }
            catch (PreviewLimitException) { break; }
            firstHeader ??= Convert.ToHexString(header);
            ulong size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header);
            var type = System.Text.Encoding.ASCII.GetString(header, 4, 4);
            if (size == 1) size = System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8));
            else if (size == 0) size = (ulong)(remote.Size - position);
            var valid = size >= 8 && size <= (ulong)(remote.Size - position);
            atoms.Add(new { offset = position, typeHex = Convert.ToHexString(header.AsSpan(4, 4)), type = type.All(char.IsAsciiLetter) ? type : "非标准标记", size, valid });
            if (!valid) break;
            position += (long)size;
        }
        await AtomicFile.WriteJsonAsync(Path.Combine(output, "container-layout.json"), new { remote.Size, firstHeader, atoms, reader.NetworkBytes });
        await File.WriteAllBytesAsync(Path.Combine(output, "header-sample.bin"), await reader.ReadAsync(0, (int)Math.Min(MegaRangeReader.BlockSize, remote.Size), overall.Token));
        Console.WriteLine($"容器检查完成，读取 {reader.NetworkBytes:N0} 字节，共 {atoms.Count} 个顶层记录。");
        return 0;
    }
    if (args.Contains("--preview"))
    {
        var ffIndex = Array.IndexOf(args, "--ffmpeg");
        if (ffIndex < 0 || ffIndex + 1 >= args.Length) throw new ArgumentException("--preview 需要 --ffmpeg <已核实的视频组件路径>。");
        var estimate = await api.EstimateQuotaAsync([new(remote)], overall.Token);
        Console.WriteLine("配额预估：" + estimate.State);
        var previewSource = await api.ResolveAsync(remote, overall.Token); var probeBytes = 0;
        await MegaAccessProbe.CheckAsync(http, previewSource, n => probeBytes += n, overall.Token);
        Console.WriteLine("单字节下载探测通过。");
        var budgetIndex = Array.IndexOf(args, "--preview-budget-mib");
        var previewBudget = 48;
        if (budgetIndex >= 0 && (budgetIndex + 1 >= args.Length || !int.TryParse(args[budgetIndex + 1], out previewBudget) || previewBudget is < 1 or > 256))
            throw new ArgumentException("预览验证预算需要 1–256 MiB。");
        var diagnostics = new ConcurrentQueue<string>();
        var connectionsIndex = Array.IndexOf(args, "--preview-connections"); var previewConnections = 3;
        if (connectionsIndex >= 0 && (connectionsIndex + 1 >= args.Length || !int.TryParse(args[connectionsIndex + 1], out previewConnections) || previewConnections is < 1 or > 8))
            throw new ArgumentException("预览连接数需要 1–8。");
        long previewRead = 0;
        var reader = new MegaRangeReader(http, previewSource, previewBudget * 1024L * 1024, receivedBytes: n =>
        {
            var received = Interlocked.Add(ref previewRead, n);
            if ((received - n) / (1024 * 1024) != received / (1024 * 1024)) Console.WriteLine($"预览已接收 {received / (1024 * 1024)} MiB");
        }, refresh: token => api.ResolveAsync(remote, token), connectionCount: previewConnections);
        var stageProgress = new Progress<VideoPreviewProgress>(p => Console.WriteLine(p.Message));
        VideoPreviewResult previewResult;
        var previewWatch = Stopwatch.StartNew();
        try { previewResult = await new VideoPreview(Path.GetFullPath(args[ffIndex + 1]), text => diagnostics.Enqueue(text)).CreateAsync(reader, stageProgress, overall.Token); }
        finally
        {
            previewWatch.Stop();
            await AtomicFile.WriteJsonAsync(Path.Combine(output, "preview-requests.json"), new { bytes = reader.NetworkBytes, peakConnections = reader.PeakConnections,
                connectionLimit = reader.ConnectionLimit, ranges = audit.Ranges.Select(r => new { r.Start, r.End }).ToArray(), elapsedSeconds = watch.Elapsed.TotalSeconds, previewElapsedSeconds = previewWatch.Elapsed.TotalSeconds });
            await File.WriteAllLinesAsync(Path.Combine(output, "decoder-diagnostics.txt"), diagnostics);
        }
        for (var i = 0; i < previewResult.Frames.Count; i++)
            if (previewResult.Frames[i].Jpeg is { } bytes) await File.WriteAllBytesAsync(Path.Combine(output, $"preview-{i + 1}.jpg"), bytes);
        var succeeded = previewResult.Frames.Count(x => x.Jpeg is not null);
        await AtomicFile.WriteJsonAsync(Path.Combine(output, "live-preview-result.json"), new
        {
            utc = DateTimeOffset.UtcNow, fileBytes = remote.Size, previewResult.Duration, previewResult.NetworkBytes, connectionLimit = reader.ConnectionLimit, peakConnections = reader.PeakConnections, previewElapsedSeconds = previewWatch.Elapsed.TotalSeconds, probeBytes, quotaState = estimate.State.ToString(),
            frames = previewResult.Frames.Select(x => new { x.Seconds, succeeded = x.Jpeg is not null, bytes = x.Jpeg?.Length ?? 0, x.Error }),
            elapsedSeconds = watch.Elapsed.TotalSeconds, passed = succeeded == 6,
            scope = "用户授权的同一文件；只获取稀疏片段并离线解码截图，不执行文件、不播放音频、不输出链接/密钥/原文件名。截图仅保存在忽略提交的私有目录。"
        });
        Console.WriteLine($"预览：{succeeded}/6 张；远端读取 {previewResult.NetworkBytes:N0} 字节；时长 {previewResult.Duration:0.##} 秒；配额预估 {estimate.State}；下载探测 {probeBytes} 字节。");
        return succeeded == 6 ? 0 : 1;
    }
    if (args.Contains("--probe")) return 0;
    var existingIndex = Array.IndexOf(args, "--repair-existing");
    if (existingIndex >= 0)
    {
        if (existingIndex + 1 >= args.Length) throw new ArgumentException("--repair-existing 后需要原始本地文件路径。");
        var existing = Path.GetFullPath(args[existingIndex + 1]);
        if (new FileInfo(existing).Length != remote.Size || remote.Size <= DownloadEngine.BlockSize)
            throw new InvalidOperationException("本地原件大小不符或不足以验证分块修复。");
        Console.WriteLine("正在验证已有原件并准备独立的损坏测试副本。");
        if (!await MegaCrypto.VerifyFileAsync(existing, remote.Key, null, overall.Token)) throw new CryptographicException("本地原件未通过 MEGA 校验，未创建损坏测试。");
        var corruptBlockArgument = Array.IndexOf(args, "--corrupt-block");
        var corruptBlock = 0;
        if (corruptBlockArgument >= 0 && (corruptBlockArgument + 1 >= args.Length || !int.TryParse(args[corruptBlockArgument + 1], out corruptBlock)))
            throw new ArgumentException("--corrupt-block 需要有效的块号。");
        var corruptStart = (long)corruptBlock * DownloadEngine.BlockSize;
        if (corruptBlock < 0 || corruptStart < 0 || corruptStart + 77 >= remote.Size) throw new ArgumentException("注入错误的块号或偏移超出文件范围。");
        var corruptEnd = Math.Min(corruptStart + DownloadEngine.BlockSize, remote.Size) - 1;
        var priorityEvent = args.Contains("--risk-priority");
        string originalHash;
        await using (var original = File.OpenRead(existing)) originalHash = Convert.ToHexString(await SHA256.HashDataAsync(original, overall.Token));
        var repairId = Guid.NewGuid();
        var repairedDestination = SafePaths.Unique(SafePaths.Under(output, null, remote.Name));
        var repairPart = Path.Combine(output, $".megamodern-{repairId:N}.part");
        File.Copy(existing, repairPart, overwrite: false);
        var receipts = new List<BlockReceipt>();
        await using (var copy = new FileStream(repairPart, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, DownloadEngine.BlockSize, FileOptions.Asynchronous))
        {
            var bytes = new byte[DownloadEngine.BlockSize];
            for (long start = 0; start < remote.Size; start += DownloadEngine.BlockSize)
            {
                var length = (int)Math.Min(DownloadEngine.BlockSize, remote.Size - start);
                copy.Position = start; await copy.ReadExactlyAsync(bytes.AsMemory(0, length), overall.Token);
                if (start == corruptStart)
                {
                    bytes[77] ^= 128;
                    copy.Position = start; await copy.WriteAsync(bytes.AsMemory(0, length), overall.Token); copy.Flush(flushToDisk: true);
                }
                // Record the corrupt bytes too: simulates an error already present on first receipt,
                // which cannot be located by rechecking self-computed local SHA-256 receipts.
                receipts.Add(new((int)(start / DownloadEngine.BlockSize), Convert.ToHexString(SHA256.HashData(bytes.AsSpan(0, length)))));
            }
        }
        List<BlockHistory>? history = priorityEvent ? [new(corruptBlock, Truncations: 1, Retries: 1, LastSequence: 1,
            LastEventUtc: DateTimeOffset.UtcNow, LastEvent: BlockEventKind.Truncated.ToString(), LastByteOffset: corruptStart + 19)] : null;
        await AtomicFile.WriteJsonAsync(repairPart + ".json", new ResumeState(1, remote.Identity, remote.Size, DownloadEngine.BlockSize, receipts, History: history));
        audit.ExpectedRepairRange = (corruptStart, corruptEnd);
        var repairProgress = new List<DownloadProgress>();
        long printed = -4000;
        var reporter = new InlineProgress<DownloadProgress>(p =>
        {
            repairProgress.Add(p);
            if (watch.ElapsedMilliseconds - printed > 4000 || p.Phase == "已完成")
            { printed = watch.ElapsedMilliseconds; Console.WriteLine(p.Phase + (p.Detail is null ? "" : "：" + p.Detail)); }
        });
        var repairResolved = await api.ResolveAsync(remote, overall.Token);
        await new DownloadEngine(http, new()).DownloadAsync(repairResolved, repairedDestination, repairId, 3, reporter, overall.Token,
            token => api.ResolveAsync(remote, token));
        string repairedHash;
        await using (var repairedContent = File.OpenRead(repairedDestination)) repairedHash = Convert.ToHexString(await SHA256.HashDataAsync(repairedContent, overall.Token));
        var ranges = audit.Ranges.ToArray();
        if (originalHash != repairedHash || !repairProgress.Any(p => p.Phase == "修复中") || ranges.Length == 0 ||
            ranges.Any(r => r.Start != corruptStart || r.End != corruptEnd))
            throw new InvalidOperationException("真实分块修复结果、状态或网络请求范围不符合预期。");
        await AtomicFile.WriteJsonAsync(Path.Combine(output, "live-repair-result.json"), new
        {
            utc = DateTimeOffset.UtcNow, success = true, size = remote.Size, sha256 = repairedHash, originalSha256 = originalHash,
            injectedCorruptionOffset = corruptStart + 77, injectedBlock = corruptBlock,
            corruptedReceiptAlsoPersisted = true, metaMacVerified = true,
            injectedPriorityEvents = priorityEvent ? new[] { "Truncated", "RetryStarted" } : [], priorityEventsWereSimulated = priorityEvent,
            priorityReasonDisplayed = repairProgress.Any(p => p.Detail?.Contains("曾发生断流") == true),
            repairRangeRequests = ranges.Select(r => new { start = r.Start, end = r.End }).ToArray(),
            logicalRequestedBytes = ranges.Sum(r => r.End - r.Start + 1), fullFileRedownloaded = false,
            originalUnmodified = true, elapsedSeconds = watch.Elapsed.TotalSeconds, downloadedContentExecuted = false
        });
        Console.WriteLine($"PASS 真实服务自动修复；额外请求 {ranges.Sum(r => r.End - r.Start + 1):N0} 字节；最终 SHA-256 {repairedHash}");
        return 0;
    }
    // Require an explicit choice before a test that would transfer over 512 MiB.
    if (remote.Size > 512L * 1024 * 1024 && !args.Contains("--allow-large"))
        throw new InvalidOperationException("文件超过 512 MiB，已完成元数据检查；完整传输需明确选择 --allow-large。");
    if (remote.Size <= DownloadEngine.BlockSize)
        throw new InvalidOperationException("文件不足一个续传块，无法验证跨实例跳过已完成块；请使用本地回归覆盖续传，或提供更大的文件。");
    var id = Guid.NewGuid();
    var destination = SafePaths.Unique(SafePaths.Under(output, null, remote.Name));
    var part = Path.Combine(Path.GetDirectoryName(destination)!, $".megamodern-{id:N}.part");
    var resolved = await api.ResolveAsync(remote, overall.Token);
    using var pause = CancellationTokenSource.CreateLinkedTokenSource(overall.Token);
    var pausedAt = 0L;
    var first = new InlineProgress<DownloadProgress>(p =>
    {
        if (p.Phase == "下载中" && p.DurableBytes >= DownloadEngine.BlockSize && File.Exists(part + ".json"))
        {
            // One connection means this report is the first fully committed block.
            Interlocked.Exchange(ref pausedAt, p.DurableBytes); pause.Cancel();
        }
    });
    try { await new DownloadEngine(http, new()).DownloadAsync(resolved, destination, id, 1, first, pause.Token); }
    catch (OperationCanceledException) when (pause.IsCancellationRequested && !overall.IsCancellationRequested) { }
    if (pausedAt <= 0 || File.Exists(destination)) throw new InvalidOperationException("暂停未正确保留未完成状态。");
    var manifest = JsonSerializer.Deserialize<ResumeState>(await File.ReadAllTextAsync(part + ".json"))!;
    if (manifest.Blocks.Count == 0) throw new InvalidOperationException("暂停时没有已提交的分块凭据。");
    Console.WriteLine($"已暂停：{pausedAt:N0} 字节；已提交 {manifest.Blocks.Count} 个续传块。");
    await Task.Delay(800, overall.Token);
    var resumeProgress = new ConcurrentQueue<DownloadProgress>();
    long lastPrinted = 0;
    var resumed = new InlineProgress<DownloadProgress>(p =>
    {
        resumeProgress.Enqueue(p);
        var now = watch.ElapsedMilliseconds;
        if (now - Interlocked.Read(ref lastPrinted) > 4000 || p.Phase == "已完成")
        {
            Interlocked.Exchange(ref lastPrinted, now);
            Console.WriteLine($"{p.Phase}：{p.Completed:N0}/{p.Total:N0} 字节");
        }
    });
    // Re-create resolver and engine to exercise durable resume rather than in-memory state.
    var refreshed = await new MegaApi(http).ResolveAsync(remote, overall.Token);
    await new DownloadEngine(http, new()).DownloadAsync(refreshed, destination, id, 3, resumed, overall.Token);
    var resumedFrom = resumeProgress.FirstOrDefault(p => p.Phase == "下载中")?.Completed ?? 0;
    if (resumedFrom < DownloadEngine.BlockSize) throw new InvalidOperationException("新实例没有恢复已提交进度。");
    await using var content = File.OpenRead(destination);
    var sha256 = Convert.ToHexString(await SHA256.HashDataAsync(content, overall.Token));
    var result = new
    {
        utc = DateTimeOffset.UtcNow, success = true, size = remote.Size, sha256, metaMacVerified = true,
        pauseVerified = true, durableBlocksAtPause = manifest.Blocks.Count, resumedFrom, newEngineInstance = true,
        resumedConnections = 3, elapsedSeconds = watch.Elapsed.TotalSeconds, downloadedContentExecuted = false,
        scope = "仅用户授权文件；分享密钥与临时直链不写入报告"
    };
    await AtomicFile.WriteJsonAsync(Path.Combine(output, "live-result.json"), result);
    Console.WriteLine($"PASS 真实下载、暂停、新实例续传与 Meta-MAC 校验；SHA-256 {sha256}");
    return 0;
}
catch (Exception e)
{
    // Print categories and messages, never the full exception (which may contain signed URLs).
    Console.Error.WriteLine($"FAIL {e.GetType().Name}: {e.Message}");
    if (e.InnerException is { } inner) Console.Error.WriteLine($"原因 {inner.GetType().Name}: {inner.Message}");
    await AtomicFile.WriteJsonAsync(Path.Combine(output, "live-error.json"), new { utc = DateTimeOffset.UtcNow, type = e.GetType().Name, message = e.Message, innerType = e.InnerException?.GetType().Name, inner = e.InnerException?.Message });
    return 1;
}

sealed class RangeAudit(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    public ConcurrentQueue<(long Start, long End)> Ranges { get; } = new();
    public (long Start, long End)? ExpectedRepairRange { get; set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Method == HttpMethod.Get && request.RequestUri is { } uri)
        {
            var pair = uri.AbsolutePath.Split('/').Last().Split('-');
            if (pair.Length == 2 && long.TryParse(pair[0], out var start) && long.TryParse(pair[1], out var end))
            {
                if (ExpectedRepairRange is { } expected && (expected.Start != start || expected.End != end))
                    throw new InvalidOperationException("修复试图访问预期分块之外的数据，已在发出请求前停止。");
                Ranges.Enqueue((start, end));
            }
        }
        return base.SendAsync(request, ct);
    }
}
