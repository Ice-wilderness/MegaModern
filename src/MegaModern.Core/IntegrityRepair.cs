using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Diagnostics;

namespace MegaModern.Core;

public sealed record RepairBackup(int Index, string Sha256, string? ReceiptSha256 = null);
public sealed record RepairCheckpoint(int NextBlock = 0, bool Exhausted = false,
    List<RepairBackup>? Backups = null, List<int>? CheckedBlocks = null, int RepairedBlocks = 0, int PriorityPlanVersion = 0)
{
    internal RepairCheckpoint ForgetBlock(int index)
    {
        var checkedBlocks = (CheckedBlocks ?? []).ToHashSet();
        if (PriorityPlanVersion == 0) for (var i = 0; i < NextBlock; i++) checkedBlocks.Add(i);
        checkedBlocks.Remove(index);
        return this with { NextBlock = 0, CheckedBlocks = checkedBlocks.Order().ToList(), PriorityPlanVersion = 1 };
    }
}

internal static class IntegrityRepair
{
    public static async Task VerifyAsync(FileStream file, string part, RemoteFile remote,
        ConcurrentDictionary<int, string> receipts, RepairCheckpoint? checkpoint,
        Func<int, Action<long>, CancellationToken, Task<byte[]>> fetch,
        Func<RepairCheckpoint?, Task> save, IProgress<DownloadProgress>? progress, CancellationToken ct, BlockEventJournal? journal = null)
    {
        var count = (int)((remote.Size + DownloadEngine.BlockSize - 1) / DownloadEngine.BlockSize);
        journal ??= new(remote.Size);
        var fullKey = MegaCrypto.Decode(remote.Key);
        var key = MegaCrypto.FileKey(remote.Key);
        var nonce = fullKey.AsSpan(16, 8).ToArray();
        progress?.Report(new(remote.Size, remote.Size, "校验中"));
        var initial = new InlineProgress<double>(p => progress?.Report(new(remote.Size, remote.Size, "校验中", p)));
        var snapshot = await FileMacSnapshot.CreateAsync(file.SafeFileHandle, remote.Size, key, nonce, initial, ct);
        if (snapshot.Matches(remote.Key)) return;

        var state = checkpoint ?? new();
        var backups = (state.Backups ?? []).ToDictionary(b => b.Index);
        var checkedBlocks = (state.CheckedBlocks ?? []).ToHashSet();
        if (state.NextBlock < 0 || state.NextBlock > count || backups.Keys.Concat(checkedBlocks).Any(i => i < 0 || i >= count))
            throw new IOException("修复进度记录无效，已保留未完成数据。");
        if (state.Exhausted)
        {
            if (backups.Count != 0) throw new IOException("上次修复的原始数据尚未恢复，请保留未完成文件并检查磁盘。");
            state = new(); checkedBlocks.Clear();
        }
        else if (state.PriorityPlanVersion == 0)
        {
            // v0.2 used a sequential file-index cursor. New plans use explicit checked indices.
            for (var index = 0; index < state.NextBlock; index++) checkedBlocks.Add(index);
        }
        long transferred = 0;
        const int next = 0;
        var repaired = state.RepairedBlocks;
        var reports = Stopwatch.StartNew();
        long lastReport = -160;
        var buffer = new byte[DownloadEngine.BlockSize];
        int BlockLength(int index) => (int)Math.Min(DownloadEngine.BlockSize, remote.Size - (long)index * DownloadEngine.BlockSize);
        Task Persist(bool exhausted = false) => save(new(next, exhausted, backups.Values.OrderBy(b => b.Index).ToList(), checkedBlocks.Order().ToList(), repaired, PriorityPlanVersion: 1));
        void Report(string detail, double percentage, bool force = true)
        {
            var now = reports.ElapsedMilliseconds;
            if (!force && now - lastReport < 160) return;
            lastReport = now;
            progress?.Report(new(remote.Size, remote.Size, "修复中", percentage, transferred, detail));
        }

        async Task<bool> ReplaceAsync(int index, byte[] replacement, byte[] original)
        {
            // Keep the pre-repair bytes until the final file is authenticated. A differing server
            // response alone does NOT prove which copy is correct.
            if (!backups.ContainsKey(index))
            {
                await AtomicFile.WriteBytesAsync(BackupPath(part, index), original, ct);
                backups[index] = new(index, Hash(original), receipts.TryGetValue(index, out var oldReceipt) ? oldReceipt : null);
            }
            receipts.TryRemove(index, out _);
            await Persist(); // Receipt is invalid before an in-place write, including after a crash.
            await RandomAccess.WriteAsync(file.SafeFileHandle, replacement, (long)index * DownloadEngine.BlockSize, ct);
            RandomAccess.FlushToDisk(file.SafeFileHandle);
            receipts[index] = Hash(replacement);
            await snapshot.RecheckRangeAsync(file.SafeFileHandle, (long)index * DownloadEngine.BlockSize, replacement.Length, ct);
            repaired++;
            return snapshot.Matches(remote.Key);
        }

        async Task<byte[]> FetchAsync(int index, string detail)
        {
            var before = transferred;
            var bytes = await fetch(index, n => { transferred = before + n; Report(detail, checkedBlocks.Count * 100d / Math.Max(1, count), force: false); }, ct);
            transferred = before + bytes.Length;
            return bytes;
        }

        async Task<bool> ConfirmAsync()
        {
            // A fresh full disk check, not only an incrementally updated intermediate MAC.
            Report("已替换差异数据，正在进行最终完整性复核", 100);
            var final = await FileMacSnapshot.CreateAsync(file.SafeFileHandle, remote.Size, key, nonce, null, ct);
            return final.Matches(remote.Key);
        }

        await Persist();
        Report("完整性校验未通过，正在定位本地变化的分块", 0);
        var localChanges = new HashSet<int>();
        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var length = BlockLength(i);
            await FileMacSnapshot.ReadExactlyAtAsync(file.SafeFileHandle, buffer.AsMemory(0, length), (long)i * DownloadEngine.BlockSize, ct);
            if (!receipts.TryGetValue(i, out var expected) || Hash(buffer.AsSpan(0, length)) != expected) localChanges.Add(i);
        }

