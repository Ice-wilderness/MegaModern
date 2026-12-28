using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using MegaModern.Core;

namespace MegaModern.App;

public sealed class AppStore(string? root = null)
{
    public string Root { get; } = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MegaModern");
    private readonly SemaphoreSlim writes = new(1, 1);
    public async Task<AppSettings> LoadSettingsAsync()
    {
        var path = Path.Combine(Root, "settings.json");
        if (!File.Exists(path)) return new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "MegaModern"));
        var settings = JsonSerializer.Deserialize<AppSettings>(await File.ReadAllBytesAsync(path)) ?? throw new IOException("设置文件为空。");
        if (string.IsNullOrWhiteSpace(settings.DownloadDirectory) || settings.ParallelFiles is < 1 or > 5 || settings.Connections is < 1 or > 8 || settings.SpeedLimitKB < 0 ||
            !Enum.IsDefined(settings.Theme) || !Enum.IsDefined(settings.CloseAction) || !Enum.IsDefined(settings.QueueDensity) ||
            settings.WindowWidth is < 940 or > 7680 || settings.WindowHeight is < 650 or > 4320 ||
            settings.AddWindowWidth is < 940 or > 7680 || settings.AddWindowHeight is < 700 or > 4320 || settings.PreviewConcurrency is < 1 or > 8 || settings.PreviewConnections is < 1 or > 8)
            throw new IOException("设置文件内容无效，请在设置中重新保存。");
        return settings;
    }
    public async Task<List<SavedTransfer>> LoadQueueAsync()
    {
        var path = Path.Combine(Root, "queue.dat");
        if (!File.Exists(path)) return [];
        return JsonSerializer.Deserialize<List<SavedTransfer>>(WindowsProtection.Transform(await File.ReadAllBytesAsync(path), protect: false)) ?? throw new IOException("队列文件为空。");
    }
    public async Task SaveSettingsAsync(AppSettings settings)
    {
        var path = Path.Combine(Root, "settings.json");
        if (File.Exists(path)) File.Copy(path, Path.Combine(Root, "settings.backup.json"), overwrite: true);
        await AtomicFile.WriteJsonAsync(path, settings);
    }
    public async Task SaveQueueAsync(IEnumerable<TransferItem> items)
    {
        // Snapshot on the UI thread before awaiting. Share links and keys are encrypted for this Windows user.
        var data = items.Select((t, i) => new SavedTransfer(t.Id, t.Remote, t.Destination, t.Added, t.State, t.Completed, t.Error, t.BatchId, t.BatchTitle, i)).ToArray();
        var bytes = WindowsProtection.Transform(JsonSerializer.SerializeToUtf8Bytes(data), protect: true);
        await writes.WaitAsync();
        try
        {
            var path = Path.Combine(Root, "queue.dat");
            if (File.Exists(path)) File.Copy(path, Path.Combine(Root, "queue.backup.dat"), overwrite: true);
            await AtomicFile.WriteBytesAsync(path, bytes);
        }
        finally { writes.Release(); }
    }
}

internal static class WindowsProtection
{
    [StructLayout(LayoutKind.Sequential)] private struct Blob { public int Length; public IntPtr Data; }
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CryptProtectData(ref Blob input, string description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
    public static byte[] Transform(byte[] bytes, bool protect)
    {
        var input = new Blob { Length = bytes.Length, Data = Marshal.AllocHGlobal(bytes.Length) };
        var output = new Blob();
        try
        {
            Marshal.Copy(bytes, 0, input.Data, bytes.Length);
            var success = protect ? CryptProtectData(ref input, "MegaModern 下载队列", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output);
            if (!success) throw new CryptographicException(Marshal.GetLastWin32Error());
            var result = new byte[output.Length]; Marshal.Copy(output.Data, result, 0, result.Length); return result;
        }
        finally { Marshal.FreeHGlobal(input.Data); if (output.Data != IntPtr.Zero) LocalFree(output.Data); }
    }
}
