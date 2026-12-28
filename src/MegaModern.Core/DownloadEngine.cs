using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace MegaModern.Core;

public sealed record DownloadProgress(long Completed, long Total, string Phase, double Verification = 0,
    long RepairBytes = 0, string? Detail = null, long DurableBytes = 0);
public sealed record BlockReceipt(int Index, string Sha256);
public sealed record ResumeState(int Schema, string Identity, long Size, int BlockSize, List<BlockReceipt> Blocks,
    RepairCheckpoint? Repair = null, List<BlockHistory>? History = null, List<int>? ActiveBlocks = null);

public sealed class BandwidthGate
{
    private readonly object sync = new();
    private readonly SemaphoreSlim turn = new(1, 1);
    private long rate;
    private double tokens;
    private double last;
    public long BytesPerSecond
    {
        get { lock (sync) return rate; }
        set { lock (sync) { rate = Math.Max(0, value); tokens = 0; last = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency; } }
    }
    public async Task WaitAsync(int bytes, CancellationToken ct)
    {
        // A cancellable token bucket avoids reserving minutes of future bandwidth after a pause.
        await turn.WaitAsync(ct);
        try
        {
            double remaining = bytes;
            while (remaining > 0)
            {
                lock (sync)
                {
                    if (rate == 0) return;
                    var now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
                    tokens = Math.Min(tokens + Math.Max(0, now - last) * rate, Math.Max(1, rate * .1));
                    last = now;
                    var consumed = Math.Min(tokens, remaining);
                    tokens -= consumed; remaining -= consumed;
                }
                if (remaining > 0) await Task.Delay(50, ct);
            }
        }
        finally { turn.Release(); }
    }
}

public sealed class DownloadEngine(HttpClient http, BandwidthGate bandwidth, Action<int>? receivedBytes = null)
{
    public const int BlockSize = 4 * 1024 * 1024;

