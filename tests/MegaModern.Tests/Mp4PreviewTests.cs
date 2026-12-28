using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MegaModern.Core;

internal static class Mp4PreviewTests
{
    public static void Register(Action<string, Func<Task>> test, string sandbox, string ffmpeg, byte[] cipher, string key)
    {
        test("预览连接数可设为 1–8，实际并发遵守设置且预算不变", async () =>
        {
            foreach (var limit in new[] { 1, 2, 6, 8 })
            {
                await using var source = new FixtureServer(cipher) { DelayMilliseconds = 3 }; using var http = new HttpClient();
                var remote = new RemoteFile("LIMIT001", key, "limit.mp4", cipher.Length);
                var reader = new MegaRangeReader(http, new(remote, source.Uri), 8L * MegaRangeReader.BlockSize, connectionCount: limit);
                await Task.WhenAll(Enumerable.Range(0, 8).Select(index => reader.ReadAsync((long)index * MegaRangeReader.BlockSize, 16, default)));
                Check(reader.ConnectionLimit == limit && reader.PeakConnections == limit && source.MaxConcurrency == limit && reader.NetworkBytes == 8L * MegaRangeReader.BlockSize,
                    $"连接设置 {limit} 未生效或改变了读取预算：读取峰值 {reader.PeakConnections}，服务端峰值 {source.MaxConcurrency}，流量 {reader.NetworkBytes}");
            }
            await using var boundedSource = new FixtureServer(cipher) { DelayMilliseconds = 3 }; using var boundedHttp = new HttpClient();
            var boundedRemote = new RemoteFile("LIMIT002", key, "bounded.mp4", cipher.Length);
            var bounded = new MegaRangeReader(boundedHttp, new(boundedRemote, boundedSource.Uri), 3L * MegaRangeReader.BlockSize, connectionCount: 8);
            var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(async index =>
            { try { await bounded.ReadAsync((long)index * MegaRangeReader.BlockSize, 16, default); return true; } catch (PreviewLimitException) { return false; } }));
            Check(results.Count(result => result) == 3 && bounded.NetworkBytes == 3L * MegaRangeReader.BlockSize && boundedSource.Requests.Count == 3, "提高连接数突破了原子流量预算");
            foreach (var limit in new[] { 0, 9 })
            {
                var rejected = false;
                try { _ = new MegaRangeReader(boundedHttp, new(boundedRemote, boundedSource.Uri), connectionCount: limit); } catch (ArgumentOutOfRangeException) { rejected = true; }
                Check(rejected, "内核接受了越界连接数");
            }
        });
        test("跨预览缓存边界的必要分块并行接收，解密和预算保持准确", async () =>
        {
            await using var source = new FixtureServer(cipher) { DelayMilliseconds = 5 }; using var http = new HttpClient();
            var remote = new RemoteFile("CROSS001", key, "cross.mp4", cipher.Length);
            var reader = new MegaRangeReader(http, new(remote, source.Uri), 2L * MegaRangeReader.BlockSize);
            var start = MegaRangeReader.BlockSize - 9; var actual = await reader.ReadAsync(start, 20, default);
            var expected = cipher.AsSpan(start, 20).ToArray(); MegaCrypto.Transform(expected, start, key);
            Check(actual.SequenceEqual(expected) && source.Requests.Count == 2 && reader.PeakConnections == 2 && source.MaxConcurrency == 2 && reader.NetworkBytes == 2L * MegaRangeReader.BlockSize,
                "跨块读取没有并行、解密错误或预读了无关分块");
        });
        test("多 mdat MP4：复现原始扫描耗尽预算，修复后六位置与完整原片截图一致", async () =>
        {
            var original = Path.Combine(sandbox, "indexed-av.mp4");
            await ExecuteAsync(ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-i", Path.Combine(sandbox, "synthetic-preview.mp4"), "-f", "lavfi", "-i", "anullsrc=r=44100:cl=stereo",
                "-map", "0:v:0", "-map", "1:a:0", "-c:v", "copy", "-c:a", "aac", "-shortest", "-movflags", "+faststart", "-threads", "2", "-y", original], false);
            var plain = MakeMultiMdat(await File.ReadAllBytesAsync(original), out var count);
            Check(count > 50, "测试材料没有足够的独立媒体数据段");
            await File.WriteAllBytesAsync(Path.Combine(sandbox, "multiple-mdat.mp4"), plain);
            var encrypted = plain.ToArray(); MegaCrypto.Transform(encrypted, 0, key);
            var remote = new RemoteFile("MULTI001", key, "multiple.mp4", plain.Length);
            await using var source = new FixtureServer(encrypted); using var http = new HttpClient();
            var baseline = new MegaRangeReader(http, new(remote, source.Uri), 4L * MegaRangeReader.BlockSize);
            await using (var server = new PreviewHttpServer(baseline, default))
            {
                await ExecuteAsync(ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-request_size", "262144", "-initial_request_size", "262144", "-multiple_requests", "1", "-short_seek_size", "262144", "-i", server.Uri.AbsoluteUri], false, acceptFailure: true);
                Check(server.LastError is PreviewLimitException && baseline.NetworkBytes == 4L * MegaRangeReader.BlockSize, "未复现原路径在媒体扫描阶段耗尽预算");
            }
            var reader = new MegaRangeReader(http, new(remote, source.Uri));
            var layout = await Mp4PreviewLayout.CreateAsync(reader, default);
            Check(layout is not null, "未识别索引完整且位于媒体前方的非分片 MP4");
            var rawHeader = await reader.ReadAsync(layout!.MediaSizeOffset, 8, default);
            await using (var server = new PreviewHttpServer(reader, default, layout))
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, server.Uri); request.Headers.Range = new RangeHeaderValue(layout.MediaSizeOffset + 1, layout.MediaSizeOffset + 2);
                using var response = await http.SendAsync(request); var bytes = await response.Content.ReadAsByteArrayAsync();
                Check(bytes.SequenceEqual(new byte[2]) && (await reader.ReadAsync(layout.MediaSizeOffset, 8, default)).SequenceEqual(rawHeader), "局部范围未应用预览视图，或修改了缓存原始数据");
            }
            var result = await new VideoPreview(ffmpeg).CreateAsync(reader, null, default);
            Check(result.Frames.Count == 6 && result.Frames.All(frame => frame.Jpeg is not null), "多媒体段预览未生成全部六张截图");
            Check(result.NetworkBytes < plain.Length / 2 && reader.PeakConnections is >= 2 and <= 3 && source.Requests.Any(start => start > plain.Length * .8), "未实现并发稀疏读取或仍扫描大量无关数据");
            foreach (var frame in result.Frames)
            {
                var expected = await ExecuteAsync(ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-ss", frame.Seconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), "-i", original,
                    "-map", "0:v:0", "-frames:v", "1", "-an", "-sn", "-dn", "-vf", "scale=480:270:force_original_aspect_ratio=decrease", "-threads", "2", "-filter_threads", "1", "-c:v", "mjpeg", "-q:v", "3", "-f", "image2pipe", "pipe:1"], true);
                Check(SHA256.HashData(expected).SequenceEqual(SHA256.HashData(frame.Jpeg!)), "预览视图改变了实际画面或截图时间位置");
            }
            await File.WriteAllTextAsync(Path.Combine(sandbox, "multiple-mdat-preview-result.json"), JsonSerializer.Serialize(new { fileBytes = plain.Length, mediaAtoms = count, result.NetworkBytes, reader.PeakConnections, framesMatchedToOriginal = 6, baselineBudgetBytes = baseline.NetworkBytes, sourceCacheUnchanged = true }));
        });
        test("预览视图拒绝分片、缺失视频与畸形索引，保留有界回退", async () =>
        {
            var plain = await File.ReadAllBytesAsync(Path.Combine(sandbox, "multiple-mdat.mp4"));
            var box = Boxes(plain, 0, plain.Length).Single(box => box.Type == "moov"); var movie = plain.AsSpan(box.Start, box.Size).ToArray();
            Check(Mp4PreviewLayout.HasCompleteIndex(movie, 8, plain.Length), "有效索引被拒绝");
            var fragmented = new byte[movie.Length + 8]; movie.CopyTo(fragmented, 0); Write32(fragmented, 0, (uint)fragmented.Length); Write32(fragmented, movie.Length, 8); Encoding.ASCII.GetBytes("mvex").CopyTo(fragmented, movie.Length + 4);
            Check(!Mp4PreviewLayout.HasCompleteIndex(fragmented, 8, plain.Length), "分片媒体被错误合并为非分片视图");
            var corrupt = movie.ToArray(); var offsets = AllBoxes(corrupt, 8, corrupt.Length).First(box => box.Type == "stco"); Write32(corrupt, offsets.Data + 4, uint.MaxValue);
            Check(!Mp4PreviewLayout.HasCompleteIndex(corrupt, 8, plain.Length), "越界表项被当作完整索引");
            var noVideo = movie.ToArray();
            foreach (var handler in AllBoxes(noVideo, 8, noVideo.Length).Where(box => box.Type == "hdlr")) Encoding.ASCII.GetBytes("soun").CopyTo(noVideo, handler.Data + 8);
            Check(!Mp4PreviewLayout.HasCompleteIndex(noVideo, 8, plain.Length), "无视频文件被当作可归并的视频");
            var tail = await File.ReadAllBytesAsync(Path.Combine(sandbox, "synthetic-preview.mp4")); MegaCrypto.Transform(tail, 0, key);
            await using var source = new FixtureServer(tail); using var http = new HttpClient();
            var reader = new MegaRangeReader(http, new(new("TAIL0001", key, "tail.mp4", tail.Length), source.Uri));
            Check(await Mp4PreviewLayout.CreateAsync(reader, default) is null && reader.NetworkBytes <= 4L * MegaRangeReader.BlockSize, "尾部索引被隐藏或无界扫描");
        });
    }
    private static byte[] MakeMultiMdat(byte[] data, out int count)
    {
        var roots = Boxes(data, 0, data.Length).ToArray(); var media = roots.Single(box => box.Type == "mdat"); var movie = roots.Single(box => box.Type == "moov");
        Check(media.Header == 8 && movie.End <= media.Start, "测试材料必须是前置索引的普通 MP4");
        var offsetLocations = new List<int>();
        foreach (var box in AllBoxes(data, movie.Data, movie.End).Where(box => box.Type == "stco"))
        {
            var entries = Read32(data, box.Data + 4);
            for (var i = 0; i < entries; i++) offsetLocations.Add(box.Data + 8 + i * 4);
        }
        var boundaries = offsetLocations.Select(location => (int)Read32(data, location)).Append(media.Data).Distinct().Order().ToArray();
        Check(boundaries.Length > 1 && boundaries.All(offset => offset >= media.Data && offset < media.End), "样本块偏移超出媒体段");
        count = boundaries.Length; var output = new byte[checked(data.Length + (count - 1) * 8)];
        data.AsSpan(0, media.Start).CopyTo(output); var position = media.Start;
        for (var i = 0; i < boundaries.Length; i++)
        {
            var length = (i + 1 < boundaries.Length ? boundaries[i + 1] : media.End) - boundaries[i];
            Write32(output, position, (uint)(length + 8)); Encoding.ASCII.GetBytes("mdat").CopyTo(output, position + 4);
            data.AsSpan(boundaries[i], length).CopyTo(output.AsSpan(position + 8)); position += length + 8;
        }
        data.AsSpan(media.End).CopyTo(output.AsSpan(position));
        var ranks = boundaries.Select((offset, index) => (offset, index)).ToDictionary(pair => pair.offset, pair => pair.index);
        foreach (var location in offsetLocations) { var old = Read32(data, location); Write32(output, location, checked(old + (uint)ranks[(int)old] * 8)); }
        return output;
    }
    private readonly record struct Box(int Start, int Size, int Header, string Type)
    { public int Data => Start + Header; public int End => Start + Size; }
    private static IEnumerable<Box> Boxes(byte[] bytes, int start, int end)
    {
        while (start + 8 <= end)
        {
            ulong size = Read32(bytes, start); var header = 8;
            if (size == 1) { size = BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(start + 8)); header = 16; }
            if (size == 0) size = (ulong)(end - start);
            if (size < (ulong)header || size > (ulong)(end - start)) throw new InvalidDataException();
            yield return new(start, (int)size, header, Encoding.ASCII.GetString(bytes, start + 4, 4)); start += (int)size;
        }
    }
    private static IEnumerable<Box> AllBoxes(byte[] bytes, int start, int end)
    {
        foreach (var box in Boxes(bytes, start, end))
        {
            yield return box;
            if (box.Type is "moov" or "trak" or "mdia" or "minf" or "stbl") foreach (var child in AllBoxes(bytes, box.Data, box.End)) yield return child;
        }
    }
    private static uint Read32(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset, 4));
    private static void Write32(byte[] bytes, int offset, uint value) => BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset, 4), value);
    private static async Task<byte[]> ExecuteAsync(string exe, string[] args, bool image, bool acceptFailure = false)
    {
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var argument in args) info.ArgumentList.Add(argument);
        foreach (var key in new[] { "http_proxy", "https_proxy", "all_proxy", "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY" }) info.Environment.Remove(key);
        info.Environment["NO_PROXY"] = "127.0.0.1";
        using var process = Process.Start(info)!; using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        using var stop = deadline.Token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
        var error = process.StandardError.ReadToEndAsync(deadline.Token); using var output = new MemoryStream(); var copy = process.StandardOutput.BaseStream.CopyToAsync(output, deadline.Token);
        await Task.WhenAll(error, copy, process.WaitForExitAsync(deadline.Token));
        if (process.ExitCode != 0 && !acceptFailure) throw new IOException(await error);
        Check(!image || output.Length is > 0 and < 4 * 1024 * 1024, "截图输出无效"); return output.ToArray();
    }
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
