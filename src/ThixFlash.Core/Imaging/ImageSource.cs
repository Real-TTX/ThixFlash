using System.IO.Compression;

using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.Xz;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Imaging;

/// <summary>
/// An image file opened for reading as what it holds: unpacked on the fly (gzip, xz, zip, bzip2, zstd). <see cref="Content"/> is the image,
/// <see cref="ContentLength"/> its size when known; <see cref="FileRead"/> counts the bytes read of the file itself – the progress of a packed
/// image whose unpacked size is unknown.
/// </summary>
internal sealed class ImageSource : IDisposable
{
    private readonly FileStream _file;
    private readonly CountingStream _counter;
    private readonly ZipArchive? _zip;

    private ImageSource(FileStream file, CountingStream counter, Stream content, long? contentLength, ImageCompression compression, ZipArchive? zip, string? innerName)
    {
        _file = file;
        _counter = counter;
        Content = content;
        ContentLength = contentLength;
        Compression = compression;
        _zip = zip;
        InnerName = innerName;
    }

    public Stream Content { get; }

    public long? ContentLength { get; }

    public ImageCompression Compression { get; }

    /// <summary>The image file inside a zip ("2024-11-19-raspios-bookworm-arm64.img").</summary>
    public string? InnerName { get; }

    public long FileLength => _file.Length;

    public long FileRead => _counter.BytesRead;

    public static ImageSource Open(string path)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        try
        {
            var compression = Sniff(file);
            file.Position = 0;
            var counter = new CountingStream(file);
            switch (compression)
            {
                case ImageCompression.Gzip:
                    return new ImageSource(file, counter, new BufferedStream(new GZipStream(counter, System.IO.Compression.CompressionMode.Decompress), 1 << 20), null, compression, null, null);
                case ImageCompression.Xz:
                    return new ImageSource(file, counter, new BufferedStream(new XZStream(counter), 1 << 20), null, compression, null, null);
                case ImageCompression.Bzip2:
                    return new ImageSource(file, counter, new BufferedStream(BZip2Stream.Create(counter, SharpCompress.Compressors.CompressionMode.Decompress, true, false, false), 1 << 20), null, compression, null, null);
                case ImageCompression.Zstd:
                    return new ImageSource(file, counter, new BufferedStream(new SharpCompress.Compressors.ZStandard.DecompressionStream(counter, 1 << 20, false, false), 1 << 20), null, compression, null, null);
                case ImageCompression.Zip:
                    var zip = new ZipArchive(counter, ZipArchiveMode.Read, leaveOpen: true);
                    var entry = ImageEntryOf(zip) ?? throw new InvalidDataException(T("Im ZIP-Archiv ist kein Image (.img, .iso, .raw, .bin).", "The zip archive contains no image (.img, .iso, .raw, .bin)."));
                    return new ImageSource(file, counter, entry.Open(), entry.Length, compression, zip, entry.FullName);
                default:
                    return new ImageSource(file, counter, counter, file.Length, compression, null, null);
            }
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>The packing of a file by its first bytes.</summary>
    public static ImageCompression Sniff(Stream stream)
    {
        Span<byte> head = stackalloc byte[6];
        var read = stream.Read(head);
        if (read >= 2 && head[0] == 0x1F && head[1] == 0x8B)
        {
            return ImageCompression.Gzip;
        }

        if (read >= 6 && head[0] == 0xFD && head[1] == 0x37 && head[2] == 0x7A && head[3] == 0x58 && head[4] == 0x5A && head[5] == 0x00)
        {
            return ImageCompression.Xz;
        }

        if (read >= 4 && head[0] == 0x50 && head[1] == 0x4B && head[2] == 0x03 && head[3] == 0x04)
        {
            return ImageCompression.Zip;
        }

        if (read >= 3 && head[0] == 0x42 && head[1] == 0x5A && head[2] == 0x68)
        {
            return ImageCompression.Bzip2;
        }

        if (read >= 4 && head[0] == 0x28 && head[1] == 0xB5 && head[2] == 0x2F && head[3] == 0xFD)
        {
            return ImageCompression.Zstd;
        }

        return ImageCompression.None;
    }

    /// <summary>The image in a zip: the largest .img/.iso/.raw/.bin, else the largest file.</summary>
    internal static ZipArchiveEntry? ImageEntryOf(ZipArchive zip)
    {
        string[] extensions = [".img", ".iso", ".raw", ".bin", ".dd"];
        var files = zip.Entries.Where(entry => entry.Length > 0 && !entry.FullName.EndsWith('/')).ToList();
        return files.Where(entry => extensions.Contains(Path.GetExtension(entry.FullName).ToLowerInvariant())).MaxBy(entry => entry.Length)
               ?? files.MaxBy(entry => entry.Length);
    }

    public void Dispose()
    {
        Content.Dispose();
        _zip?.Dispose();
        _file.Dispose();
    }
}

/// <summary>Counts what is read through it (the progress of a packed file).</summary>
internal sealed class CountingStream(Stream inner) : Stream
{
    public long BytesRead { get; private set; }

    public override bool CanRead => true;

    public override bool CanSeek => inner.CanSeek;

    public override bool CanWrite => false;

    public override long Length => inner.Length;

    public override long Position
    {
        get => inner.Position;
        set => inner.Position = value;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var read = inner.Read(buffer, offset, count);
        BytesRead += read;
        return read;
    }

    public override int Read(Span<byte> buffer)
    {
        var read = inner.Read(buffer);
        BytesRead += read;
        return read;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