    public async Task<string> DownloadAsync(ResolvedFile resolved, string destination, Guid taskId, int connections,
        IProgress<DownloadProgress>? progress, CancellationToken ct,
        Func<CancellationToken, Task<ResolvedFile>>? refresh = null)
    {
        var remote = resolved.File;
        if (remote.Size < 0 || remote.Size > (long)int.MaxValue * BlockSize) throw new IOException("文件大小超出支持范围。");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (File.Exists(destination)) throw new IOException("目标文件已存在。为保护已有文件，请移除此任务后重新导入。");
        var part = Path.Combine(Path.GetDirectoryName(destination)!, $".megamodern-{taskId:N}.part");
        var metadata = part + ".json";
        await using var file = new FileStream(part, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.RandomAccess);
        var state = await ReadResumeAsync(metadata, remote, ct);
        var resuming = state is not null;
        if (state is null)
        {
            // An orphaned or mismatched partial file must never be treated as downloaded data.
            file.SetLength(0);
            state = new(1, remote.Identity, remote.Size, BlockSize, []);
        }
        var blockCount = (int)((remote.Size + BlockSize - 1) / BlockSize);
        var repair = state.Repair;
        var journal = new BlockEventJournal(remote.Size, state.History);
        var active = new ConcurrentDictionary<int, byte>();
        var complete = new ConcurrentDictionary<int, string>();
        var scratch = new byte[BlockSize];
        progress?.Report(new(0, remote.Size, "检查续传"));
        foreach (var receipt in state.Blocks.DistinctBy(x => x.Index))
        {
            ct.ThrowIfCancellationRequested();
            if (receipt.Index < 0 || receipt.Index >= blockCount) continue;
            var start = (long)receipt.Index * BlockSize;
            var size = (int)Math.Min(BlockSize, remote.Size - start);
            if (start + size > file.Length) continue;
            var received = 0;
            while (received < size)
            {
                var n = await RandomAccess.ReadAsync(file.SafeFileHandle, scratch.AsMemory(received, size - received), start + received, ct);
                if (n == 0) break;
                received += n;
            }
            if (received != size) continue;
            if (Convert.ToHexString(SHA256.HashData(scratch.AsSpan(0, size))) == receipt.Sha256)
                complete[receipt.Index] = receipt.Sha256;
        }
        if (resuming)
        {
            foreach (var index in (state.ActiveBlocks ?? []).Where(i => i >= 0 && i < blockCount && (!complete.ContainsKey(i) || state.Repair is not null)).Distinct())
            {
                journal.Record(index, BlockEventKind.Interrupted);
                if (complete.ContainsKey(index)) journal.Record(index, BlockEventKind.Resumed);
            }
            // Only actual completed/incomplete boundaries, not every already downloaded block.
            for (var index = 0; index < blockCount; index++)
            {
                if (complete.ContainsKey(index))
                {
                    if (index + 1 < blockCount && !complete.ContainsKey(index + 1) || index > 0 && !complete.ContainsKey(index - 1))
                        journal.Record(index, BlockEventKind.ResumeBoundary);
                }
                else if (index == 0 || complete.ContainsKey(index - 1) || index + 1 < blockCount && complete.ContainsKey(index + 1) || (state.ActiveBlocks?.Contains(index) ?? false))
                    journal.Record(index, BlockEventKind.Resumed);
            }
        }
        file.SetLength(remote.Size);
        var durable = complete.Keys.Sum(i => Math.Min(BlockSize, remote.Size - (long)i * BlockSize));
        var inflight = new ConcurrentDictionary<int, long>();
        var persist = new SemaphoreSlim(1, 1);
        Task SaveStateAsync() => AtomicFile.WriteJsonAsync(metadata, new ResumeState(1, remote.Identity, remote.Size, BlockSize,
            complete.Select(p => new BlockReceipt(p.Key, p.Value)).OrderBy(p => p.Index).ToList(), repair,
            journal.Snapshot(), active.Keys.Order().ToList()), CancellationToken.None);
        using var batch = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = batch.Token;
        Exception? failure = null;
        var timer = Stopwatch.StartNew();
        long lastReport = 0;
        void Report(bool force = false)
        {
            var now = timer.ElapsedMilliseconds;
            if (!force && now - Interlocked.Read(ref lastReport) < 160) return;
            Interlocked.Exchange(ref lastReport, now);
            progress?.Report(new(Math.Min(remote.Size, Interlocked.Read(ref durable) + inflight.Values.Sum()), remote.Size, "下载中", DurableBytes: Interlocked.Read(ref durable)));
        }
        Report(true);
        try
        {
            await Parallel.ForEachAsync(Enumerable.Range(0, blockCount).Where(i => !complete.ContainsKey(i)),
                new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(connections, 1, 8), CancellationToken = token }, async (index, innerCt) =>
                {
                    var fetchStarted = false;
                    var fetched = false;
                    try
                    {
                        var offset = (long)index * BlockSize;
                        var size = (int)Math.Min(BlockSize, remote.Size - offset);
                        await persist.WaitAsync(innerCt);
                        try { active[index] = 0; await SaveStateAsync(); }
                        finally { persist.Release(); }
                        fetchStarted = true;
                        var bytes = await FetchBlockAsync(resolved.DownloadUri, offset, size, n => { inflight[index] = n; Report(); }, innerCt,
                            (kind, received) => journal.Record(index, kind, received));
                        fetched = true;
                        MegaCrypto.Transform(bytes, offset, remote.Key);
                        await RandomAccess.WriteAsync(file.SafeFileHandle, bytes, offset, innerCt);
                        await persist.WaitAsync(innerCt);
                        try
                        {
                            RandomAccess.FlushToDisk(file.SafeFileHandle);
                            complete[index] = Convert.ToHexString(SHA256.HashData(bytes));
                            repair = repair?.ForgetBlock(index);
                            active.TryRemove(index, out _);
                            inflight.TryRemove(index, out _);
                            Interlocked.Add(ref durable, size);
                            await SaveStateAsync();
                        }
                        finally { persist.Release(); }
                        Report(true);
                    }
                    catch (Exception e)
                    {
                        if (e is OperationCanceledException && (!fetchStarted || fetched)) journal.Record(index, BlockEventKind.Interrupted, inflight.GetValueOrDefault(index));
                        else if (fetched && (e is IOException or UnauthorizedAccessException)) journal.Record(index, BlockEventKind.DiskFailure, inflight.GetValueOrDefault(index));
                        if (e is not OperationCanceledException || !batch.IsCancellationRequested)
                            Interlocked.CompareExchange(ref failure, e, null);
                        await batch.CancelAsync(); throw;
                    }
                    finally { active.TryRemove(index, out _); }
                });
            ct.ThrowIfCancellationRequested();
            await file.FlushAsync(ct);
            RandomAccess.FlushToDisk(file.SafeFileHandle);
        }
        catch when (!ct.IsCancellationRequested && failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw(); throw;
        }
        finally
        {
            try { await SaveStateAsync(); }
            finally { persist.Dispose(); }
        }