        foreach (var index in journal.RepairOrder().Where(localChanges.Contains))
        {
            var length = BlockLength(index);
            await FileMacSnapshot.ReadExactlyAtAsync(file.SafeFileHandle, buffer.AsMemory(0, length), (long)index * DownloadEngine.BlockSize, ct);
            var original = buffer.AsSpan(0, length).ToArray();
            var bytes = await FetchAsync(index, $"正在补下载已定位的分块 {index + 1}/{count}");
            checkedBlocks.Add(index);
            var matches = await ReplaceAsync(index, bytes, original);
            await Persist();
            if (matches && await ConfirmAsync()) return;
        }

        // The API exposes a final, condensed MAC rather than independently authenticated range
        // hashes. Without a local mismatch we must compare remote ranges; worst case: all ranges.
        foreach (var index in journal.RepairOrder())
        {
            ct.ThrowIfCancellationRequested();
            if (checkedBlocks.Contains(index)) continue;
            var reason = journal.Reason(index);
            var detail = reason.Length == 0 ? $"正在复核分块 {index + 1}/{count}，已替换 {repaired} 个差异块"
                : $"优先复核分块 {index + 1}/{count}（{reason}），已替换 {repaired} 个差异块";
            Report(detail, checkedBlocks.Count * 100d / Math.Max(1, count));
            var bytes = await FetchAsync(index, detail);
            var length = BlockLength(index);
            await FileMacSnapshot.ReadExactlyAtAsync(file.SafeFileHandle, buffer.AsMemory(0, length), (long)index * DownloadEngine.BlockSize, ct);
            var different = !bytes.AsSpan().SequenceEqual(buffer.AsSpan(0, length));
            var matches = different && await ReplaceAsync(index, bytes, buffer.AsSpan(0, length).ToArray());
            checkedBlocks.Add(index);
            await Persist();
            if (matches && await ConfirmAsync()) return;
        }

        // One automatic comparison pass per attempt. Retain progress and roll back unproven
        // replacements, rather than silently discarding all blocks or looping indefinitely.
        Report("本轮修复未通过校验，正在保留修复前的数据", 100);
        foreach (var backup in backups.Values.OrderBy(b => b.Index).ToArray())
        {
            ct.ThrowIfCancellationRequested();
            var original = await File.ReadAllBytesAsync(BackupPath(part, backup.Index), ct);
            if (original.Length != BlockLength(backup.Index) || Hash(original) != backup.Sha256)
                throw new IOException("修复备份校验失败，已保留全部未完成数据，请检查磁盘。");
            receipts.TryRemove(backup.Index, out _); await Persist();
            await RandomAccess.WriteAsync(file.SafeFileHandle, original, (long)backup.Index * DownloadEngine.BlockSize, ct);
            RandomAccess.FlushToDisk(file.SafeFileHandle);
            if (backup.ReceiptSha256 is not null) receipts[backup.Index] = backup.ReceiptSha256;
            backups.Remove(backup.Index);
            await Persist();
            File.Delete(BackupPath(part, backup.Index));
        }
        checkedBlocks.Clear(); repaired = 0;
        await Persist(exhausted: true);
        throw new CryptographicException("自动分块修复仍未通过完整性校验，已保留修复前的数据与下载进度。请检查网络后重试；不会自动清空整文件。");
    }

    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string BackupPath(string part, int index) => part + $".repair-{index:D10}.bak";

    internal static void CleanupBackups(string part)
    {
        var directory = Path.GetDirectoryName(part)!;
        var prefix = Path.GetFileName(part) + ".repair-";
        foreach (var path in Directory.EnumerateFiles(directory, prefix + "*.bak"))
        {
            var name = Path.GetFileName(path);
            var number = name.AsSpan(prefix.Length, name.Length - prefix.Length - 4);
            if (number.Length == 10 && int.TryParse(number, out var index) && index >= 0) File.Delete(path);
        }
    }
}
