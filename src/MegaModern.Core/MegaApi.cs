using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace MegaModern.Core;

public interface IMegaApi
{
    Task<IReadOnlyList<RemoteFile>> ExpandAsync(MegaLink link, CancellationToken ct);
    Task<ResolvedFile> ResolveAsync(RemoteFile file, CancellationToken ct);
    Task<QuotaEstimate> EstimateQuotaAsync(IReadOnlyList<QuotaSelection> files, CancellationToken ct)
        => Task.FromResult(new QuotaEstimate(QuotaState.Unknown, DateTimeOffset.UtcNow, "当前接口未提供配额预估。"));
}

public sealed class MegaApi(HttpClient http, string? applicationKey = null) : IMegaApi
{
    private long sequence = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private async Task<JsonElement> RequestAsync(object command, string? folder, CancellationToken ct, bool numericResult = false)
    {
        var url = $"https://g.api.mega.co.nz/cs?id={Interlocked.Increment(ref sequence)}" +
            (folder is null ? "" : "&n=" + Uri.EscapeDataString(folder)) +
            (string.IsNullOrWhiteSpace(applicationKey) ? "" : "&ak=" + Uri.EscapeDataString(applicationKey));
        for (var attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                using var response = await http.PostAsJsonAsync(url, new[] { command }, timeout.Token);
                if ((int)response.StatusCode == 509) throw new MegaException("MEGA 传输配额已用尽。", quota: true, retryAfterSeconds: QuotaTiming.FromHeaders(response.Headers));
                if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
                    throw new MegaException("MEGA 暂时繁忙，请稍后重试。", retryable: true);
                response.EnsureSuccessStatusCode();
                await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
                using var limited = new LimitedReadStream(body, 32 * 1024 * 1024);
                using var doc = await JsonDocument.ParseAsync(limited, cancellationToken: timeout.Token);
                var element = doc.RootElement;
                if (element.ValueKind == JsonValueKind.Array && element.GetArrayLength() > 0) element = element[0];
                if (element.ValueKind == JsonValueKind.Number)
                {
                    if (numericResult) return element.Clone();
                    ThrowApiError(element.GetInt32());
                }
                if (element.ValueKind != JsonValueKind.Object) throw new MegaException("MEGA 返回了无法识别的数据。");
                if (element.TryGetProperty("e", out var error) && error.GetInt32() < 0)
                    ThrowApiError(error.GetInt32(), element.TryGetProperty("tl", out var tl) && tl.TryGetInt32(out var seconds) ? seconds : null);
                return element.Clone();
            }
            catch (MegaException e) when (e.Retryable && attempt < 3)
            { await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), ct); }
            catch (HttpRequestException) when (attempt < 3)
            { await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), ct); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && attempt < 3)
            { await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), ct); }
        }
    }

    private static void ThrowApiError(int code, int? seconds = null) => throw code switch
    {
        -17 => new MegaException("MEGA 传输配额已用尽。请稍后重试，或检查你的 MEGA 套餐。", quota: true, retryAfterSeconds: seconds),
        -9 => new MegaException("文件不存在，可能已被删除或分享已失效。"),
        -11 => new MegaException("没有访问权限，请检查分享链接是否仍然有效。"),
        -14 => new MegaException("解密密钥不正确，请重新复制完整链接。"),
        -16 => new MegaException("文件或分享已被 MEGA 屏蔽。"),
        -3 or -4 or -18 => new MegaException("MEGA 暂时繁忙或资源暂不可用。", retryable: true),
        _ => new MegaException($"MEGA 返回错误代码 {code}，请检查链接或稍后重试。")
    };

    public async Task<QuotaEstimate> EstimateQuotaAsync(IReadOnlyList<QuotaSelection> files, CancellationToken ct)
    {
        var selections = files.DistinctBy(x => x.File.Identity).ToArray();
        if (selections.Length == 0) return new(QuotaState.Unknown, DateTimeOffset.UtcNow, "添加文件后可查询配额预估。");
        // Folder nodes require their own public-folder context. Do not claim independent groups describe a combined queue.
        if (selections.Select(x => x.File.FolderHandle).Distinct().Count() != 1)
            return new(QuotaState.Unknown, DateTimeOffset.UtcNow, "队列包含不同分享上下文，无法可靠预估合计配额。");
        var folder = selections[0].File.FolderHandle;
        var command = new Dictionary<string, object> { ["a"] = "qbq", [folder is null ? "p" : "n"] = selections.Select(x => x.File.Handle).ToArray() };
        var transferred = selections.Sum(x => Math.Clamp(x.Transferred, 0, x.File.Size));
        if (transferred > 0) command["s"] = -transferred;
        var result = await RequestAsync(command, folder, ct, numericResult: true);
        var code = result.ValueKind == JsonValueKind.Number && result.TryGetInt32(out var number) ? number : int.MinValue;
        var state = code switch { 0 => QuotaState.Sufficient, 1 or 2 => QuotaState.Low, 3 => QuotaState.Insufficient, _ => QuotaState.Unknown };
        return new(state, DateTimeOffset.UtcNow, state switch
        {
            QuotaState.Sufficient => "服务端预计配额足以完成所选文件，并非固定剩余 GB。",
            QuotaState.Low => "服务端预计下载后配额将接近用尽。",
            QuotaState.Insufficient => "服务端预计配额不足以完成全部文件，仍可能允许部分下载。",
            _ => "服务端未提供可识别的配额预估，剩余流量未知。"
        });
    }

    public async Task<IReadOnlyList<RemoteFile>> ExpandAsync(MegaLink link, CancellationToken ct)
    {
        if (!link.IsFolder)
        {
            var file = new RemoteFile(link.Handle, link.Key, "", 0);
            return [(await ResolveAsync(file, ct)).File];
        }
        var result = await RequestAsync(new { a = "f", c = 1, r = 1, ca = 1 }, link.Handle, ct);
        if (!result.TryGetProperty("f", out var files) || files.ValueKind != JsonValueKind.Array)
            throw new MegaException("文件夹数据不完整。");
        var nodes = new Dictionary<string, FolderNode>();
        var sharedKey = MegaCrypto.Decode(link.Key);
        foreach (var item in files.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            if (nodes.Count >= 10000) throw new MegaException("这个文件夹超过 10,000 项，请分享较小的子文件夹。");
            var type = item.GetProperty("t").GetInt32();
            if (type is not (0 or 1)) continue;
            var handle = item.GetProperty("h").GetString()!;
            var encryptedKeys = item.GetProperty("k").GetString()!;
            string? name = null;
            byte[]? key = null;
            foreach (var entry in encryptedKeys.Split('/'))
            {
                var encrypted = entry.Contains(':') ? entry[(entry.IndexOf(':') + 1)..] : entry;
                try
                {
                    using var aes = Aes.Create();
                    aes.Key = sharedKey;
                    key = aes.DecryptEcb(MegaCrypto.Decode(encrypted), PaddingMode.None);
                    if (key.Length != (type == 0 ? 32 : 16)) continue;
                    name = MegaCrypto.DecryptName(item.GetProperty("a").GetString()!, type == 0 ? MegaCrypto.FileKey(MegaCrypto.Encode(key)) : key);
                    break;
                }
                catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException) { key = null; }
            }
            if (name is null || key is null) throw new MegaException("文件夹中有节点无法解密，已停止导入。请检查链接或单独分享该文件。");
            var parent = item.TryGetProperty("p", out var p) ? p.GetString() : null;
            var size = type == 0 ? item.GetProperty("s").GetInt64() : 0;
            if (size < 0) throw new MegaException("文件大小不正确。");
            nodes.Add(handle, new(handle, parent, name, MegaCrypto.Encode(key), type == 1, size));
        }
        if (link.SelectedNode is not null && !nodes.ContainsKey(link.SelectedNode))
            throw new MegaException("链接中指定的文件或子文件夹已不存在。");
        var output = new List<RemoteFile>();
        foreach (var node in nodes.Values.Where(n => !n.IsFolder))
        {
            var ancestry = new List<FolderNode>();
            var visited = new HashSet<string> { node.Handle };
            var parent = node.Parent;
            while (parent is not null && nodes.TryGetValue(parent, out var ancestor))
            {
                if (!visited.Add(parent)) throw new MegaException("文件夹结构存在循环，无法导入。");
                ancestry.Add(ancestor);
                parent = ancestor.Parent;
            }
            if (link.SelectedNode is not null && node.Handle != link.SelectedNode &&
                !(link.SelectedIsFolder && ancestry.Any(n => n.Handle == link.SelectedNode))) continue;
            ancestry.Reverse();
            var directory = string.Join(Path.DirectorySeparatorChar, ancestry.Select(n => SafePaths.FileName(n.Name)));
            output.Add(new(node.Handle, node.Key, node.Name, node.Size, link.Handle, directory));
        }
        if (output.Count == 0) throw new MegaException("这个分享中没有可下载的文件。");
        return output;
    }

    public async Task<ResolvedFile> ResolveAsync(RemoteFile file, CancellationToken ct)
    {
        object command = file.FolderHandle is null
            ? new { a = "g", g = 1, ssl = 2, p = file.Handle }
            : new { a = "g", g = 1, ssl = 2, n = file.Handle };
        var result = await RequestAsync(command, file.FolderHandle, ct);
        var name = MegaCrypto.DecryptName(result.GetProperty("at").GetString()!, MegaCrypto.FileKey(file.Key));
        var size = result.GetProperty("s").GetInt64();
        if (size < 0) throw new MegaException("文件大小不正确。");
        var url = result.GetProperty("g");
        if (url.ValueKind != JsonValueKind.String)
            throw new MegaException("该文件的下载地址格式暂不支持，请使用 MEGA 官方客户端。");
        if (!Uri.TryCreate(url.GetString(), UriKind.Absolute, out var uri) || uri.Scheme != "https" || !string.IsNullOrEmpty(uri.UserInfo))
            throw new MegaException("服务器未提供安全的 HTTPS 下载地址。");
        return new(file with { Name = name, Size = size }, uri);
    }

    private sealed record FolderNode(string Handle, string? Parent, string Name, string Key, bool IsFolder, long Size);
}

internal sealed class LimitedReadStream(Stream inner, long limit) : Stream
{
    private long count;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => count; set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int length)
    {
        var n = inner.Read(buffer, offset, length); Check(n); return n;
    }
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var n = await inner.ReadAsync(buffer, cancellationToken); Check(n); return n;
    }
    private void Check(int n) { count += n; if (count > limit) throw new IOException("服务器响应超过安全大小限制。"); }
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
