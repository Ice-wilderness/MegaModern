using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MegaModern.Core;

internal static class UpdaterTests
{
    public static void Register(Action<string, Func<Task>> test, string sandbox)
    {
        var workRoot = Path.Combine(sandbox, "updater-tests");
        Directory.CreateDirectory(workRoot);

        test("语义化版本号解析、排序与非法输入拒绝", () =>
        {
            var ok1 = SemanticVersion.TryParse("v1.0.0", out var v100);
            Assert(ok1 && v100.ToString() == "1.0.0" && v100.TagName == "v1.0.0", "基础版本解析失败");
            var ok2 = SemanticVersion.TryParse("1.2.3+abcdef", out var v123);
            Assert(ok2 && v123 == new SemanticVersion(1, 2, 3), "忽略构建元数据失败");
            var ok3 = SemanticVersion.TryParse("1.0.0-beta.2", out var beta2);
            var ok4 = SemanticVersion.TryParse("1.0.0-beta.10", out var beta10);
            Assert(ok3 && ok4, "预发布版本解析失败");
            Assert(beta2 < beta10 && beta10 < v100 && v100 < new SemanticVersion(1, 0, 1) && new SemanticVersion(1, 0, 1) < v123, "版本大小比较不正确");
            Assert(!SemanticVersion.TryParse("", out _) && !SemanticVersion.TryParse("v1", out _) && !SemanticVersion.TryParse("1.0.0-", out _) && !SemanticVersion.TryParse("abc", out _), "未拒绝非法版本号");
            return Task.CompletedTask;
        });

        test("GitHub Releases 检查：识别新版本、同版本、404、预发布与限流", async () =>
        {
            var payload = new
            {
                tag_name = "v1.2.0",
                name = "MegaModern v1.2.0",
                body = "- 新增在线更新",
                draft = false,
                prerelease = false,
                html_url = "https://github.com/Ice-wilderness/MegaModern/releases/tag/v1.2.0",
                published_at = "2026-12-28T15:00:00Z",
                assets = new object[]
                {
                    new { name = "MegaModern-1.2.0-win-x64.zip", size = 123456L, browser_download_url = "https://objects.invalid/MegaModern-1.2.0-win-x64.zip" },
                    new { name = "MegaModern-1.2.0-win-x64.zip.sha256", size = 96L, browser_download_url = "https://objects.invalid/MegaModern-1.2.0-win-x64.zip.sha256" }
                }
            };

            using var okHttp = new HttpClient(new StubHandler(_ => Json(payload)));
            var svc = new GitHubUpdateService(okHttp);
            var newer = await svc.CheckForUpdateAsync(new SemanticVersion(1, 0, 0));
            Assert(newer.HasUpdate && newer.LatestRelease is { Version: { Major: 1, Minor: 2, Patch: 0 }, AssetSize: 123456L } && newer.LatestRelease.Sha256Url is not null, "未识别新版本与校验文件");

            var same = await svc.CheckForUpdateAsync(new SemanticVersion(1, 2, 0));
            Assert(!same.HasUpdate, "同版本误判为可更新");

            using var notFoundHttp = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
            var empty = await new GitHubUpdateService(notFoundHttp).CheckForUpdateAsync(new SemanticVersion(1, 0, 0));
            Assert(!empty.HasUpdate && empty.LatestRelease is null, "404 应视为无更新");

            using var preHttp = new HttpClient(new StubHandler(_ => Json(new { tag_name = "v2.0.0-rc.1", draft = false, prerelease = true, html_url = "https://github.com/x/y", assets = Array.Empty<object>() })));
            var pre = await new GitHubUpdateService(preHttp).CheckForUpdateAsync(new SemanticVersion(1, 0, 0));
            Assert(!pre.HasUpdate, "预发布版本不应触发正式更新");

            using var rateHttp = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)));
            var rateErr = await ThrowsAsync<IOException>(() => new GitHubUpdateService(rateHttp).CheckForUpdateAsync(new SemanticVersion(1, 0, 0)));
            Assert(rateErr.Message.Contains("受限"), "限流错误提示不明确");

