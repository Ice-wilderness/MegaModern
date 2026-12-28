using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MegaModern.Core;

public readonly record struct SemanticVersion(int Major, int Minor, int Patch, string? PreRelease = null) : IComparable<SemanticVersion>
{
    public string TagName => "v" + ToString();

    public override string ToString() => string.IsNullOrWhiteSpace(PreRelease)
        ? $"{Major}.{Minor}.{Patch}"
        : $"{Major}.{Minor}.{Patch}-{PreRelease}";

    public static SemanticVersion Parse(string text)
        => TryParse(text, out var version) ? version : throw new FormatException($"无法解析版本号：{text}");

    public static bool TryParse(string? text, out SemanticVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim();
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
        var plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];
        string? pre = null;
        var dash = s.IndexOf('-');
        if (dash >= 0)
        {
            pre = s[(dash + 1)..].Trim();
            if (pre.Length == 0) return false;
            s = s[..dash];
        }
        var parts = s.Split('.');
        if (parts.Length is < 2 or > 4) return false;
        if (!int.TryParse(parts[0], out var major) || major < 0) return false;
        if (!int.TryParse(parts[1], out var minor) || minor < 0) return false;
        var patch = 0;
        if (parts.Length >= 3 && (!int.TryParse(parts[2], out patch) || patch < 0)) return false;
        if (parts.Length == 4 && (!int.TryParse(parts[3], out var rev) || rev < 0)) return false;
        version = new SemanticVersion(major, minor, patch, pre);
        return true;
    }

    public static SemanticVersion FromAssembly(Assembly? assembly = null)
    {
        var asm = assembly ?? Assembly.GetEntryAssembly() ?? typeof(SemanticVersion).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (TryParse(info, out var parsed)) return parsed;
        var ver = asm.GetName().Version;
        return ver is not null ? new SemanticVersion(Math.Max(0, ver.Major), Math.Max(0, ver.Minor), Math.Max(0, ver.Build)) : new SemanticVersion(0, 0, 0);
    }

    public int CompareTo(SemanticVersion other)
    {
        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;
        c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;

        var leftPre = string.IsNullOrWhiteSpace(PreRelease);
        var rightPre = string.IsNullOrWhiteSpace(other.PreRelease);
        if (leftPre && rightPre) return 0;
        if (leftPre) return 1;
        if (rightPre) return -1;

        var leftIds = PreRelease!.Split('.');
        var rightIds = other.PreRelease!.Split('.');
        var len = Math.Min(leftIds.Length, rightIds.Length);
        for (var i = 0; i < len; i++)
        {
            var leftNum = int.TryParse(leftIds[i], out var ln);
            var rightNum = int.TryParse(rightIds[i], out var rn);
            if (leftNum && rightNum) c = ln.CompareTo(rn);
            else if (leftNum) c = -1;
            else if (rightNum) c = 1;
            else c = StringComparer.OrdinalIgnoreCase.Compare(leftIds[i], rightIds[i]);
            if (c != 0) return c;
        }
        return leftIds.Length.CompareTo(rightIds.Length);
    }

    public static bool operator >(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) > 0;
    public static bool operator <(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) < 0;
    public static bool operator >=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) >= 0;
    public static bool operator <=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) <= 0;
}

public sealed record ReleaseInfo(
    SemanticVersion Version,
    string TagName,
    string Name,
    string ReleaseNotes,
    Uri HtmlUrl,
    Uri DownloadUrl,
    Uri? Sha256Url,
    long AssetSize,
    DateTimeOffset? PublishedAt);

public sealed record UpdateCheckResult(SemanticVersion CurrentVersion, ReleaseInfo? LatestRelease)
{
    public bool HasUpdate => LatestRelease is not null && LatestRelease.Version > CurrentVersion;
}

public sealed record UpdateDownloadProgress(string Phase, long ReceivedBytes, long TotalBytes)
{
    public double Percent => TotalBytes > 0 ? Math.Clamp(ReceivedBytes * 100.0 / TotalBytes, 0, 100) : 0;
}