        var repairSource = resolved;
        var refreshed = false;
        async Task RefreshAsync(CancellationToken token)
        {
            if (refresh is null) return;
            var candidate = await refresh(token);
            if (candidate.File.Identity != remote.Identity) throw new IOException("远端文件身份发生变化，已停止修复并保留下载数据。");
            repairSource = candidate;
        }
        async Task<byte[]> FetchRepairAsync(int index, Action<long> report, CancellationToken token)
        {
            active[index] = 0; await SaveStateAsync();
            try
            {
                if (!refreshed) { await RefreshAsync(token); refreshed = true; }
                var offset = (long)index * BlockSize;
                var length = (int)Math.Min(BlockSize, remote.Size - offset);
                byte[] bytes;
                try { bytes = await FetchBlockAsync(repairSource.DownloadUri, offset, length, report, token, (kind, received) => journal.Record(index, kind, received)); }
                catch (MegaException e) when (e.Expired && refresh is not null)
                {
                    await RefreshAsync(token);
                    bytes = await FetchBlockAsync(repairSource.DownloadUri, offset, length, report, token, (kind, received) => journal.Record(index, kind, received));
                }
                MegaCrypto.Transform(bytes, offset, remote.Key);
                return bytes;
            }
            finally { active.TryRemove(index, out _); }
        }
        async Task SaveRepairAsync(RepairCheckpoint? checkpoint)
        {
            repair = checkpoint;
            await SaveStateAsync();
        }
        try { await IntegrityRepair.VerifyAsync(file, part, remote, complete, repair, FetchRepairAsync, SaveRepairAsync, progress, ct, journal); }
        finally { await SaveStateAsync(); }
        ct.ThrowIfCancellationRequested();
        await file.DisposeAsync();
        // No overwrite, including when another app creates the destination during the download.
        File.Move(part, destination, overwrite: false);
        try { File.Delete(metadata); IntegrityRepair.CleanupBackups(part); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Stale metadata is harmless after atomic promotion. */ }
        progress?.Report(new(remote.Size, remote.Size, "已完成", 100));
        return destination;
    }

    private async Task<byte[]> FetchBlockAsync(Uri download, long start, int length, Action<long> progress, CancellationToken ct,
        Action<BlockEventKind, long>? onEvent = null)
    {
        // MEGA's data endpoint supports /start-end byte addressing (also used by the SDK).
        var builder = new UriBuilder(download) { Path = download.AbsolutePath.TrimEnd('/') + $"/{start}-{start + length - 1}" };
        for (var attempt = 0; ; attempt++)
        {
            long received = 0;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            try
            {
                using var response = await http.GetAsync(builder.Uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                var status = (int)response.StatusCode;
                if (status == 509) throw new MegaException("MEGA 传输配额已用尽。进度已保留，请稍后重试。", quota: true, retryAfterSeconds: QuotaTiming.FromHeaders(response.Headers));
                if (status is 403 or 404 or 410) throw new MegaException("下载地址已失效或无法访问。请点击重试以获取新地址。", expired: true);
                if (status == 429 || status >= 500) throw new MegaException("服务器暂时繁忙。", retryable: true);
                response.EnsureSuccessStatusCode();
                if (response.StatusCode != HttpStatusCode.OK && response.StatusCode != HttpStatusCode.PartialContent)
                    throw new MegaException("服务器没有返回文件数据。", invalidResponse: true);
                if (response.Content.Headers.ContentLength is long actual && actual != length)
                    throw new MegaException("服务器返回的分块长度不正确，已停止以保护文件。", invalidResponse: true);
                if (response.Content.Headers.ContentRange is { } range && (range.From != start || range.To != start + length - 1))
                    throw new MegaException("服务器返回的分块偏移不正确。", invalidResponse: true);
                var bytes = new byte[length];
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                var read = 0;
                progress(0);
                while (read < length)
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(45));
                    var count = await stream.ReadAsync(bytes.AsMemory(read, Math.Min(64 * 1024, length - read)), timeout.Token);
                    if (count == 0) throw new EndOfStreamException("网络连接提前结束。");
                    receivedBytes?.Invoke(count);
                    received = read + count;
                    // Bandwidth waits must not trigger the network idle timeout.
                    timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                    await bandwidth.WaitAsync(count, ct);
                    read += count;
                    received = read;
                    progress(read);
                }
                timeout.CancelAfter(TimeSpan.FromSeconds(45));
                var extra = new byte[1];
                if (await stream.ReadAsync(extra, timeout.Token) != 0) throw new MegaException("服务器返回了超出请求范围的数据。", invalidResponse: true);
                return bytes;
            }
            catch (Exception e)
            {
                var kind = ct.IsCancellationRequested ? BlockEventKind.Interrupted : e switch
                {
                    OperationCanceledException when ct.IsCancellationRequested => BlockEventKind.Interrupted,
                    OperationCanceledException => BlockEventKind.Timeout,
                    MegaException { Quota: true } => BlockEventKind.Quota,
                    MegaException { Expired: true } => BlockEventKind.AddressExpired,
                    MegaException { InvalidResponse: true } => BlockEventKind.InvalidResponse,
                    IOException => BlockEventKind.Truncated,
                    _ => BlockEventKind.NetworkFailure
                };
                onEvent?.Invoke(kind, received);
                if (attempt >= 3 || ct.IsCancellationRequested ||
                    !(e is HttpRequestException or IOException or OperationCanceledException || e is MegaException { Retryable: true })) throw;
                onEvent?.Invoke(BlockEventKind.RetryStarted, received);
                progress(0);
                try { await Task.Delay(TimeSpan.FromSeconds(1 << attempt), ct); }
                catch (OperationCanceledException) { onEvent?.Invoke(BlockEventKind.Interrupted, received); throw; }
            }
        }
    }

    private static async Task<ResumeState?> ReadResumeAsync(string path, RemoteFile file, CancellationToken ct)
    {
        if (!File.Exists(path)) return null;
        try
        {
            if (new FileInfo(path).Length > 32 * 1024 * 1024) return null;
            await using var stream = File.OpenRead(path);
            var state = await JsonSerializer.DeserializeAsync<ResumeState>(stream, cancellationToken: ct);
            return state is { Schema: 1, Blocks: not null } && state.Identity == file.Identity && state.Size == file.Size && state.BlockSize == BlockSize ? state : null;
        }
        catch (JsonException) { return null; }
    }

    public static void RemovePartial(string destination, Guid taskId)
    {
        var part = Path.Combine(Path.GetDirectoryName(destination)!, $".megamodern-{taskId:N}.part");
        File.Delete(part);
        File.Delete(part + ".json");
        if (Directory.Exists(Path.GetDirectoryName(part))) IntegrityRepair.CleanupBackups(part);
    }
}

public static class AtomicFile
{
    public static async Task WriteJsonAsync<T>(string path, T value, CancellationToken ct = default) =>
        await WriteBytesAsync(path, JsonSerializer.SerializeToUtf8Bytes(value, new JsonSerializerOptions { WriteIndented = true }), ct);

    public static async Task WriteBytesAsync(string path, byte[] bytes, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough | FileOptions.Asynchronous))
            {
                await file.WriteAsync(bytes, ct);
                await file.FlushAsync(ct);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

public sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
