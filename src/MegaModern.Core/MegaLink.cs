using System.Text.RegularExpressions;

namespace MegaModern.Core;

public sealed record MegaLink(string Handle, string Key, bool IsFolder = false, string? SelectedNode = null, bool SelectedIsFolder = false)
{
    public string Canonical => $"https://mega.nz/{(IsFolder ? "folder" : "file")}/{Handle}#{Key}" +
        (SelectedNode is null ? "" : $"/{(SelectedIsFolder ? "folder" : "file")}/{SelectedNode}");

    public static MegaLink Parse(string input)
    {
        if (!Uri.TryCreate(input.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !new[] { "mega.nz", "mega.co.nz", "www.mega.nz", "www.mega.co.nz" }.Contains(uri.Host.ToLowerInvariant()))
            throw new FormatException("请输入完整的 MEGA HTTPS 分享链接，包含 # 后的解密密钥。");
        var text = (uri.AbsolutePath == "/" ? "/" : uri.AbsolutePath.TrimEnd('/')) + uri.Fragment;
        var modern = Regex.Match(text, @"^/(file|folder)/([A-Za-z0-9_-]{8})#([A-Za-z0-9_-]+)(?:/(file|folder)/([A-Za-z0-9_-]{8}))?$", RegexOptions.CultureInvariant);
        MegaLink link;
        if (modern.Success)
            link = new(modern.Groups[2].Value, modern.Groups[3].Value, modern.Groups[1].Value == "folder",
                modern.Groups[5].Success ? modern.Groups[5].Value : null, modern.Groups[4].Value == "folder");
        else
        {
            var legacy = Regex.Match(text, @"^/#(F)?!([A-Za-z0-9_-]{8})!([A-Za-z0-9_-]+)$", RegexOptions.CultureInvariant);
            if (!legacy.Success) throw new FormatException("链接不完整或格式暂不支持。请复制完整的文件或文件夹分享链接。");
            link = new(legacy.Groups[2].Value, legacy.Groups[3].Value, legacy.Groups[1].Success);
        }
        if (MegaCrypto.Decode(link.Key).Length != (link.IsFolder ? 16 : 32) || (!link.IsFolder && link.SelectedNode is not null))
            throw new FormatException("分享链接的解密密钥长度不正确。");
        return link;
    }

    public static IReadOnlyList<MegaLink> Extract(string text)
        => ExtractCandidates(text).Select(Parse).DistinctBy(link => link.Canonical).ToArray();

    public static IReadOnlyList<string> ExtractCandidates(string text)
    {
        var tokens = Regex.Matches(text, @"https://(?:www\.)?mega\.(?:co\.nz|nz)/[^\s<>""，。；]+", RegexOptions.IgnoreCase);
        if (tokens.Count == 0) throw new FormatException("没有找到 MEGA 分享链接。");
        return tokens.Select(match => match.Value).ToArray();
    }
}

public sealed record RemoteFile(string Handle, string Key, string Name, long Size, string? FolderHandle = null, string? RelativeDirectory = null)
{
    public string Identity => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes($"{FolderHandle}/{Handle}/{Key}/{Size}")));
}

public sealed record ResolvedFile(RemoteFile File, Uri DownloadUri);

public sealed class MegaException(string message, bool retryable = false, bool quota = false, bool expired = false, bool invalidResponse = false,
    int? retryAfterSeconds = null) : Exception(message)
{
    public bool Retryable { get; } = retryable;
    public bool Quota { get; } = quota;
    public bool Expired { get; } = expired;
    public bool InvalidResponse { get; } = invalidResponse;
    public int? RetryAfterSeconds { get; } = QuotaTiming.ValidSeconds(retryAfterSeconds);
}
