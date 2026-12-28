using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MegaModern.Core;

internal static class QuotaPreviewTests
{
    public static void Register(Action<string, Func<Task>> test, string sandbox, string ffmpeg, byte[] cipher, string key)
    {
        var remote = new RemoteFile("TEST1234", key, "test.mp4", cipher.Length);
        test("配额预估使用节点与续传调整，正确映射服务端状态", async () =>
        {
            foreach (var (code, state) in new[] { (0, QuotaState.Sufficient), (1, QuotaState.Low), (2, QuotaState.Low), (3, QuotaState.Insufficient), (-17, QuotaState.Unknown), (99, QuotaState.Unknown) })
            {
                using var http = new HttpClient(new MockApi(async request =>
                {
                    using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync()); var command = json.RootElement[0];
                    Check(command.GetProperty("a").GetString() == "qbq" && command.GetProperty("p")[0].GetString() == remote.Handle && command.GetProperty("s").GetInt64() == -7, "qbq 节点/已下载调整错误");
                    return Json(new[] { code });
                }));
                Check((await new MegaApi(http).EstimateQuotaAsync([new(remote, 7)], default)).State == state, "配额映射错误");
            }
        });
        test("配额预估保留文件夹上下文，不伪造跨分享总额", async () =>
        {
            var called = 0;
            using var http = new HttpClient(new MockApi(async request =>
            {
                called++; using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                Check(request.RequestUri!.Query.Contains("n=FOLD1234") && json.RootElement[0].GetProperty("n")[0].GetString() == remote.Handle, "文件夹上下文丢失"); return Json(new[] { 0 });
            }));
            var api = new MegaApi(http); var folderFile = remote with { FolderHandle = "FOLD1234" };
            Check((await api.EstimateQuotaAsync([new(folderFile)], default)).State == QuotaState.Sufficient, "文件夹预估失败");
            Check((await api.EstimateQuotaAsync([new(remote), new(folderFile)], default)).State == QuotaState.Unknown && called == 1, "伪造跨分享合计预估");
        });
        test("API tl 与 HTTP 509 等待时间保留，缺失或无效时为未知", async () =>
        {
            using var http = new HttpClient(new MockApi(_ => Task.FromResult(Json(new[] { new { e = -17, tl = 123 } }))));
            var e = await Error<MegaException>(() => new MegaApi(http).ResolveAsync(remote, default));
            Check(e.Quota && e.RetryAfterSeconds == 123, "tl 丢失");
            using var response = new HttpResponseMessage((HttpStatusCode)509); response.Headers.TryAddWithoutValidation("X-MEGA-Time-Left", "-1");
            Check(QuotaTiming.FromHeaders(response.Headers) is null && new MegaException("", quota: true).RetryAfterSeconds is null, "缺失等待时间被当成固定恢复时间");
            await using var server = new FixtureServer(cipher) { Status = 509, TimeLeft = 71 }; using var data = new HttpClient();
            var error = await Error<MegaException>(() => new DownloadEngine(data, new()).DownloadAsync(new(remote, server.Uri), Path.Combine(sandbox, "quota-seconds.bin"), Guid.NewGuid(), 1, null, default));
            Check(error.Quota && error.RetryAfterSeconds == 71, "下载路径丢失响应头等待秒数");
        });
        test("倒计时到期只触发复查，不宣告配额恢复；未知时间独立退避", () =>
        {
            var clock = new TestClock(); var wait = new QuotaWait(clock); wait.Block(2); clock.Now = clock.Now.AddSeconds(3);
            Check(wait.CheckDue && wait.IsBlocked && wait.Remaining == TimeSpan.Zero, "倒计时结束直接解除限制");
            wait.Block(null); Check(wait.ExpectedRetryAt is null && !wait.CheckDue, "猜测了恢复时间");
            clock.Now = clock.Now.AddMinutes(5); Check(wait.CheckDue && wait.IsBlocked, "未知时间不再复查");
            wait.Block(100); wait.InvalidateNetwork(); Check(wait.ExpectedRetryAt is null && wait.CheckDue && wait.IsBlocked, "更换网络后继续沿用旧倒计时或直接放行");
            wait.Clear(); Check(!wait.IsBlocked, "成功探测后未解除限制"); return Task.CompletedTask;
        });
        test("到期探测只读取一个字节，并保持超额响应的等待时间", async () =>
        {
            await using var server = new FixtureServer(cipher); using var http = new HttpClient(); var count = 0;
            await MegaAccessProbe.CheckAsync(http, new(remote, server.Uri), n => count += n, default);
            Check(count == 1 && server.Requests.Count == 1 && server.Requests.Single() == 0, "探测产生整块下载");
            await using var quota = new FixtureServer(cipher) { Status = 509, TimeLeft = 88 };
            var e = await Error<MegaException>(() => MegaAccessProbe.CheckAsync(http, new(remote, quota.Uri), null, default)); Check(e.RetryAfterSeconds == 88, "探测丢失服务器等待时间");
        });
        test("稀疏预览任意偏移解密、跨块读取与缓存复用", async () =>
        {
            await using var server = new FixtureServer(cipher); using var http = new HttpClient(); var count = 0;
            var reader = new MegaRangeReader(http, new(remote, server.Uri), receivedBytes: n => count += n);
            var plain = cipher.ToArray(); MegaCrypto.Transform(plain, 0, key);
            Check((await reader.ReadAsync(13, 4001, default)).SequenceEqual(plain.AsSpan(13, 4001).ToArray()), "非对齐随机解密错误");
            await reader.ReadAsync(77, 100, default); Check(server.Requests.Count == 1, "重复读取未使用缓存");
            var offset = MegaRangeReader.BlockSize - 7;
            Check((await reader.ReadAsync(offset, 33, default)).SequenceEqual(plain.AsSpan(offset, 33).ToArray()), "跨块读取错误");
            Check(count == reader.NetworkBytes && count == 2 * MegaRangeReader.BlockSize, "读取统计包含缓存或遗漏网络字节");
        });
        test("预览流量达到上限后不继续请求，取消可立即中止", async () =>
        {
            await using var server = new FixtureServer(cipher); using var http = new HttpClient();
            var reader = new MegaRangeReader(http, new(remote, server.Uri), MegaRangeReader.BlockSize);
            await reader.ReadAsync(0, 10, default);
            await Error<PreviewLimitException>(() => reader.ReadAsync(MegaRangeReader.BlockSize, 10, default));
            Check(server.Requests.Count == 1 && reader.NetworkBytes == MegaRangeReader.BlockSize, "超过流量预算");
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            await Error<OperationCanceledException>(() => reader.ReadAsync(0, 1, cancel.Token));
        });
        test("不完整预览块不进入缓存，错误范围与配额不会伪装截图", async () =>
        {
            await using var server = new FixtureServer(cipher) { TruncateOnce = true }; using var http = new HttpClient();
            var reader = new MegaRangeReader(http, new(remote, server.Uri));
            await Error<IOException>(() => reader.ReadAsync(0, 11, default)); await reader.ReadAsync(0, 11, default);
            Check(server.Requests.Count == 2 && reader.NetworkBytes > MegaRangeReader.BlockSize, "残块错误入缓存或漏记重试流量");
            await using var quota = new FixtureServer(cipher) { Status = 509, TimeLeft = 42 };
            var error = await Error<MegaException>(() => new MegaRangeReader(http, new(remote, quota.Uri)).ReadAsync(0, 10, default));
            Check(error.Quota && error.RetryAfterSeconds == 42, "预览配额错误未分类");
        });
        test("本机视频流只接受随机路径，支持 HEAD 和准确 Range", async () =>
        {
            await using var source = new FixtureServer(cipher); using var http = new HttpClient(); var reader = new MegaRangeReader(http, new(remote, source.Uri));
            await using var proxy = new PreviewHttpServer(reader, default);
            using var head = await http.SendAsync(new(HttpMethod.Head, proxy.Uri));
            Check(head.Content.Headers.ContentLength == remote.Size && source.Requests.Count == 0, "HEAD 消耗文件数据");
            using var bad = await http.GetAsync(new Uri(proxy.Uri, "/not-authorized")); Check(bad.StatusCode == HttpStatusCode.NotFound, "未验证随机会话路径");
            using var request = new HttpRequestMessage(HttpMethod.Get, proxy.Uri); request.Headers.Range = new RangeHeaderValue(13, 41);
            using var response = await http.SendAsync(request); var bytes = await response.Content.ReadAsByteArrayAsync(); var expected = cipher.AsSpan(13, 29).ToArray(); MegaCrypto.Transform(expected, 13, key);
            Check(response.StatusCode == HttpStatusCode.PartialContent && bytes.SequenceEqual(expected) && response.Content.Headers.ContentRange?.From == 13, "本地 Range 数据错误");
        });
        test("预览并发读取共享在途缓存，原子预算限制最多三个连接", async () =>
        {
            await using var server = new FixtureServer(cipher) { DelayMilliseconds = 5 }; using var http = new HttpClient();
            var reader = new MegaRangeReader(http, new(remote, server.Uri), 3L * MegaRangeReader.BlockSize);
            var duplicate = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => reader.ReadAsync(13, 17, default)));
            Check(server.Requests.Count == 1 && duplicate.All(bytes => bytes.SequenceEqual(duplicate[0])), "在途读取未合并或解密不一致");
            var reads = Enumerable.Range(1, 6).Select(async block =>
            {
                try { await reader.ReadAsync((long)block * MegaRangeReader.BlockSize, 17, default); return true; }
                catch (PreviewLimitException) { return false; }
            });
            Check((await Task.WhenAll(reads)).Count(ok => ok) == 2 && reader.NetworkBytes == 3L * MegaRangeReader.BlockSize && server.MaxConcurrency is >= 2 and <= 3, "并发读取突破预算或未使用并发");
        });
        test("真实 FFmpeg：尾部 MP4 索引、六位置截图且只读取部分视频", async () =>
        {
            var path = Path.Combine(sandbox, "synthetic-preview.mp4");
            await RunAsync(ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=20", "-t", "60", "-c:v", "libx264", "-preset", "ultrafast", "-threads", "2",
                "-b:v", "6M", "-minrate", "6M", "-maxrate", "6M", "-bufsize", "12M", "-x264-params", "nal-hrd=cbr:force-cfr=1", "-g", "40", "-keyint_min", "40", "-sc_threshold", "0", "-y", path]);
            var plain = await File.ReadAllBytesAsync(path); var encrypted = plain.ToArray(); MegaCrypto.Transform(encrypted, 0, key);
            await using var server = new FixtureServer(encrypted); using var http = new HttpClient(); var video = remote with { Size = plain.Length };
            var reader = new MegaRangeReader(http, new(video, server.Uri));
            var result = await new VideoPreview(ffmpeg).CreateAsync(reader, null, default);
            Check(result.Frames.Count == 6 && result.Frames.All(x => x.Jpeg is not null), "未生成全部截图：" + string.Join("; ", result.Frames.Select(x => x.Error)));
            Check(Math.Abs(result.Duration - 60) < 1 && result.Frames.Select(x => Convert.ToHexString(SHA256.HashData(x.Jpeg!))).Distinct().Count() == 6, "时长或多位置图像错误");
            await File.WriteAllTextAsync(Path.Combine(sandbox, "video-preview-result.json"), JsonSerializer.Serialize(new { fileBytes = plain.Length, result.NetworkBytes, result.Duration, frames = result.Frames.Select(x => new { x.Seconds, bytes = x.Jpeg!.Length }) }));
            Check(result.NetworkBytes < plain.Length / 2 && server.Requests.Any(x => x > plain.Length * .8), $"没有按索引稀疏读取或读取过多：{result.NetworkBytes}/{plain.Length}");
            for (var i = 0; i < result.Frames.Count; i++) await File.WriteAllBytesAsync(Path.Combine(sandbox, $"synthetic-frame-{i}.jpg"), result.Frames[i].Jpeg!);
        });
        test("真实 FFmpeg：Matroska 索引可在多个位置提取截图", async () =>
        {
            var path = Path.Combine(sandbox, "synthetic-preview.mkv");
            await RunAsync(ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-i", Path.Combine(sandbox, "synthetic-preview.mp4"), "-c", "copy", "-y", path]);
            var data = await File.ReadAllBytesAsync(path); MegaCrypto.Transform(data, 0, key);
            await using var server = new FixtureServer(data); using var http = new HttpClient();
            var reader = new MegaRangeReader(http, new(remote with { Size = data.Length, Name = "test.mkv" }, server.Uri));
            var result = await new VideoPreview(ffmpeg).CreateAsync(reader, null, default);
            Check(result.Frames.Count == 6 && result.Frames.All(f => f.Jpeg is not null) && result.NetworkBytes < data.Length, "Matroska 不能正确稀疏预览");
        });
        test("实际解码链路遵守读取预算，取消结束子进程且无后台读取", async () =>
        {
            var data = await File.ReadAllBytesAsync(Path.Combine(sandbox, "synthetic-preview.mp4")); MegaCrypto.Transform(data, 0, key);
            await using var server = new FixtureServer(data); using var http = new HttpClient();
            var video = new ResolvedFile(remote with { Size = data.Length }, server.Uri);
            var limited = new MegaRangeReader(http, video, 2 * MegaRangeReader.BlockSize);
            var limitHit = false;
            try
            {
                var result = await new VideoPreview(ffmpeg).CreateAsync(limited, null, default);
                limitHit = result.Frames.Any(f => f.Jpeg is null);
            }
            catch (PreviewLimitException) { limitHit = true; }
            Check(limitHit && limited.NetworkBytes <= 2 * MegaRangeReader.BlockSize, "解码进程突破流量预算");
            using var cancel = new CancellationTokenSource();
            var reader = new MegaRangeReader(http, video, receivedBytes: _ => cancel.Cancel());
            await Error<OperationCanceledException>(() => new VideoPreview(ffmpeg).CreateAsync(reader, null, cancel.Token));
            var count = server.Requests.Count; await Task.Delay(100);
            Check(server.Requests.Count == count, "取消后仍有后台读取");
        });
        test("无视频流或损坏容器明确失败，不生成虚假截图", async () =>
        {
            var path = Path.Combine(sandbox, "audio-only.mp4");
            await RunAsync(ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-f", "lavfi", "-i", "anullsrc=r=8000:cl=mono", "-t", "2", "-c:a", "aac", "-y", path]);
            var data = await File.ReadAllBytesAsync(path); MegaCrypto.Transform(data, 0, key);
            await using var server = new FixtureServer(data); using var http = new HttpClient();
            var error = await Error<IOException>(() => new VideoPreview(ffmpeg).CreateAsync(new MegaRangeReader(http, new(remote with { Size = data.Length }, server.Uri)), null, default));
            Check(error.Message.Contains("视频"), "未明确提示缺少可预览画面");
            await using var invalid = new FixtureServer(cipher);
            await Error<IOException>(() => new VideoPreview(ffmpeg).CreateAsync(new MegaRangeReader(http, new(remote, invalid.Uri)), null, default));
        });
    }
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static async Task<T> Error<T>(Func<Task> run) where T : Exception { try { await run(); } catch (T e) { return e; } throw new InvalidOperationException("未抛出预期错误 " + typeof(T).Name); }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
    private static async Task RunAsync(string exe, string[] args)
    {
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!; var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(); if (process.ExitCode != 0) throw new IOException(await error);
    }
    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
