using System.IO;
using System.Text;

namespace Clothesline;

internal static class AtomicFile
{
    public static void WriteText(string path, string content) =>
        Write(path, file => file.Write(Encoding.UTF8.GetBytes(content)), overwrite: true);

    public static void Write(string path, Action<Stream> write, bool overwrite, LibraryWatchGuard? guard = null)
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, Path.GetRandomFileName());
        var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (file)
            {
                write(file);
                file.Flush(flushToDisk: true);
            }
            void Commit() => File.Move(temporary, path, overwrite);
            if (guard == null) Commit();
            else guard.Move(temporary, path, Commit);
        }
        catch
        {
            try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }
}
