using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace Clothesline;

internal sealed class ImageLimitExceededException(string message) : IOException(message) { }

/// Windows 侧图片导入的共享字节数与像素尺寸上限，不依赖 WPF/Win32，方便在 Linux/Windows 上直接单测。
internal static class ImageLimits
{
    /// 外部编码图片的输入字节上限（30 MiB），与 Linux 端 linux/xitu_helper.py 的 FETCH_MAX 保持一致。
    public const int MaxEncodedBytes = 30 * 1024 * 1024;

    /// 单边像素上限（支持长滚动截图和多屏截图）。
    public const int MaxPixelDimension = 32_768;

    /// 总像素上限（1 亿像素；双 4K 为 33.2M 像素）。
    public const long MaxTotalPixels = 100_000_000L;

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static bool IsValidByteCount(long length, long maxBytes = MaxEncodedBytes) =>
        length > 0 && length <= maxBytes;

    public static bool IsValidByteCount(ulong length, ulong maxBytes = MaxEncodedBytes) =>
        length > 0 && length <= maxBytes;

    public static void EnsureValidByteCount(long length, long maxBytes = MaxEncodedBytes)
    {
        if (length <= 0)
            throw new InvalidDataException("图片内容为空");
        if (length > maxBytes)
            throw new ImageLimitExceededException($"图片大小 {length} 字节超出限制（最大 {maxBytes} 字节）");
    }

    public static bool IsValidDimensions(long width, long height, int maxDimension = MaxPixelDimension, long maxPixels = MaxTotalPixels)
    {
        if (width <= 0 || height <= 0) return false;
        if (width > maxDimension || height > maxDimension) return false;
        return width * height <= maxPixels;
    }

    public static void EnsureValidDimensions(long width, long height, int maxDimension = MaxPixelDimension, long maxPixels = MaxTotalPixels)
    {
        if (width <= 0 || height <= 0)
            throw new InvalidDataException($"无效的图片尺寸 {width}x{height}");
        if (!IsValidDimensions(width, height, maxDimension, maxPixels))
            throw new ImageLimitExceededException($"图片尺寸 {width}x{height} 超出限制（单边最大 {maxDimension}，总像素最大 {maxPixels}）");
    }

    /// 解析 PNG IHDR 头的宽高，不解码像素数据。
    public static bool TryReadPngDimensions(ReadOnlySpan<byte> bytes, out long width, out long height)
    {
        width = 0;
        height = 0;
        if (bytes.Length < 24) return false;
        if (!bytes[..8].SequenceEqual(PngSignature)) return false;
        // IHDR 块长度应为 13，类型为 "IHDR"。
        if (BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(8, 4)) != 13) return false;
        if (bytes[12] != (byte)'I' || bytes[13] != (byte)'H' || bytes[14] != (byte)'D' || bytes[15] != (byte)'R')
            return false;
        width = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(16, 4));
        height = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(20, 4));
        return true;
    }

    public static byte[]? ReadBoundedMemoryStream(MemoryStream stream, long maxBytes = MaxEncodedBytes)
    {
        if (!IsValidByteCount(stream.Length, maxBytes)) return null;
        return stream.ToArray();
    }

    /// 读取本地文件前先检查 FileInfo.Length，再通过有界流读取，避免一次性读入超大文件。
    public static byte[] ReadBoundedFile(string path, int maxBytes = MaxEncodedBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("文件不存在", path);
        EnsureValidByteCount(info.Length, maxBytes);

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        EnsureValidByteCount(stream.Length, maxBytes);

        using var output = new MemoryStream((int)Math.Min(stream.Length, maxBytes));
        var buffer = new byte[Math.Min(64 * 1024, maxBytes)];
        long total = 0;
        while (true)
        {
            var remaining = maxBytes - total;
            var toRead = (int)Math.Min(buffer.Length, remaining + 1);
            var read = stream.Read(buffer, 0, toRead);
            if (read <= 0) break;
            total += read;
            EnsureValidByteCount(total, maxBytes);
            output.Write(buffer, 0, read);
        }
        EnsureValidByteCount(output.Length, maxBytes);
        return output.ToArray();
    }

    /// 有界读取 COM IStream，超过上限立即中止，不让 MemoryStream 超出上限，且始终释放 readPtr。
    public static byte[]? ReadComStream(ComTypes.IStream stream, int maxBytes = MaxEncodedBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        using var output = new MemoryStream();
        var buffer = new byte[Math.Min(64 * 1024, maxBytes)];
        var readPtr = Marshal.AllocHGlobal(sizeof(int));
        long total = 0;
        try
        {
            while (true)
            {
                var remaining = maxBytes - total;
                var toRead = (int)Math.Min(buffer.Length, remaining + 1);
                Marshal.WriteInt32(readPtr, 0);
                stream.Read(buffer, toRead, readPtr);
                var read = Marshal.ReadInt32(readPtr);
                if (read <= 0) break;
                if (read > toRead) return null;
                total += read;
                if (total > maxBytes) return null;
                output.Write(buffer, 0, read);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(readPtr);
        }
        return output.Length > 0 ? output.ToArray() : null;
    }

    /// 有界读取 HGLOBAL：先按 ulong 比较 GlobalSize 与上限，再校验 GlobalLock 非空，仅在锁定成功时解锁。
    public static byte[]? ReadHGlobal(
        IntPtr handle,
        Func<IntPtr, UIntPtr> getSize,
        Func<IntPtr, IntPtr> lockHandle,
        Func<IntPtr, bool> unlockHandle,
        int maxBytes = MaxEncodedBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        if (handle == IntPtr.Zero) return null;
        var rawSize = getSize(handle).ToUInt64();
        if (!IsValidByteCount(rawSize, (ulong)maxBytes)) return null;
        var size = (int)rawSize;
        var ptr = lockHandle(handle);
        if (ptr == IntPtr.Zero) return null;
        try
        {
            var bytes = new byte[size];
            Marshal.Copy(ptr, bytes, 0, size);
            return bytes;
        }
        finally
        {
            unlockHandle(handle);
        }
    }
}
