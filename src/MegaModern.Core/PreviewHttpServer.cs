using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MegaModern.Core;

// Loopback-only seekable stream. The subprocess sees a random session path, never a MEGA URL or key.
internal sealed class PreviewHttpServer : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop;
    private readonly ConcurrentBag<Task> requests = [];
    private readonly Task accept;
    private readonly MegaRangeReader reader;
    private readonly Action<long, long>? observedRange;
    private readonly Mp4PreviewLayout? layout;
    public Uri Uri { get; }
    public Exception? LastError { get; private set; }
    public PreviewHttpServer(MegaRangeReader reader, CancellationToken ct, Mp4PreviewLayout? layout = null, Action<long, long>? observedRange = null)
    {
        this.reader = reader; this.layout = layout; this.observedRange = observedRange; stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        listener.Start();
        Uri = new($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/{Convert.ToHexString(RandomNumberGenerator.GetBytes(24))}/video");
        accept = AcceptAsync();
    }
    public void ResetError() => LastError = null;
    private async Task AcceptAsync()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(stop.Token);
                requests.Add(ServeAsync(client));
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }
    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            try
            {
                var stream = client.GetStream();
                using var lines = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                client.NoDelay = true;
                while (!stop.IsCancellationRequested)
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(25));
                    var first = await lines.ReadLineAsync(timeout.Token); if (first is null || first.Length > 4096) return;
                    var parts = first.Split(' ');
                    if (parts.Length != 3 || parts[1] != Uri.AbsolutePath || parts[0] is not ("GET" or "HEAD"))
                    { await HeaderAsync(stream, 404, 0, null, timeout.Token); return; }
                    string? range = null; var size = first.Length; var close = parts[2] != "HTTP/1.1";
                    while (await lines.ReadLineAsync(timeout.Token) is { Length: > 0 } line)
                    {
                        if ((size += line.Length) > 8192) return;
                        if (line.Equals("Connection: close", StringComparison.OrdinalIgnoreCase)) close = true;
                        if (line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase)) range = line[6..].Trim();
                    }
                    long start = 0, end = reader.Length - 1;
                    if (range is not null)
                    {
                        var match = Regex.Match(range, @"^bytes=(\d+)-(\d*)$", RegexOptions.CultureInvariant);
                        if (!match.Success || !long.TryParse(match.Groups[1].Value, out start) ||
                            match.Groups[2].Length > 0 && !long.TryParse(match.Groups[2].Value, out end) || start > end || start >= reader.Length)
                        { await HeaderAsync(stream, 416, 0, null, timeout.Token); return; }
                        end = Math.Min(end, reader.Length - 1);
                    }
                    observedRange?.Invoke(start, end);
                    await HeaderAsync(stream, range is null ? 200 : 206, end - start + 1,
                        range is null ? null : $"bytes {start}-{end}/{reader.Length}", timeout.Token, !close);
                    if (parts[0] == "HEAD") { if (close) return; continue; }
                    for (var position = start; position <= end;)
                    {
                        var length = (int)Math.Min(MegaRangeReader.BlockSize, end - position + 1);
                        byte[] bytes;
                        try { bytes = await reader.ReadAsync(position, length, timeout.Token); }
                        catch (Exception e) when (e is not OperationCanceledException || !stop.IsCancellationRequested) { LastError = e; return; }
                        layout?.Apply(position, bytes);
                        await stream.WriteAsync(bytes, timeout.Token); position += bytes.Length;
                    }
                    if (close) return;
                }

            }
            catch (Exception e) when (e is IOException or OperationCanceledException or SocketException or ObjectDisposedException) { }
        }
    }
    private static Task HeaderAsync(NetworkStream stream, int status, long length, string? range, CancellationToken ct, bool keepAlive = false)
    {
        var text = $"HTTP/1.1 {status} Response\r\nContent-Length: {length}\r\nAccept-Ranges: bytes\r\nContent-Type: application/octet-stream\r\nCache-Control: no-store\r\nConnection: {(keepAlive ? "keep-alive" : "close")}\r\n" +
            (range is null ? "" : $"Content-Range: {range}\r\n") + "\r\n";
        return stream.WriteAsync(Encoding.ASCII.GetBytes(text), ct).AsTask();
    }
    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync(); listener.Stop(); await accept;
        await Task.WhenAll(requests); stop.Dispose();
    }
}