public sealed record StagedUpdate(
    ReleaseInfo Release,
    string StagingRoot,
    string ExtractedDirectory,
    string ArchivePath,
    string ArchiveSha256);

public sealed record UpdateLaunchPlan(
    string PowerShellPath,
    string ScriptPath,
    string LogPath,
    IReadOnlyList<string> Arguments);

public interface IUpdateService
{
    Task<UpdateCheckResult> CheckForUpdateAsync(SemanticVersion currentVersion, CancellationToken ct = default);
    Task<StagedUpdate> DownloadAndStageAsync(ReleaseInfo release, string updatesRoot, IProgress<UpdateDownloadProgress>? progress, CancellationToken ct = default);
    UpdateLaunchPlan PrepareInstall(StagedUpdate staged, string targetDirectory, SemanticVersion currentVersion, int currentProcessId, string exeName = "MegaModern.exe", bool noRelaunch = false);
}

public sealed class GitHubUpdateService : IUpdateService
{
    public static readonly Uri DefaultLatestReleaseApiUri = new("https://api.github.com/repos/Ice-wilderness/MegaModern/releases/latest");
    public static readonly Uri DefaultReleasesPageUri = new("https://github.com/Ice-wilderness/MegaModern/releases");

    private readonly HttpClient http;
    private readonly Uri latestReleaseApiUri;
    private readonly bool allowLoopbackHttp;

