using System.IO;

namespace Clothesline;

internal static class AppPaths
{
    public static string UserRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Xitu");

    public static string Root => DiagnosticRoot ?? UserRoot;
    public static string? DiagnosticRoot { get; private set; }

    public static void StartDiagnostics()
    {
        // CI 可指定临时目录的父目录。每次仍单独创建一个空目录。
        var parent = Environment.GetEnvironmentVariable("XITU_DIAGNOSTIC_TEMP");
        if (string.IsNullOrWhiteSpace(parent)) parent = Path.GetTempPath();
        parent = ValidateDiagnosticPath(parent);
        Directory.CreateDirectory(parent);
        DiagnosticRoot = Directory.CreateDirectory(
            Path.Combine(parent, "Xitu-diagnostic-" + Guid.NewGuid().ToString("N"))).FullName;
    }

    public static string ValidateDiagnosticPath(string path)
    {
        var full = LibraryPaths.Normalize(path);
        var user = LibraryPaths.Normalize(UserRoot);
        if (LibraryPaths.Same(full, user) || LibraryPaths.IsBelow(full, user))
            throw new IOException("诊断输出目录不能使用系图的用户数据目录");
        LibraryPaths.RequireDirectPath(full);
        return full;
    }

    public static string StateFile => Path.Combine(Root, "state.json");
    public static string SettingsFile => Path.Combine(Root, "settings.json");
    public static string HashIndexFile => Path.Combine(Root, "hash-index.json");

    /// 剪贴板位图推迟落盘后写到这里。目录在第一次写入时创建。
    public static string Inbox => Path.Combine(Root, "Inbox");
}
