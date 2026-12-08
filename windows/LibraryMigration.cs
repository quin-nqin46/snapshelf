using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Clothesline;

internal sealed class LibraryMigration
{
    public enum Phase { Copy, Commit, Cleanup }
    public sealed record Fingerprint(long Length, string Sha256)
    {
        public static Fingerprint Read(string path)
        {
            LibraryPaths.RequireDirectPath(path);
            using var stream = File.OpenRead(path);
            return new Fingerprint(stream.Length, Convert.ToHexString(SHA256.HashData(stream)));
        }
    }

    public sealed record Entry(string Source, string Target, Fingerprint Content, DateTime CreationUtc, DateTime ModifiedUtc);
    public sealed record Journal(Guid Id, string SourceRoot, string TargetRoot, Phase Stage, List<Entry> Files);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path;

    public LibraryMigration(string path) => _path = path;

    public bool Pending => LibraryPaths.TryAttributes(_path) != null;

    public static string Preflight(string oldRoot, string newRoot)
    {
        var source = LibraryPaths.Normalize(oldRoot);
        var target = LibraryPaths.Normalize(newRoot);
        ValidateRoots(source, target);
        LibraryPaths.RequireWritableDirectory(target);
        return target;
    }

    private static void ValidateRoots(string source, string target)
    {
        if (LibraryPaths.Same(source, target) || LibraryPaths.IsBelow(target, source) || LibraryPaths.IsBelow(source, target))
            throw new IOException("新旧图库位置必须分开，且不能互相包含");
        LibraryPaths.RequireDirectPath(source);
        LibraryPaths.RequireDirectPath(target);
    }

    public Journal Begin(string sourceRoot, string targetRoot, IEnumerable<Entry> entries)
    {
        if (Pending) throw new IOException("已有迁移等待恢复");
        var journal = new Journal(Guid.NewGuid(), LibraryPaths.Normalize(sourceRoot),
            LibraryPaths.Normalize(targetRoot), Phase.Copy, entries.ToList());
        Validate(journal);
        Save(journal);
        return journal;
    }

    public Journal Read()
    {
        LibraryPaths.RequireDirectPath(_path);
        var journal = JsonSerializer.Deserialize<Journal>(File.ReadAllText(_path))
            ?? throw new IOException("图库迁移日志为空");
        Validate(journal);
        return journal;
    }

    private static void Validate(Journal journal)
    {
        if (journal.Id == Guid.Empty || !Enum.IsDefined(journal.Stage) || journal.Files == null
            || !Path.IsPathFullyQualified(journal.SourceRoot) || !Path.IsPathFullyQualified(journal.TargetRoot)
            || !LibraryPaths.Same(LibraryPaths.Normalize(journal.SourceRoot), journal.SourceRoot)
            || !LibraryPaths.Same(LibraryPaths.Normalize(journal.TargetRoot), journal.TargetRoot))
            throw new IOException("图库迁移日志无效");
        ValidateRoots(journal.SourceRoot, journal.TargetRoot);
        var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in journal.Files)
        {
            if (entry == null || entry.Content == null || entry.Content.Length < 0
                || entry.Content.Sha256 is not { Length: 64 }
                || !LibraryPaths.Same(LibraryPaths.Normalize(entry.Source), entry.Source)
                || !LibraryPaths.Same(LibraryPaths.Normalize(entry.Target), entry.Target)
                || !LibraryPaths.HasOwnedName(entry.Source, journal.SourceRoot)
                || !LibraryPaths.HasOwnedName(entry.Target, journal.TargetRoot)
                || !sources.Add(entry.Source) || !targets.Add(entry.Target))
                throw new IOException("图库迁移日志中的文件映射无效");
        }
    }

    public void Replay(Journal journal, Action<Journal> commit, Action<string> sourceChanged)
    {
        if (journal.Stage == Phase.Copy)
        {
            foreach (var entry in journal.Files) Copy(journal.Id, entry);
            journal = journal with { Stage = Phase.Commit };
            Save(journal);
        }

        // 即使应用在写完状态或设置后退出，仍可重复提交相同映射。
        foreach (var entry in journal.Files) Verify(entry.Target, entry.Content);
        if (journal.Stage == Phase.Commit)
        {
            commit(journal);
            journal = journal with { Stage = Phase.Cleanup };
            Save(journal);
        }

        foreach (var entry in journal.Files)
        {
            LibraryPaths.RequireDirectPath(entry.Source);
            if (LibraryPaths.TryAttributes(entry.Source) == null) continue;
            Verify(entry.Target, entry.Content);
            if (Fingerprint.Read(entry.Source) != entry.Content)
            {
                sourceChanged(entry.Source);
                continue;
            }
            File.Delete(entry.Source);
        }
        File.Delete(_path);
    }

    private void Save(Journal journal) => AtomicFile.WriteText(_path, JsonSerializer.Serialize(journal, Json));

    private static void Copy(Guid id, Entry entry)
    {
        Verify(entry.Source, entry.Content);
        LibraryPaths.RequireDirectPath(entry.Target);
        var temporary = entry.Target + ".xitu-" + id.ToString("N") + ".tmp";
        LibraryPaths.RequireDirectPath(temporary);
        if (LibraryPaths.TryAttributes(temporary) != null) File.Delete(temporary);
        if (LibraryPaths.TryAttributes(entry.Target) != null)
        {
            Verify(entry.Target, entry.Content);
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(entry.Target)!);
        LibraryPaths.RequireDirectPath(entry.Target);
        using (var source = File.OpenRead(entry.Source))
        using (var copy = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            source.CopyTo(copy);
            copy.Flush(flushToDisk: true);
        }
        Verify(temporary, entry.Content);
        File.SetCreationTimeUtc(temporary, entry.CreationUtc);
        File.SetLastWriteTimeUtc(temporary, entry.ModifiedUtc);
        File.Move(temporary, entry.Target);
    }

    private static void Verify(string path, Fingerprint expected)
    {
        if (Fingerprint.Read(path) != expected) throw new IOException("图库迁移文件校验失败：" + path);
    }
}
