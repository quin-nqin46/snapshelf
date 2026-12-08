using System.IO;
using System.Text.RegularExpressions;

namespace Clothesline;

internal static class LibraryPaths
{
    public const string FavoritesName = "收藏";
    internal static readonly Regex NamePattern = new(
        @"^(截图|剪贴板|拖入|文件|其他)_(\d{8})_(\d{6})(?:_(\d+))?\.png\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex MonthFolder = new(@"^\d{4}-\d{2}\z", RegexOptions.CultureInvariant);

    public static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new IOException("图库路径不能为空");
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full)!;
        full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (full.Length < root.Length) full = root;
        if (full.StartsWith(@"\\?\", StringComparison.Ordinal) || full.StartsWith(@"\\.\", StringComparison.Ordinal))
            throw new IOException("图库路径必须使用普通文件系统路径");
        var relative = full[root.Length..];
        if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(part => part.EndsWith('.') || part.EndsWith(' ') || part.Contains(':')))
            throw new IOException("图库路径包含有歧义的目录名");
        return full;
    }

    public static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public static bool IsBelow(string path, string root)
    {
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        return path.Length > root.Length && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsLibraryFolder(string name) => name == FavoritesName || MonthFolder.IsMatch(name);

    public static bool HasOwnedName(string path, string root)
    {
        var dir = Path.GetDirectoryName(path);
        return dir != null && NamePattern.IsMatch(Path.GetFileName(path))
            && IsLibraryFolder(Path.GetFileName(dir))
            && Same(Path.GetDirectoryName(dir) ?? "", root);
    }

    public static bool IsOwned(string path, string root)
    {
        try
        {
            var full = Normalize(path);
            return HasOwnedName(full, Normalize(root))
                && TryAttributes(full) is FileAttributes attributes
                && (attributes & FileAttributes.Directory) == 0
                && !HasReparsePoint(full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public static FileAttributes? TryAttributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public static bool HasReparsePoint(string path)
    {
        for (string? current = path; current != null; current = Path.GetDirectoryName(current))
        {
            if (TryAttributes(current) is FileAttributes attributes
                && (attributes & FileAttributes.ReparsePoint) != 0)
                return true;
        }
        return false;
    }

    public static void RequireDirectPath(string path)
    {
        if (HasReparsePoint(path)) throw new IOException("路径含有符号链接或目录联接：" + path);
    }

    public static void RequireWritableDirectory(string path)
    {
        RequireDirectPath(path);
        Directory.CreateDirectory(path);
        RequireDirectPath(path);
        using var probe = new FileStream(Path.Combine(path, Path.GetRandomFileName()), FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 4096, FileOptions.DeleteOnClose);
        probe.WriteByte(0);
        probe.Flush(flushToDisk: true);
    }
}
