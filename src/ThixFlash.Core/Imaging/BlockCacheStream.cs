namespace ThixFlash.Core.Imaging;

/// <summary>
/// A drive in blocks of 1 MiB for the file system code (DiscUtils), which reads and writes a few bytes here and there: a raw device only
/// takes whole sectors, and small writes would be slow. The blocks used last stay in memory (64 MiB), changed ones are written whole.
///
/// <see cref="IsBlank"/>: the drive is being built anew (a new partition table and file system): a block that was never written in this
/// session reads as zeros and is not read from the drive first – a write of a file goes straight out, the drive is not read twice. Blocks
/// written once are read back from the drive when they come again.
/// </summary>
internal sealed class BlockCacheStream : Stream
{
    public const int BlockSize = 1 << 20;

    private readonly Stream _inner;
    private readonly long _length;
    private readonly int _maxBlocks;
    private readonly Dictionary<long, Block> _blocks = [];
    private readonly LinkedList<long> _recent = new();
    private readonly HashSet<long> _written = [];
    private long _position;

    public BlockCacheStream(Stream inner, long length, bool isBlank, int maxBlocks = 64)
    {
        _inner = inner;
        _length = length;
        IsBlank = isBlank;
        _maxBlocks = Math.Max(4, maxBlocks);
    }

    public bool IsBlank { get; }

    /// <summary>Bytes written to the drive so far (progress of the file system part).</summary>
    public long BytesFlushed { get; private set; }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => _inner.CanWrite;

    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set => _position = value;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        count = (int)Math.Min(count, Math.Max(0, _length - _position));
        var done = 0;
        while (done < count)
        {
            var index = (_position + done) / BlockSize;
            var inBlock = (int)((_position + done) % BlockSize);
            var block = Get(index, wholeBlockWritten: false);
            var chunk = Math.Min(count - done, block.Data.Length - inBlock);
            Buffer.BlockCopy(block.Data, inBlock, buffer, offset + done, chunk);
            done += chunk;
        }

        _position += done;
        return done;
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        if (_position + count > _length)
        {
            throw new IOException(T("Kein Platz mehr auf dem Laufwerk.", "No space left on the drive."));
        }

        var done = 0;
        while (done < count)
        {
            var index = (_position + done) / BlockSize;
            var inBlock = (int)((_position + done) % BlockSize);
            var blockLength = BlockLength(index);
            var chunk = Math.Min(count - done, blockLength - inBlock);
            var block = Get(index, wholeBlockWritten: inBlock == 0 && chunk == blockLength);
            Buffer.BlockCopy(buffer, offset + done, block.Data, inBlock, chunk);
            block.IsDirty = true;
            done += chunk;
        }

        _position += done;
    }

    public override void Flush()
    {
        foreach (var index in _blocks.Keys.Order().ToList())
        {
            WriteBack(index, _blocks[index]);
        }

        _inner.Flush();
    }

    public override long Seek(long offset, SeekOrigin origin) => _position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => _position + offset,
        _ => _length + offset,
    };

    public override void SetLength(long value) => throw new NotSupportedException("A drive has its size.");

    protected override void Dispose(bool disposing)
    {
        if (disposing && _inner.CanWrite)
        {
            Flush();
        }

        base.Dispose(disposing);
    }

    private int BlockLength(long index) => (int)Math.Min(BlockSize, _length - index * BlockSize);

    private Block Get(long index, bool wholeBlockWritten)
    {
        if (_blocks.TryGetValue(index, out var block))
        {
            _recent.Remove(block.Node);
            _recent.AddFirst(block.Node);
            return block;
        }

        var data = new byte[BlockLength(index)];
        if (!wholeBlockWritten && (!IsBlank || _written.Contains(index)))
        {
            _inner.Position = index * BlockSize;
            var read = 0;
            while (read < data.Length)
            {
                var got = _inner.Read(data, read, data.Length - read);
                if (got <= 0)
                {
                    break;
                }

                read += got;
            }
        }

        block = new Block(data, _recent.AddFirst(index));
        _blocks[index] = block;
        while (_blocks.Count > _maxBlocks && _recent.Last is { } last)
        {
            var oldest = last.Value;
            WriteBack(oldest, _blocks[oldest]);
            _recent.RemoveLast();
            _blocks.Remove(oldest);
        }

        return block;
    }

    private void WriteBack(long index, Block block)
    {
        if (!block.IsDirty)
        {
            return;
        }

        _inner.Position = index * BlockSize;
        _inner.Write(block.Data, 0, block.Data.Length);
        block.IsDirty = false;
        _written.Add(index);
        BytesFlushed += block.Data.Length;
    }

    private sealed class Block(byte[] data, LinkedListNode<long> node)
    {
        public byte[] Data { get; } = data;

        public LinkedListNode<long> Node { get; } = node;

        public bool IsDirty { get; set; }
    }
}
