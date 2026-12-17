using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ThixFlash.Core.Infrastructure.Disks;

/// <summary>
/// A whole drive as a stream (\\.\PhysicalDriveN opened without the cache, /dev/rdiskN). A raw device only takes reads and writes whose
/// position and length are whole sectors, from memory aligned to a page: every call goes through an aligned buffer of its own and must be
/// sector aligned (the callers write whole blocks: <see cref="Imaging.BlockCacheStream"/>, the raw copy pads its end).
/// </summary>
internal sealed unsafe class DeviceStream : Stream
{
    private const int BufferSize = 4 * 1024 * 1024;

    private readonly SafeFileHandle _handle;
    private readonly bool _canWrite;
    private readonly long _length;
    private readonly byte* _buffer;
    private long _position;
    private bool _disposed;

    public DeviceStream(SafeFileHandle handle, long length, int sectorSize, bool canWrite)
    {
        _handle = handle;
        _length = length;
        SectorSize = sectorSize;
        _canWrite = canWrite;
        _buffer = (byte*)NativeMemory.AlignedAlloc(BufferSize, 4096);
    }

    public int SectorSize { get; }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => _canWrite;

    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set => _position = value;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        EnsureAligned(_position, buffer.Length);
        var total = 0;
        while (total < buffer.Length && _position < _length)
        {
            var chunk = (int)Math.Min(Math.Min(BufferSize, buffer.Length - total), _length - _position);
            var span = new Span<byte>(_buffer, chunk);
            var read = RandomAccess.Read(_handle, span, _position);
            if (read <= 0)
            {
                break;
            }

            span[..read].CopyTo(buffer[total..]);
            total += read;
            _position += read;
        }

        return total;
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (!_canWrite)
        {
            throw new NotSupportedException("The drive was opened for reading.");
        }

        EnsureAligned(_position, buffer.Length);
        if (_position + buffer.Length > _length)
        {
            throw new IOException(T("Das Image ist größer als das Laufwerk.", "The image is larger than the drive."));
        }

        var written = 0;
        while (written < buffer.Length)
        {
            var chunk = Math.Min(BufferSize, buffer.Length - written);
            var span = new Span<byte>(_buffer, chunk);
            buffer.Slice(written, chunk).CopyTo(span);
            RandomAccess.Write(_handle, (ReadOnlySpan<byte>)span, _position);
            written += chunk;
            _position += chunk;
        }
    }

    public override void Flush() => NativeFlush.Flush(_handle);

    public override long Seek(long offset, SeekOrigin origin) => _position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => _position + offset,
        _ => _length + offset,
    };

    public override void SetLength(long value) => throw new NotSupportedException("A drive has its size.");

    protected override void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            _disposed = true;
            NativeMemory.AlignedFree(_buffer);
            if (disposing)
            {
                _handle.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    private void EnsureAligned(long position, int count)
    {
        if (position % SectorSize != 0 || count % SectorSize != 0)
        {
            throw new IOException($"Unaligned access to the drive ({position}, {count}).");
        }
    }
}

/// <summary>Writes what the system still holds of a device to it: FlushFileBuffers / fsync.</summary>
internal static class NativeFlush
{
    public static void Flush(SafeFileHandle handle)
    {
        if (OperatingSystem.IsWindows())
        {
            FlushFileBuffers(handle);
        }
        else
        {
            fsync(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FlushFileBuffers(SafeFileHandle handle);

    [DllImport("libc", SetLastError = true)]
    private static extern int fsync(SafeFileHandle handle);
}
