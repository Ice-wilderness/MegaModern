using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace MegaModern.Core;

public static class MegaCrypto
{
    public static byte[] Decode(string value)
    {
        try
        {
            var s = value.Replace('-', '+').Replace('_', '/');
            return Convert.FromBase64String(s.PadRight((s.Length + 3) / 4 * 4, '='));
        }
        catch (FormatException) { throw new FormatException("分享密钥或服务器数据不是有效的 Base64。"); }
    }

    public static string Encode(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FileKey(string key)
    {
        var full = Decode(key);
        if (full.Length != 32) throw new FormatException("文件密钥必须为 32 字节。");
        var result = new byte[16];
        for (var i = 0; i < 16; i++) result[i] = (byte)(full[i] ^ full[i + 16]);
        return result;
    }

    public static string DecryptName(string attributes, byte[] key)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        var bytes = Decode(attributes);
        if (bytes.Length == 0 || bytes.Length % 16 != 0) throw new CryptographicException("文件属性长度不正确。");
        var plain = aes.DecryptCbc(bytes, new byte[16], PaddingMode.None);
        if (!plain.AsSpan().StartsWith("MEGA"u8)) throw new CryptographicException("解密失败，请检查分享链接中的密钥。");
        var json = Encoding.UTF8.GetString(plain.AsSpan(4)).TrimEnd('\0');
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("n").GetString() ?? throw new FormatException("文件缺少名称。");
    }

    // MEGA: first 64 bits are the nonce; last 64 bits are a big-endian AES block index.
    public static void Transform(Span<byte> bytes, long offset, string fullKey)
    {
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        var full = Decode(fullKey);
        using var aes = Aes.Create();
        aes.Key = FileKey(fullKey);
        // Bulk ECB avoids an allocation and managed/native transition for each AES block.
        var skip = (int)(offset % 16);
        var count = (bytes.Length + skip + 15) / 16;
        var counters = new byte[count * 16];
        var first = (ulong)(offset / 16);
        for (var i = 0; i < count; i++)
        {
            full.AsSpan(16, 8).CopyTo(counters.AsSpan(i * 16, 8));
            BinaryPrimitives.WriteUInt64BigEndian(counters.AsSpan(i * 16 + 8, 8), first + (ulong)i);
        }
        aes.EncryptEcb(counters, counters, PaddingMode.None);
        for (var i = 0; i < bytes.Length; i++) bytes[i] ^= counters[i + skip];
    }

    public static async Task<bool> VerifyFileAsync(string path, string fullKey, IProgress<double>? progress, CancellationToken ct)
    {
        var full = Decode(fullKey);
        var actual = await ComputeMetaMacAsync(path, FileKey(fullKey), full.AsMemory(16, 8), progress, ct);
        return CryptographicOperations.FixedTimeEquals(actual, full.AsSpan(24, 8));
    }

    public static async Task<byte[]> ComputeMetaMacAsync(string path, byte[] key, ReadOnlyMemory<byte> nonce,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var snapshot = await FileMacSnapshot.CreateAsync(file.SafeFileHandle, file.Length, key, nonce.ToArray(), progress, ct);
        return snapshot.MetaMac();
    }
}

// Per-protocol-chunk MACs are local calculation intermediates, NOT server-authenticated chunk hashes.
// Retaining them allows a repaired range to update the final MAC without re-reading the whole file.
internal sealed class FileMacSnapshot(byte[] key, byte[] nonce)
{
    private sealed record Chunk(long Start, int Size, byte[] Mac);
    private readonly List<Chunk> chunks = [];

    public static async Task<FileMacSnapshot> CreateAsync(SafeFileHandle file, long length, byte[] key, byte[] nonce,
        IProgress<double>? progress, CancellationToken ct)
    {
        var snapshot = new FileMacSnapshot(key, nonce);
        var buffer = new byte[1024 * 1024];
        using var aes = CreateAes(key);
        using var encrypt = aes.CreateEncryptor();
        long position = 0;
        var chunkNumber = 1;
        while (position < length)
        {
            ct.ThrowIfCancellationRequested();
            var size = (int)Math.Min(Math.Min(chunkNumber, 8) * 128L * 1024, length - position);
            snapshot.chunks.Add(new(position, size, await ChunkMacAsync(file, position, size, buffer, nonce, encrypt, ct)));
            position += size;
            chunkNumber = Math.Min(chunkNumber + 1, 8);
            progress?.Report(position * 100d / length);
        }
        return snapshot;
    }

    public async Task RecheckRangeAsync(SafeFileHandle file, long start, long size, CancellationToken ct)
    {
        var buffer = new byte[1024 * 1024];
        using var aes = CreateAes(key);
        using var encrypt = aes.CreateEncryptor();
        for (var i = 0; i < chunks.Count; i++)
        {
            var chunk = chunks[i];
            if (chunk.Start >= start + size) break;
            if (chunk.Start + chunk.Size <= start) continue;
            chunks[i] = chunk with { Mac = await ChunkMacAsync(file, chunk.Start, chunk.Size, buffer, nonce, encrypt, ct) };
        }
    }

    public byte[] MetaMac()
    {
        using var aes = CreateAes(key);
        using var encrypt = aes.CreateEncryptor();
        var condensed = new byte[16];
        foreach (var chunk in chunks)
        {
            for (var j = 0; j < 16; j++) condensed[j] ^= chunk.Mac[j];
            encrypt.TransformBlock(condensed, 0, 16, condensed, 0);
        }
        var result = new byte[8];
        for (var i = 0; i < 4; i++)
        {
            result[i] = (byte)(condensed[i] ^ condensed[i + 4]);
            result[i + 4] = (byte)(condensed[i + 8] ^ condensed[i + 12]);
        }
        return result;
    }

    public bool Matches(string fullKey) => CryptographicOperations.FixedTimeEquals(MetaMac(), MegaCrypto.Decode(fullKey).AsSpan(24, 8));

    private static Aes CreateAes(byte[] key)
    {
        var aes = Aes.Create(); aes.Key = key; aes.Mode = CipherMode.ECB; aes.Padding = PaddingMode.None; return aes;
    }

    private static async Task<byte[]> ChunkMacAsync(SafeFileHandle file, long start, int size, byte[] buffer,
        byte[] nonce, ICryptoTransform encrypt, CancellationToken ct)
    {
        Array.Clear(buffer);
        await ReadExactlyAtAsync(file, buffer.AsMemory(0, size), start, ct);
        var mac = new byte[16]; nonce.CopyTo(mac, 0); nonce.CopyTo(mac, 8);
        for (var offset = 0; offset < size; offset += 16)
        {
            for (var j = 0; j < 16; j++) mac[j] ^= buffer[offset + j];
            encrypt.TransformBlock(mac, 0, 16, mac, 0);
        }
        return mac;
    }

    internal static async Task ReadExactlyAtAsync(SafeFileHandle file, Memory<byte> buffer, long start, CancellationToken ct)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var count = await RandomAccess.ReadAsync(file, buffer[read..], start + read, ct);
            if (count == 0) throw new EndOfStreamException("本地文件长度不足，无法完成完整性检查。");
            read += count;
        }
    }
}
