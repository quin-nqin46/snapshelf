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

    internal static bool IsLibraryFolderPath(string fullPath, string normalizedRoot)
    {
        if (Same(fullPath, normalizedRoot)) return true;
        var parent = Path.GetDirectoryName(fullPath);
        return parent != null
            && Same(parent, normalizedRoot)
            && IsLibraryFolder(Path.GetFileName(fullPath));
    }

    // NTFS also reports a parent LastWrite change for each child write.
    internal static bool ShouldQueueEvent(WatcherChangeTypes change, string path) =>
        change != WatcherChangeTypes.Changed || NamePattern.IsMatch(Path.GetFileName(path));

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

    public static bool IsOwnedLeaf(string path) => IsOwnedLeaf(path, TryAttributes);

    internal static bool IsOwnedLeaf(string path, Func<string, FileAttributes?> getAttributes)
    {
        try
        {
            if (!NamePattern.IsMatch(Path.GetFileName(path))) return false;
            return getAttributes(path) is FileAttributes attributes && IsRegularFile(attributes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsRegularFile(FileAttributes attributes) =>
        (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;

    public static IEnumerable<string> OwnedFiles(string root) => OwnedFileInfos(root).Select(file => file.FullName);

    internal static IEnumerable<string> OwnedFiles(string root, Func<string, FileAttributes?> getAttributes) =>
        OwnedFileInfos(root, getAttributes).Select(file => file.FullName);

    internal static IEnumerable<FileInfo> OwnedFileInfos(string root, Func<string, FileAttributes?>? inspect = null)
    {
        Func<string, FileAttributes?> getAttributes = inspect ?? TryAttributes;
        if (!Directory.Exists(root)) yield break;
        IEnumerable<string> dirs;
        try
        {
            root = Normalize(root);
            if (HasReparsePoint(root, getAttributes)) yield break;
            dirs = Directory.GetDirectories(root);
        }
        catch { yield break; }
        foreach (var dir in dirs)
        {
            if (!IsLibraryFolder(Path.GetFileName(dir))) continue;
            IEnumerator<FileInfo> files;
            try
            {
                if (getAttributes(dir) is not FileAttributes dirAttrs
                    || (dirAttrs & FileAttributes.Directory) == 0
                    || (dirAttrs & FileAttributes.ReparsePoint) != 0)
                    continue;
                files = new DirectoryInfo(dir).EnumerateFiles("*.png").GetEnumerator();
            }
            catch { continue; }
            using (files)
            {
                while (true)
                {
                    FileInfo file;
                    try
                    {
                        if (!files.MoveNext()) break;
                        file = files.Current;
                        if (inspect != null ? !IsOwnedLeaf(file.FullName, inspect)
                            : !NamePattern.IsMatch(file.Name) || !IsRegularFile(file.Attributes))
                            continue;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { break; }
                    yield return file;
                }
            }
        }
    }

    public static FileAttributes? TryAttributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public static bool HasReparsePoint(string path) => HasReparsePoint(path, TryAttributes);

    internal static bool HasReparsePoint(string path, Func<string, FileAttributes?> getAttributes)
    {
        for (string? current = path; current != null; current = Path.GetDirectoryName(current))
        {
            if (getAttributes(current) is FileAttributes attributes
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