    public GitHubUpdateService(HttpClient http, Uri? latestReleaseApiUri = null, bool allowLoopbackHttp = false)
    {
        this.http = http;
        this.latestReleaseApiUri = latestReleaseApiUri ?? DefaultLatestReleaseApiUri;
        this.allowLoopbackHttp = allowLoopbackHttp;
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(SemanticVersion currentVersion, CancellationToken ct = default)
    {
        ValidateUri(latestReleaseApiUri, allowLoopbackHttp);
        using var request = new HttpRequestMessage(HttpMethod.Get, latestReleaseApiUri);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("MegaModern", currentVersion.ToString()));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return new UpdateCheckResult(currentVersion, null);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            throw new IOException("GitHub 接口请求次数受限，请稍后重试或前往 Releases 页面查看。");
        if (!response.IsSuccessStatusCode)
            throw new IOException($"检查更新失败（HTTP {(int)response.StatusCode}）。");

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new IOException("更新服务返回了无法识别的数据格式。");

        if (GetBool(root, "draft") || GetBool(root, "prerelease"))
            return new UpdateCheckResult(currentVersion, null);

        var tagName = GetString(root, "tag_name");
        if (!SemanticVersion.TryParse(tagName, out var latestVersion))
            throw new IOException($"无法识别发布版本号：{tagName}");

        var htmlUrlText = GetString(root, "html_url");
        var htmlUrl = Uri.TryCreate(htmlUrlText, UriKind.Absolute, out var parsedHtml) ? parsedHtml : DefaultReleasesPageUri;
        ValidateUri(htmlUrl, allowLoopbackHttp);

        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return new UpdateCheckResult(currentVersion, null);

        string? zipName = null;
        Uri? zipUrl = null;
        long zipSize = 0;
        var shaCandidates = new Dictionary<string, Uri>(StringComparer.OrdinalIgnoreCase);

        foreach (var asset in assets.EnumerateArray())
        {
            var assetName = GetString(asset, "name");
            var urlText = GetString(asset, "browser_download_url");
            if (string.IsNullOrWhiteSpace(assetName) || !Uri.TryCreate(urlText, UriKind.Absolute, out var assetUri))
                continue;
            if (!IsAllowedUri(assetUri, allowLoopbackHttp))
                continue;

            if (assetName.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
            {
                shaCandidates[assetName] = assetUri;
                continue;
            }

            if (assetName.EndsWith("-win-x64.zip", StringComparison.OrdinalIgnoreCase))
            {
                var preferred = assetName.StartsWith("MegaModern-", StringComparison.OrdinalIgnoreCase);
                if (zipUrl is null || preferred)
                {
                    zipName = assetName;
                    zipUrl = assetUri;
                    zipSize = asset.TryGetProperty("size", out var sizeEl) && sizeEl.TryGetInt64(out var s) ? Math.Max(0, s) : 0;
                }
            }
        }

        if (zipUrl is null || zipName is null)
            return new UpdateCheckResult(currentVersion, null);

        shaCandidates.TryGetValue(zipName + ".sha256", out var sha256Url);
        DateTimeOffset? publishedAt = DateTimeOffset.TryParse(GetString(root, "published_at"), out var pub) ? pub : null;
        var title = GetString(root, "name");
        var body = GetString(root, "body");

        var release = new ReleaseInfo(
            latestVersion,
            tagName,
            string.IsNullOrWhiteSpace(title) ? tagName : title,
            body,
            htmlUrl,
            zipUrl,
            sha256Url,
            zipSize,
            publishedAt);
        return new UpdateCheckResult(currentVersion, release);
    }

    public async Task<StagedUpdate> DownloadAndStageAsync(ReleaseInfo release, string updatesRoot, IProgress<UpdateDownloadProgress>? progress, CancellationToken ct = default)
    {
        ValidateUri(release.DownloadUrl, allowLoopbackHttp);
        if (release.Sha256Url is not null) ValidateUri(release.Sha256Url, allowLoopbackHttp);

        Directory.CreateDirectory(updatesRoot);
        var stagingRoot = Path.Combine(updatesRoot, $"staging-{release.Version}-{Guid.NewGuid():N}");
        var archivePath = Path.Combine(stagingRoot, "package.zip");
        var extractedDir = Path.Combine(stagingRoot, "extracted");
        Directory.CreateDirectory(stagingRoot);

        try
        {
            string? expectedArchiveHash = null;
            if (release.Sha256Url is not null)
            {
                using var shaReq = new HttpRequestMessage(HttpMethod.Get, release.Sha256Url);
                shaReq.Headers.UserAgent.Add(new ProductInfoHeaderValue("MegaModern", release.Version.ToString()));
                using var shaResp = await http.SendAsync(shaReq, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!shaResp.IsSuccessStatusCode)
                    throw new IOException($"获取更新包校验文件失败（HTTP {(int)shaResp.StatusCode}）。");
                var shaText = await shaResp.Content.ReadAsStringAsync(ct);
                expectedArchiveHash = ParseSingleSha256(shaText)
                    ?? throw new IOException("更新包 SHA-256 校验文件格式无效。");
            }

            using var req = new HttpRequestMessage(HttpMethod.Get, release.DownloadUrl);
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("MegaModern", release.Version.ToString()));
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
                throw new IOException($"下载更新包失败（HTTP {(int)resp.StatusCode}）。");

            var totalBytes = resp.Content.Headers.ContentLength ?? release.AssetSize;
            long received = 0;
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            await using (var remoteStream = await resp.Content.ReadAsStreamAsync(ct))
            await using (var localStream = new FileStream(archivePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                int read;
                progress?.Report(new UpdateDownloadProgress("下载更新包", 0, totalBytes));
                while ((read = await remoteStream.ReadAsync(buffer, ct)) > 0)
                {
                    await localStream.WriteAsync(buffer.AsMemory(0, read), ct);
                    hasher.AppendData(buffer, 0, read);
                    received += read;
                    progress?.Report(new UpdateDownloadProgress("下载更新包", received, totalBytes));
                }
            }

            progress?.Report(new UpdateDownloadProgress("校验完整性", received, Math.Max(received, totalBytes)));
            var actualArchiveHash = Convert.ToHexString(hasher.GetHashAndReset());
            if (expectedArchiveHash is not null && !actualArchiveHash.Equals(expectedArchiveHash, StringComparison.OrdinalIgnoreCase))
                throw new IOException("更新包 SHA-256 校验失败，已中止更新以保护程序安全。");

            progress?.Report(new UpdateDownloadProgress("解压更新文件", received, Math.Max(received, totalBytes)));
            ExtractZipSafely(archivePath, extractedDir, ct);
            VerifyExtractedPayload(extractedDir, ct);

            return new StagedUpdate(release, stagingRoot, extractedDir, archivePath, actualArchiveHash);
        }
        catch
        {
            TryDeleteDirectory(stagingRoot);
            throw;
        }
    }

    public UpdateLaunchPlan PrepareInstall(StagedUpdate staged, string targetDirectory, SemanticVersion currentVersion, int currentProcessId, string exeName = "MegaModern.exe", bool noRelaunch = false)
        => UpdateInstaller.PrepareInstall(staged, targetDirectory, currentVersion, currentProcessId, exeName, noRelaunch);

    internal static string? ParseSingleSha256(string content)
    {
        foreach (var rawLine in content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var token = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)[0].TrimStart('\uFEFF');
            if (IsHex64(token)) return token.ToUpperInvariant();
        }
        return null;
    }

