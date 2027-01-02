using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MegaModern.Core;

public sealed record PreviewFrame(double Seconds, byte[]? Jpeg, string? Error = null);
public sealed record VideoPreviewResult(double Duration, IReadOnlyList<PreviewFrame> Frames, long NetworkBytes);
public sealed record VideoPreviewProgress(string Message, long NetworkBytes, PreviewFrame? Frame = null);

public sealed class VideoPreview(string ffmpegPath, Action<string>? diagnostics = null)
{
    public const int FrameCount = 6;
    public static bool IsCandidate(string name) => new[] { ".mp4", ".mkv", ".webm", ".mov", ".m4v", ".avi", ".ts", ".mts", ".m2ts", ".wmv", ".flv", ".mpg", ".mpeg", ".ogv" }
        .Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
    public async Task<VideoPreviewResult> CreateAsync(MegaRangeReader reader, IProgress<VideoPreviewProgress>? progress, CancellationToken ct)
    {
        if (!File.Exists(ffmpegPath)) throw new IOException("缺少视频预览组件，请使用包含 media/ffmpeg.exe 的完整便携包。");
        using var total = CancellationTokenSource.CreateLinkedTokenSource(ct); total.CancelAfter(TimeSpan.FromSeconds(180));
        reader.SessionToken = total.Token;
        VideoPreviewResult result;
        try { result = await CreateCoreAsync(reader, progress, total.Token); }
        finally { await total.CancelAsync(); await reader.DrainAsync(); }
        return result with { NetworkBytes = reader.NetworkBytes };
    }
    private async Task<VideoPreviewResult> CreateCoreAsync(MegaRangeReader reader, IProgress<VideoPreviewProgress>? progress, CancellationToken ct)
    {
        progress?.Report(new("正在读取视频索引与时长…", reader.NetworkBytes));
        var layout = await Mp4PreviewLayout.CreateAsync(reader, ct);
        double duration;
        {
            await using var metadataServer = new PreviewHttpServer(reader, ct, layout, (start, end) => diagnostics?.Invoke($"metadata range {start}-{end}"));
            var metadata = await ExecuteAsync(InputArguments().Append("-i").Append(metadataServer.Uri.AbsoluteUri), false, ct);
            if (metadataServer.LastError is { } metaError) throw metaError;
            if (!Regex.IsMatch(metadata.Error, @"Stream #.*Video:", RegexOptions.CultureInvariant)) throw new IOException("此文件没有可解码的视频画面，或视频格式不受支持。");
            var match = Regex.Match(metadata.Error, @"Duration:\s*(\d+):(\d{2}):(\d{2}(?:\.\d+)?)", RegexOptions.CultureInvariant);
            if (!match.Success) throw new IOException("未能读取视频时长或索引。此文件可能不支持少量片段预览，可以直接下载。");
            duration = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * 3600 + double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) * 60 + double.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
            if (!double.IsFinite(duration) || duration <= 0 || duration > TimeSpan.MaxValue.TotalSeconds) throw new IOException("视频时长无效。");
        }
        var fractions = new[] { .05, .23, .41, .59, .77, .95 };
        var frames = new PreviewFrame?[FrameCount]; var completed = 0;
        await Parallel.ForEachAsync(Enumerable.Range(0, FrameCount), new ParallelOptions { MaxDegreeOfParallelism = Math.Min(FrameCount, reader.ConnectionLimit), CancellationToken = ct }, async (index, token) =>
        {
            await using var server = new PreviewHttpServer(reader, token, layout, (start, end) => diagnostics?.Invoke($"frame {index} range {start}-{end}"));
            var seconds = duration * fractions[index]; PreviewFrame frame;
            progress?.Report(new($"正在生成第 {index + 1} / 6 张截图…", reader.NetworkBytes));
            try
            {
                var args = InputArguments().Concat(new[] { "-ss", seconds.ToString("0.###", CultureInfo.InvariantCulture), "-i", server.Uri.AbsoluteUri,
                    "-map", "0:v:0", "-frames:v", "1", "-an", "-sn", "-dn", "-vf", "scale=480:270:force_original_aspect_ratio=decrease",
                    "-threads", "2", "-filter_threads", "1", "-c:v", "mjpeg", "-q:v", "3", "-f", "image2pipe", "pipe:1" });
                var result = await ExecuteAsync(args, true, token);
                if (server.LastError is { } error) throw error;
                if (result.Code != 0 || result.Output.Length < 4 || result.Output[0] != 0xFF || result.Output[1] != 0xD8) throw new IOException("此位置未能解码，可能缺少可用关键帧。");
                frame = new(seconds, result.Output);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception e) when (e is not MegaException { Quota: true })
            { frame = new(seconds, null, e is PreviewLimitException ? e.Message : "此位置未能生成截图（格式、索引、网络或读取上限）。"); }
            frames[index] = frame;
            progress?.Report(new($"已处理 {Interlocked.Increment(ref completed)} / 6 个位置", reader.NetworkBytes, frame));
        });
        return new(duration, frames.Select(f => f!).ToArray(), reader.NetworkBytes);
    }
    private static IEnumerable<string> InputArguments() => new[] { "-hide_banner", "-nostdin", "-loglevel", "info", "-rw_timeout", "15000000",
        "-protocol_whitelist", "http,tcp", "-format_whitelist", "mov,matroska,webm,avi,mpegts,mpeg,asf,flv,ogg", "-probesize", "2097152", "-analyzeduration", "2000000",
        "-request_size", "262144", "-initial_request_size", "262144", "-multiple_requests", "1", "-short_seek_size", "262144", "-http_proxy", "" };
    private async Task<(int Code, byte[] Output, string Error)> ExecuteAsync(IEnumerable<string> args, bool image, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(40));
        var info = new ProcessStartInfo(ffmpegPath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        // Loopback HTTP must bypass environment proxies, regardless of the user's remote MEGA proxy.
        foreach (var key in new[] { "http_proxy", "https_proxy", "all_proxy", "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY" }) info.Environment.Remove(key);
        info.Environment["NO_PROXY"] = "127.0.0.1";
        using var process = Process.Start(info) ?? throw new IOException("无法启动视频预览组件。");
        using var kill = deadline.Token.Register(() => { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } });
        var output = ReadLimitedAsync(process.StandardOutput.BaseStream, image ? 4 * 1024 * 1024 : 64 * 1024, deadline.Token);
        var diagnosticId = Guid.NewGuid().ToString("N")[..8];
        var error = ReadLimitedAsync(process.StandardError.BaseStream, 256 * 1024, deadline.Token,
            (bytes, count) => diagnostics?.Invoke(diagnosticId + " " + Encoding.UTF8.GetString(bytes, 0, count)));
        try
        {
            await Task.WhenAll(output, error, process.WaitForExitAsync(deadline.Token));
            return (process.ExitCode, await output, Encoding.UTF8.GetString(await error));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new TimeoutException("视频索引或片段读取超时，请检查网络后重试，或直接下载文件。"); }
        finally
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(CancellationToken.None); }
        }
    }
    private static async Task<byte[]> ReadLimitedAsync(Stream stream, int limit, CancellationToken ct, Action<byte[], int>? observed = null)
    {
        using var buffer = new MemoryStream(); var bytes = new byte[8192];
        while (true)
        {
            var count = await stream.ReadAsync(bytes, ct); if (count == 0) return buffer.ToArray();
            if (count > limit - buffer.Length) throw new IOException("视频预览组件返回的数据超过上限。");
            observed?.Invoke(bytes, count);
            await buffer.WriteAsync(bytes.AsMemory(0, count), ct);
        }
    }
}
