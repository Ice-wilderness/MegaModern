using System.Net;

namespace MegaModern.Core;

public sealed class PreviewLimitException() : IOException("预览已达到流量上限，已停止继续读取。可查看已生成截图，或直接下载文件。");

// The cache is deliberately separate from download receipts: sparse preview data has not passed the file Meta-MAC.
public sealed class MegaRangeReader(HttpClient http, ResolvedFile source, long maxBytes = 48L * 1024 * 1024,
    BandwidthGate? bandwidth = null, Action<int>? receivedBytes = null,
    Func<CancellationToken, Task<ResolvedFile>>? refresh = null, int connectionCount = 3)
{
    public const int BlockSize = 1024 * 1024;
    private readonly object sync = new();
    private readonly SemaphoreSlim connections = CreateConnections(connectionCount);
    private readonly Dictionary<long, Task<byte[]>> cache = [];
    private long reservedBudget;
    private ResolvedFile current = source;
    private readonly RemoteFile remote = source.File;
    private long networkBytes;
    private int activeConnections, peakConnections;
    public long NetworkBytes => Interlocked.Read(ref networkBytes);
    public int PeakConnections => Volatile.Read(ref peakConnections);
    public int ConnectionLimit { get; } = connectionCount;
    public long Length => remote.Size;
    public string FileName => remote.Name;
    private static SemaphoreSlim CreateConnections(int count)
    {
        if (count is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(connectionCount), "预览连接数应为 1–8。");
        return new(count, count);
    }
    internal CancellationToken SessionToken { get; set; }
    internal async Task DrainAsync()
    {
        Task<byte[]>[] tasks; lock (sync) tasks = cache.Values.ToArray();
        try { await Task.WhenAll(tasks); } catch (Exception) { /* Original caller receives the error; drain only waits for outstanding reads. */ }
    }
    public async Task<byte[]> ReadAsync(long start, int length, CancellationToken ct)
    {
        if (start < 0 || length < 0 || start > Length || length > Length - start || length > BlockSize)
            throw new ArgumentOutOfRangeException(nameof(start));
        ct.ThrowIfCancellationRequested();
        var output = new byte[length];
        if (length == 0) return output;
        var firstStart = start / BlockSize * BlockSize;
        var lastStart = (start + length - 1) / BlockSize * BlockSize;
        var first = BlockAsync(firstStart, ct); byte[][] blocks;
        if (firstStart != lastStart)
        {
            Task<byte[]> last;
            try { last = BlockAsync(lastStart, ct); }
            catch (PreviewLimitException) { try { await first; } catch (Exception) { } throw; }
            blocks = await Task.WhenAll(first, last);
        }
        else blocks = [await first];
        var offset = (int)(start - firstStart); var copied = Math.Min(length, blocks[0].Length - offset);
        blocks[0].AsSpan(offset, copied).CopyTo(output);
        if (copied < length) blocks[1].AsSpan(0, length - copied).CopyTo(output.AsSpan(copied));
        return output;
    }

    private Task<byte[]> BlockAsync(long start, CancellationToken ct)
    {
        lock (sync)
        {
            if (cache.TryGetValue(start, out var pending)) return pending.WaitAsync(ct);
            var size = (int)Math.Min(BlockSize, Length - start);
            if (size > maxBytes - reservedBudget) throw new PreviewLimitException();
            reservedBudget += size;
            var work = FetchAndCacheAsync(start, size, SessionToken.CanBeCanceled ? SessionToken : ct); cache.Add(start, work); return work.WaitAsync(ct);
        }
    }
    private async Task<byte[]> FetchAndCacheAsync(long start, int size, CancellationToken ct)
    {
        // Yield before accessing cache bookkeeping, so even an immediately failed mock response is registered first.
        await Task.Yield(); long received = 0; var acquired = false; var success = false;
        try
        {
            await connections.WaitAsync(ct); acquired = true;
            var active = Interlocked.Increment(ref activeConnections); int observed;
            do { observed = Volatile.Read(ref peakConnections); }
            while (active > observed && Interlocked.CompareExchange(ref peakConnections, active, observed) != observed);
            var bytes = await FetchAsync(start, size, n => received += n, ct);
            MegaCrypto.Transform(bytes, start, remote.Key); success = true; return bytes;
        }
        finally
        {
            if (acquired) { Interlocked.Decrement(ref activeConnections); connections.Release(); }
            lock (sync) { reservedBudget -= size - received; if (!success) cache.Remove(start); }
        }
    }

    private async Task<byte[]> FetchAsync(long start, int length, Action<int> onRead, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var uri = new UriBuilder(current.DownloadUri) { Path = current.DownloadUri.AbsolutePath.TrimEnd('/') + $"/{start}-{start + length - 1}" }.Uri;
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if ((int)response.StatusCode == 509) throw new MegaException("MEGA 传输配额已用尽，预览已停止。", quota: true, retryAfterSeconds: QuotaTiming.FromHeaders(response.Headers));
            if ((int)response.StatusCode is 403 or 404 or 410 && attempt == 0 && refresh is not null)
            {
                var updated = await refresh(ct);
                if (updated.File.Identity != remote.Identity) throw new IOException("远端文件已变化，请重新解析链接。");
                current = updated; continue;
            }
            response.EnsureSuccessStatusCode();
            if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.PartialContent) || response.Content.Headers.ContentLength != length)
                throw new IOException("预览分块长度不正确，已停止读取。");
            if (response.Content.Headers.ContentRange is { } range && (range.From != start || range.To != start + length - 1 || range.Length != Length))
                throw new IOException("预览分块偏移不正确，已停止读取。");
            var bytes = new byte[length]; var read = 0;
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            while (read < length)
            {
                var count = await stream.ReadAsync(bytes.AsMemory(read, Math.Min(64 * 1024, length - read)), timeout.Token);
                if (count == 0) throw new EndOfStreamException("视频片段未完整接收，请重试预览。");
                Interlocked.Add(ref networkBytes, count); onRead(count); receivedBytes?.Invoke(count); read += count;
                timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                if (bandwidth is not null) await bandwidth.WaitAsync(count, ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
            }
            return bytes;
        }
    }
}

public static class MegaAccessProbe
{
    // A successful metadata lookup alone does not establish that storage-server downloads are permitted.
    public static async Task CheckAsync(HttpClient http, ResolvedFile file, Action<int>? receivedBytes, CancellationToken ct)
    {
        if (file.File.Size <= 0) throw new IOException("没有可用于检查的数据文件。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var uri = new UriBuilder(file.DownloadUri) { Path = file.DownloadUri.AbsolutePath.TrimEnd('/') + "/0-0" }.Uri;
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if ((int)response.StatusCode == 509) throw new MegaException("MEGA 配额尚未恢复。", quota: true, retryAfterSeconds: QuotaTiming.FromHeaders(response.Headers));
        response.EnsureSuccessStatusCode();
        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.PartialContent) || response.Content.Headers.ContentLength != 1)
            throw new IOException("服务端未返回可确认的下载探测结果。");
        if (response.Content.Headers.ContentRange is { } range && (range.From != 0 || range.To != 0 || range.Length != file.File.Size))
            throw new IOException("下载探测返回了错误的数据范围。");
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        var bytes = new byte[1]; await stream.ReadExactlyAsync(bytes, timeout.Token); receivedBytes?.Invoke(1);
    }
}
