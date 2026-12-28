namespace MegaModern.Core;

public static class SafePaths
{
    public static string FileName(string name)
    {
        var invalid = "<>:\"/\\|?*";
        var clean = string.Concat(name.Select(c => c < 32 || invalid.Contains(c) ? '_' : c)).Trim().TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(clean) || clean is "." or "..") clean = "未命名文件";
        var stem = clean.Split('.')[0];
        if (new[] { "CON", "PRN", "AUX", "NUL", "CLOCK$", "CONIN$", "CONOUT$" }.Contains(stem, StringComparer.OrdinalIgnoreCase) ||
            System.Text.RegularExpressions.Regex.IsMatch(stem, @"^(COM|LPT)[1-9¹²³]$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            clean = "_" + clean;
        return clean.Length > 180 ? clean[..160] + Path.GetExtension(clean)[..Math.Min(Path.GetExtension(clean).Length, 20)] : clean;
    }

    public static string Under(string root, string? directory, string name)
    {
        var basePath = Path.GetFullPath(root);
        var parts = (directory ?? "").Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Select(FileName);
        var result = Path.GetFullPath(Path.Combine(new[] { basePath }.Concat(parts).Append(FileName(name)).ToArray()));
        if (!result.StartsWith(basePath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("文件路径超出下载目录。");
        return result;
    }

    public static string Unique(string path, ISet<string>? reserved = null)
    {
        var directory = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        var candidate = path;
        for (var n = 1; File.Exists(candidate) || Directory.Exists(candidate) || reserved?.Contains(candidate) == true; n++)
            candidate = Path.Combine(directory, $"{stem} ({n}){extension}");
        return candidate;
    }
}
