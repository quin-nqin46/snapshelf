using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using ComTypes = System.Runtime.InteropServices.ComTypes;
using Xunit;

namespace Clothesline.Tests;

public sealed class ImageLimitsTests : IDisposable
{
    private readonly string _sandbox = Directory.CreateTempSubdirectory("xitu-image-limits-").FullName;

    public void Dispose() => Directory.Delete(_sandbox, recursive: true);

    [Fact]
    public void SharedConstantsMatchExpectedBounds()
    {
        Assert.Equal(30 * 1024 * 1024, ImageLimits.MaxEncodedBytes);
        Assert.Equal(32_768, ImageLimits.MaxPixelDimension);
        Assert.Equal(100_000_000L, ImageLimits.MaxTotalPixels);
    }

    [Fact]
    public void OnlyOversizedInputIsALimitViolation()
    {
        Assert.Throws<InvalidDataException>(() => ImageLimits.EnsureValidByteCount(0));
        ImageLimits.EnsureValidByteCount(ImageLimits.MaxEncodedBytes);
        Assert.Throws<ImageLimitExceededException>(() => ImageLimits.EnsureValidByteCount(ImageLimits.MaxEncodedBytes + 1L));
    }

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(1920, 1080, true)]
    [InlineData(7680, 4320, true)]    // Dual 4K = 33.2M pixels
    [InlineData(10_000, 10_000, true)] // Exact 100M pixels
    [InlineData(1920, 20_000, true)]
    [InlineData(32_768, 3_051, true)]
    [InlineData(0, 100, false)]
    [InlineData(100, 0, false)]
    [InlineData(-1, 100, false)]
    [InlineData(32_769, 1, false)]     // Exceeds max single axis
    [InlineData(1, 32_769, false)]     // Exceeds max single axis
    [InlineData(10_001, 10_001, false)]
    [InlineData(32_768, 3_052, false)]
    [InlineData(20_000, 20_000, false)]
    public void DimensionLimitsAllowMultiMonitorShotsAndRejectOversized(int width, int height, bool expected)
    {
        Assert.Equal(expected, ImageLimits.IsValidDimensions(width, height));
        if (expected)
        {
            ImageLimits.EnsureValidDimensions(width, height);
        }
        else if (width <= 0 || height <= 0)
        {
            Assert.Throws<InvalidDataException>(() => ImageLimits.EnsureValidDimensions(width, height));
        }
        else
        {
            Assert.Throws<ImageLimitExceededException>(() => ImageLimits.EnsureValidDimensions(width, height));
        }
    }

    [Fact]
    public void CraftedCompressed20000x20000PngIsRejectedDuringHeaderInspection()
    {
        // 1-bit grayscale 20000x20000 PNG compresses well below 30 MiB,
        // so it must be rejected by header dimensions rather than byte cap.
        var png = BuildCompressedPng(20_000, 20_000);
        Assert.True(ImageLimits.IsValidByteCount(png.Length));
        Assert.True(ImageLimits.TryReadPngDimensions(png, out var width, out var height));
        Assert.Equal(20_000, width);
        Assert.Equal(20_000, height);
        Assert.False(ImageLimits.IsValidDimensions(width, height));
        Assert.Throws<ImageLimitExceededException>(() => ImageLimits.EnsureValidDimensions(width, height));
    }

    [Fact]
    public void NormalPngPassesHeaderInspection()
    {
        var png = BuildCompressedPng(1920, 1080);
        Assert.True(ImageLimits.IsValidByteCount(png.Length));
        Assert.True(ImageLimits.TryReadPngDimensions(png, out var width, out var height));
        Assert.Equal(1920, width);
        Assert.Equal(1080, height);
        Assert.True(ImageLimits.IsValidDimensions(width, height));
    }

    [Fact]
    public void ReadComStreamReadsUpToExactLimit()
    {
        var payload = new byte[128];
        for (var i = 0; i < payload.Length; i++) payload[i] = (byte)(i & 0xFF);

        var exact = ImageLimits.ReadComStream(new FakeComStream(payload), maxBytes: 128);
        Assert.Equal(payload, exact);

        var under = ImageLimits.ReadComStream(new FakeComStream(payload), maxBytes: 256);
        Assert.Equal(payload, under);

        var empty = ImageLimits.ReadComStream(new FakeComStream(Array.Empty<byte>()), maxBytes: 128);
        Assert.Null(empty);
    }

    [Fact]
    public void ReadComStreamAbortsImmediatelyWhenExceedingLimit()
    {
        // Stream claims 50 MiB total; cap is 128 KiB. Must abort right after 128 KiB + 1 byte.
        var stream = new RepeatingComStream(totalBytes: 50L * 1024 * 1024);
        const int limit = 128 * 1024;

        var result = ImageLimits.ReadComStream(stream, maxBytes: limit);

        Assert.Null(result);
        Assert.Equal(limit + 1, stream.TotalRead);
    }

    [Fact]
    public void ReadHGlobalRejectsZeroOversizedAndUIntPtrOverflowWithoutLocking()
    {
        var locked = false;
        var unlocked = false;
        IntPtr Lock(IntPtr _) { locked = true; return new IntPtr(1); }
        bool Unlock(IntPtr _) { unlocked = true; return true; }

        // Null handle
        Assert.Null(ImageLimits.ReadHGlobal(IntPtr.Zero, _ => (UIntPtr)16, Lock, Unlock));
        Assert.False(locked);
        Assert.False(unlocked);

        // Zero size
        Assert.Null(ImageLimits.ReadHGlobal(new IntPtr(1), _ => UIntPtr.Zero, Lock, Unlock));
        Assert.False(locked);
        Assert.False(unlocked);

        // 1 byte over 30 MiB
        Assert.Null(ImageLimits.ReadHGlobal(new IntPtr(1), _ => (UIntPtr)(ImageLimits.MaxEncodedBytes + 1), Lock, Unlock));
        Assert.False(locked);
        Assert.False(unlocked);

        // 64-bit size > int.MaxValue that would truncate to 16 if cast to int
        if (UIntPtr.Size == 8)
        {
            var truncatedIfCastToInt = new UIntPtr(0x1_0000_0010UL);
            Assert.Null(ImageLimits.ReadHGlobal(new IntPtr(1), _ => truncatedIfCastToInt, Lock, Unlock));
            Assert.False(locked);
            Assert.False(unlocked);
        }
    }

    [Fact]
    public void ReadHGlobalHandlesFailedGlobalLockWithoutCopyOrUnlock()
    {
        var unlockCalls = 0;
        var result = ImageLimits.ReadHGlobal(
            new IntPtr(42),
            _ => (UIntPtr)64,
            _ => IntPtr.Zero,
            _ => { unlockCalls++; return true; });

        Assert.Null(result);
        Assert.Equal(0, unlockCalls);
    }

    [Fact]
    public void ReadHGlobalCopiesValidBufferAndUnlocks()
    {
        var expected = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        var native = Marshal.AllocHGlobal(expected.Length);
        var unlockCalls = 0;
        try
        {
            Marshal.Copy(expected, 0, native, expected.Length);
            var actual = ImageLimits.ReadHGlobal(
                native,
                _ => (UIntPtr)expected.Length,
                h => h,
                _ => { unlockCalls++; return true; });

            Assert.Equal(expected, actual);
            Assert.Equal(1, unlockCalls);
        }
        finally
        {
            Marshal.FreeHGlobal(native);
        }
    }

    [Fact]
    public void ReadBoundedMemoryStreamEnforcesCap()
    {
        using var empty = new MemoryStream();
        Assert.Null(ImageLimits.ReadBoundedMemoryStream(empty, maxBytes: 16));

        using var valid = new MemoryStream(new byte[] { 10, 20, 30 });
        Assert.Equal(new byte[] { 10, 20, 30 }, ImageLimits.ReadBoundedMemoryStream(valid, maxBytes: 3));

        using var oversized = new MemoryStream(new byte[] { 10, 20, 30, 40 });
        Assert.Null(ImageLimits.ReadBoundedMemoryStream(oversized, maxBytes: 3));
    }

    [Fact]
    public void ReadBoundedFileCanRetryWhileWriterRemainsOpen()
    {
        var path = Path.Combine(_sandbox, "writing.bin");
        using var writer = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        Assert.Throws<InvalidDataException>(() => ImageLimits.ReadBoundedFile(path));

        var expected = new byte[] { 1, 2, 3 };
        writer.Write(expected);
        writer.Flush();
        Assert.Equal(expected, ImageLimits.ReadBoundedFile(path));
    }

    [Fact]
    public void ReadBoundedFileRejectsEmptyAndOversizedFiles()
    {
        var validPath = Path.Combine(_sandbox, "ok.bin");
        var expected = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        File.WriteAllBytes(validPath, expected);
        Assert.Equal(expected, ImageLimits.ReadBoundedFile(validPath, maxBytes: 4));
        Assert.Throws<ImageLimitExceededException>(() => ImageLimits.ReadBoundedFile(validPath, maxBytes: 3));

        var emptyPath = Path.Combine(_sandbox, "empty.bin");
        File.WriteAllBytes(emptyPath, Array.Empty<byte>());
        Assert.Throws<InvalidDataException>(() => ImageLimits.ReadBoundedFile(emptyPath));

        // File > 30 MiB rejected before reading full contents.
        var hugePath = Path.Combine(_sandbox, "huge.bin");
        using (var fs = new FileStream(hugePath, FileMode.Create, FileAccess.Write))
            fs.SetLength(ImageLimits.MaxEncodedBytes + 1L);
        Assert.Throws<ImageLimitExceededException>(() => ImageLimits.ReadBoundedFile(hugePath));
    }

    /// Builds a valid minimal 1-bit grayscale compressed PNG with the requested dimensions.
    private static byte[] BuildCompressedPng(int width, int height)
    {
        using var ms = new MemoryStream();
        // PNG signature
        ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

        // IHDR: width, height, bit depth=1, color type=0 (grayscale), compression=0, filter=0, interlace=0
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0, 4), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4, 4), (uint)height);
        ihdr[8] = 1;
        ihdr[9] = 0;
        WriteChunk(ms, "IHDR", ihdr);

        // IDAT: zlib-compressed scanlines (1 filter byte + ceil(width/8) zero bytes per row)
        var rowBytes = 1 + (width + 7) / 8;
        var row = new byte[rowBytes];
        using var idatStream = new MemoryStream();
        using (var zlib = new ZLibStream(idatStream, CompressionLevel.Fastest, leaveOpen: true))
        {
            for (var y = 0; y < height; y++)
                zlib.Write(row, 0, row.Length);
        }
        WriteChunk(ms, "IDAT", idatStream.ToArray());

        // IEND
        WriteChunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    private static void WriteChunk(Stream output, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(len, (uint)data.Length);
        output.Write(len);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        output.Write(typeBytes);
        output.Write(data);
        Span<byte> crc = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32(typeBytes, data));
        output.Write(crc);
    }

    private static uint Crc32(byte[] type, byte[] data)
    {
        var crc = 0xFFFF_FFFFu;
        crc = UpdateCrc(crc, type);
        crc = UpdateCrc(crc, data);
        return crc ^ 0xFFFF_FFFFu;
    }

    private static uint UpdateCrc(uint crc, byte[] bytes)
    {
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB8_8320u : crc >> 1;
        }
        return crc;
    }

    private sealed class FakeComStream(byte[] data) : ComTypes.IStream
    {
        private int _pos;

        public void Read(byte[] pv, int cb, IntPtr pcbRead)
        {
            var count = Math.Min(cb, data.Length - _pos);
            if (count > 0)
            {
                Array.Copy(data, _pos, pv, 0, count);
                _pos += count;
            }
            if (pcbRead != IntPtr.Zero) Marshal.WriteInt32(pcbRead, count);
        }

        public void Write(byte[] pv, int cb, IntPtr pcbWritten) => throw new NotSupportedException();
        public void Seek(long dlibMove, int dwOrigin, IntPtr plibNewPosition) => throw new NotSupportedException();
        public void SetSize(long libNewSize) => throw new NotSupportedException();
        public void CopyTo(ComTypes.IStream pstm, long cb, IntPtr pcbRead, IntPtr pcbWritten) => throw new NotSupportedException();
        public void Commit(int grfCommitFlags) => throw new NotSupportedException();
        public void Revert() => throw new NotSupportedException();
        public void LockRegion(long libOffset, long cb, int dwLockType) => throw new NotSupportedException();
        public void UnlockRegion(long libOffset, long cb, int dwLockType) => throw new NotSupportedException();
        public void Stat(out ComTypes.STATSTG pstatstg, int grfStatFlag) => throw new NotSupportedException();
        public void Clone(out ComTypes.IStream ppstm) => throw new NotSupportedException();
    }

    private sealed class RepeatingComStream(long totalBytes) : ComTypes.IStream
    {
        public long TotalRead { get; private set; }

        public void Read(byte[] pv, int cb, IntPtr pcbRead)
        {
            var remaining = totalBytes - TotalRead;
            var count = (int)Math.Min(cb, remaining);
            if (count > 0)
            {
                Array.Fill(pv, (byte)0xAB, 0, count);
                TotalRead += count;
            }
            if (pcbRead != IntPtr.Zero) Marshal.WriteInt32(pcbRead, count);
        }

        public void Write(byte[] pv, int cb, IntPtr pcbWritten) => throw new NotSupportedException();
        public void Seek(long dlibMove, int dwOrigin, IntPtr plibNewPosition) => throw new NotSupportedException();
        public void SetSize(long libNewSize) => throw new NotSupportedException();
        public void CopyTo(ComTypes.IStream pstm, long cb, IntPtr pcbRead, IntPtr pcbWritten) => throw new NotSupportedException();
        public void Commit(int grfCommitFlags) => throw new NotSupportedException();
        public void Revert() => throw new NotSupportedException();
        public void LockRegion(long libOffset, long cb, int dwLockType) => throw new NotSupportedException();
        public void UnlockRegion(long libOffset, long cb, int dwLockType) => throw new NotSupportedException();
        public void Stat(out ComTypes.STATSTG pstatstg, int grfStatFlag) => throw new NotSupportedException();
        public void Clone(out ComTypes.IStream ppstm) => throw new NotSupportedException();
    }
}