            using var insecureHttp = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)));
            await ThrowsAsync<IOException>(() => new GitHubUpdateService(insecureHttp, new Uri("http://example.invalid/latest")).CheckForUpdateAsync(new SemanticVersion(1, 0, 0)));
        });

        test("下载更新包：ZIP SHA-256 与内置 SHA256.txt 双重校验及防篡改", async () =>
        {
            var validZip = CreatePortableZip(new Dictionary<string, byte[]>
            {
                ["MegaModern.exe"] = Encoding.UTF8.GetBytes("NEW-EXE-v1.1.0"),
                ["MegaModern.Core.dll"] = Encoding.UTF8.GetBytes("NEW-CORE-v1.1.0"),
                ["media/ffmpeg.exe"] = Encoding.UTF8.GetBytes("FFMPEG-BIN")
            }, includeManifest: true);
            var validHash = Sha256Hex(validZip);

            var release = new ReleaseInfo(
                new SemanticVersion(1, 1, 0), "v1.1.0", "v1.1.0", "notes",
                new Uri("https://github.com/Ice-wilderness/MegaModern/releases/tag/v1.1.0"),
                new Uri("https://downloads.invalid/MegaModern-1.1.0-win-x64.zip"),
                new Uri("https://downloads.invalid/MegaModern-1.1.0-win-x64.zip.sha256"),
                validZip.Length, DateTimeOffset.UtcNow);

            var updatesDir = Path.Combine(workRoot, "stage-ok");
            var phases = new List<string>();
            using var okHttp = new HttpClient(new StubHandler(req => req.RequestUri!.AbsolutePath.EndsWith(".sha256")
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{validHash}  MegaModern-1.1.0-win-x64.zip") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(validZip) }));
            var svc = new GitHubUpdateService(okHttp);
            var staged = await svc.DownloadAndStageAsync(release, updatesDir, new SyncProgress<UpdateDownloadProgress>(p => phases.Add(p.Phase)));
            Assert(staged.ArchiveSha256 == validHash && File.Exists(Path.Combine(staged.ExtractedDirectory, "MegaModern.exe")), "有效更新包未完成暂存");
            Assert(phases.Contains("下载更新包") && phases.Contains("校验完整性") && phases.Contains("解压更新文件"), "缺少进度阶段通知");

            // Tampered archive hash must fail and clean up staging
            var badDir = Path.Combine(workRoot, "stage-bad-hash");
            using var badHashHttp = new HttpClient(new StubHandler(req => req.RequestUri!.AbsolutePath.EndsWith(".sha256")
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string('0', 64) + "  MegaModern-1.1.0-win-x64.zip") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(validZip) }));
            var badErr = await ThrowsAsync<IOException>(() => new GitHubUpdateService(badHashHttp).DownloadAndStageAsync(release, badDir, null));
            Assert(badErr.Message.Contains("SHA-256"), "未拦截哈希不匹配的更新包");
            Assert(Directory.GetDirectories(badDir).Length == 0, "校验失败后未清理暂存目录");

            // Zip-Slip path traversal must fail
            var slipZip = CreateRawZip([("../evil.txt", "bad"), ("MegaModern.exe", "exe")]);
            var slipRelease = release with { Sha256Url = null, AssetSize = slipZip.Length };
            using var slipHttp = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(slipZip) }));
            var slipDir = Path.Combine(workRoot, "stage-slip");
            await ThrowsAsync<IOException>(() => new GitHubUpdateService(slipHttp).DownloadAndStageAsync(slipRelease, slipDir, null));
            Assert(!File.Exists(Path.Combine(slipDir, "evil.txt")) && Directory.GetDirectories(slipDir).Length == 0, "未拦截 Zip-Slip 越界路径");

            // Tampered inner manifest must fail
            var badInnerZip = CreateRawZip([
                ("MegaModern.exe", "REAL-EXE"),
                ("SHA256.txt", $"{new string('A', 64)}  MegaModern.exe\n")
            ]);
            using var innerHttp = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(badInnerZip) }));
            var innerDir = Path.Combine(workRoot, "stage-bad-inner");
            var innerErr = await ThrowsAsync<IOException>(() => new GitHubUpdateService(innerHttp).DownloadAndStageAsync(slipRelease, innerDir, null));
            Assert(innerErr.Message.Contains("校验失败"), "未拦截内置 SHA256.txt 不符的篡改文件");
        });

        test("原地热替换脚本：替换新文件、清理旧清单废弃文件且保留用户自建文件", async () =>
        {
            var targetDir = Path.Combine(workRoot, "install-target");
            var updatesDir = Path.Combine(workRoot, "install-updates");
            Directory.CreateDirectory(targetDir);
            Directory.CreateDirectory(Path.Combine(targetDir, "obsolete-dir"));

            // Existing v1.0.0 install + old manifest + user's own unrelated file
            var oldExe = Encoding.UTF8.GetBytes("OLD-EXE-1.0.0");
            var oldCore = Encoding.UTF8.GetBytes("OLD-CORE-1.0.0");
            var oldObsolete = Encoding.UTF8.GetBytes("OLD-OBSOLETE");
            await File.WriteAllBytesAsync(Path.Combine(targetDir, "MegaModern.exe"), oldExe);
            await File.WriteAllBytesAsync(Path.Combine(targetDir, "MegaModern.Core.dll"), oldCore);
            await File.WriteAllBytesAsync(Path.Combine(targetDir, "obsolete-dir", "legacy.dll"), oldObsolete);
            await File.WriteAllTextAsync(Path.Combine(targetDir, "SHA256.txt"),
                $"{Sha256Hex(oldExe)}  MegaModern.exe\n{Sha256Hex(oldCore)}  MegaModern.Core.dll\n{Sha256Hex(oldObsolete)}  obsolete-dir\\legacy.dll\n");
            await File.WriteAllTextAsync(Path.Combine(targetDir, "user-keep.txt"), "用户自定义笔记");

            var newZip = CreatePortableZip(new Dictionary<string, byte[]>
            {
                ["MegaModern.exe"] = Encoding.UTF8.GetBytes("NEW-EXE-1.1.0"),
                ["MegaModern.Core.dll"] = Encoding.UTF8.GetBytes("NEW-CORE-1.1.0"),
                ["media/extra.txt"] = Encoding.UTF8.GetBytes("NEW-MEDIA-FILE")
            }, includeManifest: true);

            var release = new ReleaseInfo(
                new SemanticVersion(1, 1, 0), "v1.1.0", "v1.1.0", "",
                new Uri("https://github.com/Ice-wilderness/MegaModern/releases/tag/v1.1.0"),
                new Uri("https://downloads.invalid/MegaModern-1.1.0-win-x64.zip"),
                new Uri("https://downloads.invalid/MegaModern-1.1.0-win-x64.zip.sha256"),
                newZip.Length, DateTimeOffset.UtcNow);
            var newHash = Sha256Hex(newZip);

            using var http = new HttpClient(new StubHandler(req => req.RequestUri!.AbsolutePath.EndsWith(".sha256")
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{newHash}  MegaModern-1.1.0-win-x64.zip") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(newZip) }));
            var svc = new GitHubUpdateService(http);
            var staged = await svc.DownloadAndStageAsync(release, updatesDir, null);
            var plan = svc.PrepareInstall(staged, targetDir, new SemanticVersion(1, 0, 0), currentProcessId: 0, noRelaunch: true);

            using var proc = UpdateInstaller.LaunchUpdater(plan);
            await proc.WaitForExitAsync();
            Assert(proc.ExitCode == 0, "原地替换脚本退出码非 0：" + (File.Exists(plan.LogPath) ? await File.ReadAllTextAsync(plan.LogPath) : "无日志"));
            Assert(await File.ReadAllTextAsync(Path.Combine(targetDir, "MegaModern.exe")) == "NEW-EXE-1.1.0", "主程序未替换为新版本");
            Assert(await File.ReadAllTextAsync(Path.Combine(targetDir, "MegaModern.Core.dll")) == "NEW-CORE-1.1.0", "核心组件未替换为新版本");
            Assert(await File.ReadAllTextAsync(Path.Combine(targetDir, "media", "extra.txt")) == "NEW-MEDIA-FILE", "新增子目录文件未写入");
            Assert(!File.Exists(Path.Combine(targetDir, "obsolete-dir", "legacy.dll")) && !Directory.Exists(Path.Combine(targetDir, "obsolete-dir")), "旧版废弃文件与空目录未清理");
            Assert(await File.ReadAllTextAsync(Path.Combine(targetDir, "user-keep.txt")) == "用户自定义笔记", "误删了目录内的用户无关文件");
        });

        test("原地热替换失败自动回滚：目标文件被独占锁定时恢复全部已改动文件", async () =>
        {
            var targetDir = Path.Combine(workRoot, "rollback-target");
            var updatesDir = Path.Combine(workRoot, "rollback-updates");
            Directory.CreateDirectory(targetDir);

            await File.WriteAllTextAsync(Path.Combine(targetDir, "aaa.dll"), "OLD-AAA");
            await File.WriteAllTextAsync(Path.Combine(targetDir, "MegaModern.exe"), "OLD-EXE");

            var newZip = CreatePortableZip(new Dictionary<string, byte[]>
            {
                ["aaa.dll"] = Encoding.UTF8.GetBytes("NEW-AAA"),
                ["MegaModern.exe"] = Encoding.UTF8.GetBytes("NEW-EXE"),
                ["brand-new.dll"] = Encoding.UTF8.GetBytes("BRAND-NEW")
            }, includeManifest: true);

            var release = new ReleaseInfo(
                new SemanticVersion(1, 1, 0), "v1.1.0", "v1.1.0", "",
                new Uri("https://github.com/Ice-wilderness/MegaModern/releases/tag/v1.1.0"),
                new Uri("https://downloads.invalid/MegaModern-1.1.0-win-x64.zip"),
                null, newZip.Length, DateTimeOffset.UtcNow);

            using var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(newZip) }));
            var svc = new GitHubUpdateService(http);
            var staged = await svc.DownloadAndStageAsync(release, updatesDir, null);
            var plan = svc.PrepareInstall(staged, targetDir, new SemanticVersion(1, 0, 0), currentProcessId: 0, noRelaunch: true);

            // Lock MegaModern.exe exclusively so overwrite fails after retries and triggers rollback.
            using (var locked = new FileStream(Path.Combine(targetDir, "MegaModern.exe"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                using var proc = UpdateInstaller.LaunchUpdater(plan);
                await proc.WaitForExitAsync();
                Assert(proc.ExitCode != 0, "目标文件被锁定时更新脚本不应返回成功");
            }

            Assert(await File.ReadAllTextAsync(Path.Combine(targetDir, "aaa.dll")) == "OLD-AAA", "失败后未将先前已覆盖的文件回滚");
            Assert(await File.ReadAllTextAsync(Path.Combine(targetDir, "MegaModern.exe")) == "OLD-EXE", "被锁定的主程序内容受损");
            Assert(!File.Exists(Path.Combine(targetDir, "brand-new.dll")), "失败后未清理新创建的文件");
        });
    }

    private static byte[] CreatePortableZip(Dictionary<string, byte[]> files, bool includeManifest)
    {
        var entries = new List<(string Name, byte[] Data)>();
        var manifest = new StringBuilder();
        foreach (var (name, data) in files.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            entries.Add((name, data));
            manifest.Append(Sha256Hex(data)).Append("  ").AppendLine(name.Replace('/', '\\'));
        }
        if (includeManifest) entries.Add(("SHA256.txt", Encoding.UTF8.GetBytes(manifest.ToString())));

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                var entry = zip.CreateEntry(name);
                using var s = entry.Open();
                s.Write(data);
            }
        }
        return ms.ToArray();
    }

    private static byte[] CreateRawZip(IEnumerable<(string Name, string Content)> entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = zip.CreateEntry(name);
                using var s = entry.Open();
                s.Write(Encoding.UTF8.GetBytes(content));
            }
        }
        return ms.ToArray();
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
    private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static async Task<T> ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); } catch (T e) { return e; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(respond(request));
    }

    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }
}
