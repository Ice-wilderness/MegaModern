using System.Collections.Concurrent;

namespace MegaModern.Core;

public enum BlockEventKind
{
    NetworkFailure, Truncated, Timeout, InvalidResponse, DiskFailure, Quota,
    AddressExpired, RetryStarted, Interrupted, Resumed, ResumeBoundary
}

// Sparse, bounded aggregates: no URLs, keys, file names, IPs or raw exception messages.
public sealed record BlockHistory(int Index, int NetworkFailures = 0, int Truncations = 0,
    int Timeouts = 0, int ResponseAnomalies = 0, int DiskFailures = 0, int Quotas = 0,
    int ExpiredAddresses = 0, int Retries = 0, int Interruptions = 0, int Resumes = 0,
    int ResumeBoundaries = 0, long LastSequence = 0, DateTimeOffset LastEventUtc = default,
    string LastEvent = "", long LastByteOffset = 0);

internal sealed class BlockEventJournal
{
    private readonly ConcurrentDictionary<int, BlockHistory> entries = new();
    private readonly int count;
    private readonly long size;
    private long sequence;

    public BlockEventJournal(long size, IEnumerable<BlockHistory>? saved = null)
    {
        this.size = size;
        count = (int)((size + DownloadEngine.BlockSize - 1) / DownloadEngine.BlockSize);
        foreach (var entry in saved ?? [])
        {
            if (entry.Index < 0 || entry.Index >= count) continue;
            entries[entry.Index] = entry;
            sequence = Math.Max(sequence, Math.Clamp(entry.LastSequence, 0, long.MaxValue - 1_000_000));
        }
    }

    public void Record(int index, BlockEventKind kind, long received = 0)
    {
        if (index < 0 || index >= count) return;
        var serial = Interlocked.Increment(ref sequence);
        var now = DateTimeOffset.UtcNow;
        var offset = Math.Clamp((long)index * DownloadEngine.BlockSize + Math.Max(0, received), 0, size);
        entries.AddOrUpdate(index, _ => Update(new(index)), (_, old) => Update(old));
        BlockHistory Update(BlockHistory old)
        {
            // AddOrUpdate may re-run the delegate; only the committed update counts.
            var updated = kind switch
            {
                BlockEventKind.NetworkFailure => old with { NetworkFailures = Inc(old.NetworkFailures) },
                BlockEventKind.Truncated => old with { Truncations = Inc(old.Truncations) },
                BlockEventKind.Timeout => old with { Timeouts = Inc(old.Timeouts) },
                BlockEventKind.InvalidResponse => old with { ResponseAnomalies = Inc(old.ResponseAnomalies) },
                BlockEventKind.DiskFailure => old with { DiskFailures = Inc(old.DiskFailures) },
                BlockEventKind.Quota => old with { Quotas = Inc(old.Quotas) },
                BlockEventKind.AddressExpired => old with { ExpiredAddresses = Inc(old.ExpiredAddresses) },
                BlockEventKind.RetryStarted => old with { Retries = Inc(old.Retries) },
                BlockEventKind.Interrupted => old with { Interruptions = Inc(old.Interruptions) },
                BlockEventKind.Resumed => old with { Resumes = Inc(old.Resumes) },
                _ => old with { ResumeBoundaries = Inc(old.ResumeBoundaries) }
            };
            return serial >= old.LastSequence
                ? updated with { LastSequence = serial, LastEventUtc = now, LastEvent = kind.ToString(), LastByteOffset = offset }
                : updated;
        }
    }

    public List<BlockHistory> Snapshot() => entries.Values.OrderBy(e => e.Index).ToList();

    public IEnumerable<int> RepairOrder()
    {
        var snapshot = entries.ToDictionary(p => p.Key, p => p.Value);
        return Enumerable.Range(0, count)
            .OrderByDescending(i => snapshot.TryGetValue(i, out var h) ? Tier(h) : 0)
            .ThenByDescending(i => snapshot.TryGetValue(i, out var h) ? Occurrences(h) : 0)
            .ThenByDescending(i => snapshot.TryGetValue(i, out var h) ? h.LastSequence : 0)
            .ThenBy(i => i).ToArray();
    }

    public string Reason(int index)
    {
        if (!entries.TryGetValue(index, out var h)) return "";
        if (h.ResponseAnomalies > 0) return "曾收到异常响应";
        if (h.Truncations > 0) return "曾发生断流";
        if (h.DiskFailures > 0) return "曾写盘失败";
        if (h.Timeouts > 0) return "曾连接超时";
        if (h.NetworkFailures > 0) return "曾连接失败";
        if (h.Quotas > 0) return "曾触及配额";
        if (h.ExpiredAddresses > 0) return "地址曾失效";
        if (h.Retries > 0) return $"曾重试 {h.Retries} 次";
        if (h.Interruptions > 0) return "曾中断或暂停";
        if (h.Resumes > 0) return "曾从此块续传";
        return h.ResumeBoundaries > 0 ? "邻接续传边界" : "";
    }

    private static int Tier(BlockHistory h) => h.ResponseAnomalies > 0 || h.Truncations > 0 || h.DiskFailures > 0 ? 4
        : h.NetworkFailures > 0 || h.Timeouts > 0 || h.Quotas > 0 || h.ExpiredAddresses > 0 || h.Retries > 0 ? 3
        : h.Interruptions > 0 ? 2 : h.Resumes > 0 || h.ResumeBoundaries > 0 ? 1 : 0;
    private static long Occurrences(BlockHistory h) => new[] { h.NetworkFailures, h.Truncations, h.Timeouts, h.ResponseAnomalies,
        h.DiskFailures, h.Quotas, h.ExpiredAddresses, h.Retries, h.Interruptions, h.Resumes, h.ResumeBoundaries }.Sum(v => (long)Math.Clamp(v, 0, 1_000_000));
    private static int Inc(int value) => value >= 1_000_000 ? 1_000_000 : Math.Max(0, value) + 1;
}