    internal static IReadOnlyList<(string RelativePath, string Sha256)> ParseManifestSha256(string content)
    {
        var entries = new List<(string, string)>();
        foreach (var rawLine in content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var sep = line.IndexOfAny([' ', '\t']);
            if (sep <= 0) throw new IOException("更新包内 SHA256.txt 格式无效。");
            var hash = line[..sep].Trim();
            var rel = line[(sep + 1)..].Trim().TrimStart('*');
            if (!IsHex64(hash) || string.IsNullOrWhiteSpace(rel))
                throw new IOException("更新包内 SHA256.txt 包含无效条目。");
            entries.Add((rel, hash.ToUpperInvariant()));
        }
        return entries;
    }

    internal static void ExtractZipSafely(string archivePath, string destinationDir, CancellationToken ct)
    {
        Directory.CreateDirectory(destinationDir);
        var fullRoot = Path.GetFullPath(destinationDir);
        var rootPrefix = fullRoot.EndsWith(Path.DirectorySeparatorChar) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count == 0)
            throw new IOException("更新压缩包为空。");

        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var normalized = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(normalized))
                throw new IOException($"更新包包含非法路径：{entry.FullName}");

            var targetPath = Path.GetFullPath(Path.Combine(fullRoot, normalized));
            if (!targetPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"更新包包含越界路径：{entry.FullName}");

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(targetPath);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            entry.ExtractToFile(targetPath, overwrite: true);
        }
    }

    internal static void VerifyExtractedPayload(string extractedDir, CancellationToken ct)
    {
        var exePath = Path.Combine(extractedDir, "MegaModern.exe");
        if (!File.Exists(exePath))
            throw new IOException("更新包缺少主程序 MegaModern.exe，已中止更新。");

        var manifestPath = Path.Combine(extractedDir, "SHA256.txt");
        if (!File.Exists(manifestPath)) return;

        var fullRoot = Path.GetFullPath(extractedDir);
        var rootPrefix = fullRoot.EndsWith(Path.DirectorySeparatorChar) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
        var entries = ParseManifestSha256(File.ReadAllText(manifestPath, Encoding.UTF8));
        if (entries.Count == 0)
            throw new IOException("更新包内 SHA256.txt 为空。");

        foreach (var (rel, expectedHash) in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (Path.IsPathRooted(rel))
                throw new IOException($"更新包清单包含非法路径：{rel}");
            var filePath = Path.GetFullPath(Path.Combine(fullRoot, rel));
            if (!filePath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(filePath))
                throw new IOException($"更新包缺少清单声明的文件：{rel}");

            using var stream = File.OpenRead(filePath);
            var actual = Convert.ToHexString(SHA256.HashData(stream));
            if (!actual.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"更新包内文件校验失败：{rel}");
        }
    }

    private static bool IsHex64(string value)
    {
        if (value.Length != 64) return false;
        foreach (var ch in value)
            if (!Uri.IsHexDigit(ch)) return false;
        return true;
    }

    private static bool IsAllowedUri(Uri uri, bool allowLoopbackHttp)
        => uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
           (allowLoopbackHttp && uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) && uri.IsLoopback);

    private static void ValidateUri(Uri uri, bool allowLoopbackHttp)
    {
        if (!IsAllowedUri(uri, allowLoopbackHttp))
            throw new IOException($"拒绝使用不安全的更新地址：{uri}");
    }

    private static string GetString(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() ?? "" : "";

    private static bool GetBool(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.True;

    internal static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

public static class UpdateInstaller
{
    public static bool CanWriteToDirectory(string targetDirectory)
    {
        try
        {
            if (!Directory.Exists(targetDirectory)) return false;
            var probe = Path.Combine(targetDirectory, $".megamodern-write-probe-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static void CleanupOldStaging(string updatesRoot)
    {
        if (!Directory.Exists(updatesRoot)) return;
        foreach (var dir in Directory.GetDirectories(updatesRoot))
        {
            var name = Path.GetFileName(dir);
            if (!name.StartsWith("staging-", StringComparison.OrdinalIgnoreCase) &&
                !name.StartsWith("rollback-", StringComparison.OrdinalIgnoreCase))
                continue;
            try { Directory.Delete(dir, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public static UpdateLaunchPlan PrepareInstall(
        StagedUpdate staged,
        string targetDirectory,
        SemanticVersion currentVersion,
        int currentProcessId,
        string exeName = "MegaModern.exe",
        bool noRelaunch = false)
    {
        var normalizedTarget = Path.GetFullPath(targetDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var normalizedSource = Path.GetFullPath(staged.ExtractedDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!File.Exists(Path.Combine(normalizedSource, exeName)))
            throw new IOException($"更新包缺少可执行文件 {exeName}。");
        if (!CanWriteToDirectory(normalizedTarget))
            throw new IOException("当前程序目录没有写入权限，无法自动覆盖更新。请将程序移动到可写目录或以管理员身份运行。");

        var updatesRoot = Path.GetDirectoryName(staged.StagingRoot) ?? staged.StagingRoot;
        var scriptPath = Path.Combine(staged.StagingRoot, "apply-update.ps1");
        var logPath = Path.Combine(updatesRoot, "last-update.log");

        // Write UTF-8 with BOM so built-in Windows PowerShell 5.1 reads Unicode characters cleanly.
        File.WriteAllText(scriptPath, BuildSwapScript(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var systemPowerShell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
        var powerShellPath = File.Exists(systemPowerShell) ? systemPowerShell : "powershell.exe";

        var args = new List<string>
        {
            "-NoProfile",
            "-NonInteractive",
            "-ExecutionPolicy", "Bypass",
            "-WindowStyle", "Hidden",
            "-File", scriptPath,
            "-ParentPid", currentProcessId.ToString(),
            "-SourceDir", normalizedSource,
            "-TargetDir", normalizedTarget,
            "-ExeName", exeName,
            "-OldVersion", currentVersion.TagName,
            "-StagingRoot", staged.StagingRoot,
            "-LogPath", logPath
        };
        if (noRelaunch) args.Add("-NoRelaunch");

        return new UpdateLaunchPlan(powerShellPath, scriptPath, logPath, args);
    }

    public static Process LaunchUpdater(UpdateLaunchPlan plan)
    {
        var info = new ProcessStartInfo(plan.PowerShellPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(plan.LogPath) ?? Environment.CurrentDirectory
        };
        foreach (var arg in plan.Arguments) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new IOException("无法启动后台更新进程。");
    }

    private static string BuildSwapScript() => """
param(
    [Parameter(Mandatory = $true)][int]$ParentPid,
    [Parameter(Mandatory = $true)][string]$SourceDir,
    [Parameter(Mandatory = $true)][string]$TargetDir,
    [Parameter(Mandatory = $true)][string]$ExeName,
    [Parameter(Mandatory = $true)][string]$OldVersion,
    [Parameter(Mandatory = $true)][string]$StagingRoot,
    [Parameter(Mandatory = $true)][string]$LogPath,
    [switch]$NoRelaunch
)

$ErrorActionPreference = 'Stop'

function Write-Log([string]$msg) {
    $line = "[{0}] {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $msg
    Add-Content -LiteralPath $LogPath -Value $line -Encoding UTF8
}

function Get-ManifestPaths([string]$rootDir) {
    $manifest = Join-Path $rootDir 'SHA256.txt'
    $list = New-Object System.Collections.Generic.HashSet[string] ([System.StringComparer]::OrdinalIgnoreCase)
    if (-not (Test-Path -LiteralPath $manifest)) { return $list }
    $fullRoot = [System.IO.Path]::GetFullPath($rootDir).TrimEnd('\') + '\'
    foreach ($raw in (Get-Content -LiteralPath $manifest -Encoding UTF8)) {
        $line = $raw.Trim().TrimStart([char]0xFEFF)
        if ([string]::IsNullOrWhiteSpace($line) -or $line.StartsWith('#')) { continue }
        $idx = $line.IndexOfAny(@(' ', "`t"))
        if ($idx -le 0) { continue }
        $rel = $line.Substring($idx + 1).Trim().TrimStart('*').Replace('/', '\')
        if ([string]::IsNullOrWhiteSpace($rel) -or [System.IO.Path]::IsPathRooted($rel)) { continue }
        $full = [System.IO.Path]::GetFullPath((Join-Path $rootDir $rel))
        if ($full.StartsWith($fullRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
            [void]$list.Add($full.Substring($fullRoot.Length))
        }
    }
    return $list
}

function Copy-WithRetry([string]$from, [string]$to) {
    $dir = [System.IO.Path]::GetDirectoryName($to)
    if (-not [string]::IsNullOrEmpty($dir)) {
        [System.IO.Directory]::CreateDirectory($dir) | Out-Null
    }
    for ($attempt = 1; $attempt -le 20; $attempt++) {
        try {
            [System.IO.File]::Copy($from, $to, $true)
            return
        } catch {
            if ($attempt -eq 20) { throw }
            Start-Sleep -Milliseconds 300
        }
    }
}

function Remove-WithRetry([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) { return }
    for ($attempt = 1; $attempt -le 15; $attempt++) {
        try {
            [System.IO.File]::Delete($path)
            return
        } catch {
            if ($attempt -eq 15) { throw }
            Start-Sleep -Milliseconds 300
        }
    }
}

$logDir = [System.IO.Path]::GetDirectoryName($LogPath)
if (-not [string]::IsNullOrEmpty($logDir)) { [System.IO.Directory]::CreateDirectory($logDir) | Out-Null }
Set-Content -LiteralPath $LogPath -Value "" -Encoding UTF8
Write-Log "开始安装更新：$OldVersion -> $TargetDir"

# 1. Wait for parent process to exit
if ($ParentPid -gt 0) {
    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $deadline) {
        $proc = Get-Process -Id $ParentPid -ErrorAction SilentlyContinue
        if (-not $proc) { break }
        Start-Sleep -Milliseconds 200
    }
}
Start-Sleep -Milliseconds 400

$sourceRoot = [System.IO.Path]::GetFullPath($SourceDir).TrimEnd('\') + '\'
$targetRoot = [System.IO.Path]::GetFullPath($TargetDir).TrimEnd('\') + '\'
$rollbackDir = Join-Path (Split-Path $StagingRoot -Parent) ("rollback-" + [Guid]::NewGuid().ToString('N'))
$backedUp = New-Object System.Collections.Generic.List[string]
$createdNew = New-Object System.Collections.Generic.List[string]

try {
    $sourceFiles = Get-ChildItem -LiteralPath $SourceDir -Recurse -File
    if (-not $sourceFiles -or $sourceFiles.Count -eq 0) {
        throw "更新源目录为空。"
    }

    $sourceRelSet = New-Object System.Collections.Generic.HashSet[string] ([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($f in $sourceFiles) {
        $rel = [System.IO.Path]::GetFullPath($f.FullName).Substring($sourceRoot.Length)
        [void]$sourceRelSet.Add($rel)
    }

    $oldManifest = Get-ManifestPaths $TargetDir
    $obsolete = New-Object System.Collections.Generic.List[string]
    foreach ($oldRel in $oldManifest) {
        if (-not $sourceRelSet.Contains($oldRel)) {
            $oldFull = Join-Path $TargetDir $oldRel
            if (Test-Path -LiteralPath $oldFull) {
                $obsolete.Add($oldRel)
            }
        }
    }

    # 2. Backup existing target files that will be overwritten or removed
    [System.IO.Directory]::CreateDirectory($rollbackDir) | Out-Null
    foreach ($rel in $sourceRelSet) {
        $dst = Join-Path $TargetDir $rel
        if (Test-Path -LiteralPath $dst) {
            Copy-WithRetry $dst (Join-Path $rollbackDir $rel)
            $backedUp.Add($rel)
        } else {
            $createdNew.Add($rel)
        }
    }
    foreach ($rel in $obsolete) {
        $dst = Join-Path $TargetDir $rel
        if (Test-Path -LiteralPath $dst) {
            Copy-WithRetry $dst (Join-Path $rollbackDir $rel)
            $backedUp.Add($rel)
        }
    }

    # 3. Copy new files into target directory
    foreach ($rel in $sourceRelSet) {
        Copy-WithRetry (Join-Path $SourceDir $rel) (Join-Path $TargetDir $rel)
    }

    # 4. Remove obsolete files that belonged to the previous MegaModern release
    foreach ($rel in $obsolete) {
        Remove-WithRetry (Join-Path $TargetDir $rel)
    }

    # Clean empty subdirectories inside target that became empty after obsolete removal
    foreach ($rel in $obsolete) {
        $dir = [System.IO.Path]::GetDirectoryName((Join-Path $TargetDir $rel))
        while (-not [string]::IsNullOrEmpty($dir) -and $dir.Length -gt $TargetDir.Length) {
            if ((Test-Path -LiteralPath $dir) -and -not (Get-ChildItem -LiteralPath $dir -Force)) {
                try { Remove-Item -LiteralPath $dir -Force } catch { break }
                $dir = [System.IO.Path]::GetDirectoryName($dir)
            } else {
                break
            }
        }
    }

    Write-Log "文件替换完成，已更新 $($sourceRelSet.Count) 个文件，清理 $($obsolete.Count) 个旧文件。"

    try { Remove-Item -LiteralPath $rollbackDir -Recurse -Force -ErrorAction SilentlyContinue } catch { }
    try { Remove-Item -LiteralPath (Join-Path $StagingRoot 'extracted') -Recurse -Force -ErrorAction SilentlyContinue } catch { }
    try { Remove-Item -LiteralPath (Join-Path $StagingRoot 'package.zip') -Force -ErrorAction SilentlyContinue } catch { }

    if (-not $NoRelaunch) {
        $exePath = Join-Path $TargetDir $ExeName
        Start-Process -FilePath $exePath -ArgumentList @('--updated-from', $OldVersion) -WorkingDirectory $TargetDir | Out-Null
        Write-Log "已重新启动：$exePath"
    }
    exit 0
}
catch {
    Write-Log "更新失败：$($_.Exception.Message)，开始回滚。"
    foreach ($rel in $backedUp) {
        $bak = Join-Path $rollbackDir $rel
        if (Test-Path -LiteralPath $bak) {
            try { Copy-WithRetry $bak (Join-Path $TargetDir $rel) } catch { Write-Log "回滚失败：$rel - $($_.Exception.Message)" }
        }
    }
    foreach ($rel in $createdNew) {
        $dst = Join-Path $TargetDir $rel
        if (Test-Path -LiteralPath $dst) {
            try { Remove-WithRetry $dst } catch { }
        }
    }
    try { Remove-Item -LiteralPath $rollbackDir -Recurse -Force -ErrorAction SilentlyContinue } catch { }
    if (-not $NoRelaunch) {
        $exePath = Join-Path $TargetDir $ExeName
        if (Test-Path -LiteralPath $exePath) {
            try { Start-Process -FilePath $exePath -ArgumentList @('--update-failed') -WorkingDirectory $TargetDir | Out-Null } catch { }
        }
    }
    exit 1
}
""";
}
