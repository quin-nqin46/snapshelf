using System.IO;
using System.Text;

namespace Clothesline;

internal static class Log
{
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO", message);

    public static bool HadErrors { get; private set; }

    public static void Error(string message, string? root = null)
    {
        HadErrors = true;
        Write("ERROR", message, root);
    }

    private static void Write(string level, string message, string? root = null)
    {
        try
        {
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {message}{Environment.NewLine}";
            lock (Gate)
            {
                root ??= AppPaths.Root;
                Directory.CreateDirectory(root);
                File.AppendAllText(Path.Combine(root, "log.txt"), line, Encoding.UTF8);
            }
        }
        catch
        {
            // 日志写失败时不再抛，避免托盘进程因此退出。
        }
    }
}
