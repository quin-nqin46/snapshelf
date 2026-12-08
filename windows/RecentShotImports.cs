using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Clothesline;

/// Matching is limited to opposite sources within one collection window.
internal sealed class RecentShotImports
{
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(5);
    private readonly Dictionary<(string Digest, bool Clipboard), Entry> _entries = new();

    internal sealed record Entry(string Path, string ByteHash, long Timestamp);

    public Entry? Find(string digest, bool clipboard, long now)
    {
        foreach (var pair in _entries.ToArray())
        {
            if (now - pair.Value.Timestamp >= Window.TotalMilliseconds)
                _entries.Remove(pair.Key);
        }
        return _entries.GetValueOrDefault((digest, !clipboard));
    }

    public void Remember(string digest, bool clipboard, string path, string byteHash, long now) =>
        _entries[(digest, clipboard)] = new Entry(path, byteHash, now);

    public static string PixelDigest(int width, int height, ReadOnlySpan<byte> bgra)
    {
        Span<byte> dimensions = stackalloc byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(dimensions, width);
        BinaryPrimitives.WriteInt32LittleEndian(dimensions[4..], height);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(dimensions);
        hash.AppendData(bgra);
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
