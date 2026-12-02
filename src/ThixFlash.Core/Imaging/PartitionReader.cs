using System.Buffers.Binary;
using System.Text;

namespace ThixFlash.Core.Imaging;

/// <summary>What lives in a partition.</summary>
internal enum PartitionContent
{
    Other = 0,
    Fat = 1,
    Linux = 2,
    Ntfs = 3,
    EfiSystem = 4,
    Protective = 5,
}

/// <summary>A partition of an image or a drive: where it starts and how long it is (bytes), and what lives in it.</summary>
internal sealed record DiskPartition(int Index, long Start, long Length, PartitionContent Content, string TypeText, string Name = "")
{
    public long End => Start + Length;

    public bool IsFatLike => Content is PartitionContent.Fat or PartitionContent.EfiSystem;
}

/// <summary>
/// Reads the partition table at the start of a disk or image (MBR or GPT) – plainly, without the factories of DiscUtils (they find their
/// readers by reflection, which a trimmed program may not have).
/// </summary>
internal static class PartitionReader
{
    public static readonly Guid EfiSystemType = new("C12A7328-F81F-11D2-BA4B-00A0C93EC93B");
    public static readonly Guid BasicDataType = new("EBD0A0A2-B9E5-4433-87C0-68B6B72699C7");
    public static readonly Guid LinuxDataType = new("0FC63DAF-8483-4772-8E79-3D69D8477DE4");
    public static readonly Guid MicrosoftReservedType = new("E3C9E316-0B5C-4DB8-817D-F92DF00215AE");

    /// <summary>The partitions of the disk (empty: no table – a "superfloppy" or an ISO without one).</summary>
    public static List<DiskPartition> Read(Stream disk, int sectorSize = 512)
    {
        var head = ReadAt(disk, 0, sectorSize * 2);
        if (head.Length < 1024 || head[510] != 0x55 || head[511] != 0xAA)
        {
            return [];
        }

        var entries = new List<(byte Type, long Start, long Count)>();
        for (var index = 0; index < 4; index++)
        {
            var offset = 446 + index * 16;
            var type = head[offset + 4];
            var start = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(offset + 8));
            var count = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(offset + 12));
            if (type != 0 && count > 0)
            {
                entries.Add((type, start, count));
            }
        }

        if (entries.Any(entry => entry.Type == 0xEE) && Encoding.ASCII.GetString(head, sectorSize, 8) == "EFI PART")
        {
            return ReadGpt(disk, head.AsSpan(sectorSize, 92).ToArray(), sectorSize);
        }

        var partitions = new List<DiskPartition>();
        foreach (var (type, start, count) in entries)
        {
            var content = type switch
            {
                0x01 or 0x04 or 0x06 or 0x0B or 0x0C or 0x0E => PartitionContent.Fat,
                0xEF => PartitionContent.EfiSystem,
                0x83 => PartitionContent.Linux,
                0x07 => PartitionContent.Ntfs,
                0xEE => PartitionContent.Protective,
                _ => PartitionContent.Other,
            };
            partitions.Add(new DiskPartition(partitions.Count, start * sectorSize, count * sectorSize, content, $"0x{type:X2}"));
        }

        return partitions;
    }

    /// <summary>Where the last partition ends (bytes): a backup "only what is used" reads up to there.</summary>
    public static long EndOfLastPartition(Stream disk, int sectorSize = 512) =>
        Read(disk, sectorSize).Where(partition => partition.Content != PartitionContent.Protective).Select(partition => partition.End).DefaultIfEmpty(0).Max();

    /// <summary>Whether a FAT file system starts at the offset (a boot sector with the word FAT and sensible numbers).</summary>
    public static bool HasFatAt(Stream disk, long offset)
    {
        var sector = ReadAt(disk, offset, 512);
        if (sector.Length < 512 || sector[510] != 0x55 || sector[511] != 0xAA)
        {
            return false;
        }

        var bytesPerSector = BinaryPrimitives.ReadUInt16LittleEndian(sector.AsSpan(11));
        var fat16 = Encoding.ASCII.GetString(sector, 0x36, 3);
        var fat32 = Encoding.ASCII.GetString(sector, 0x52, 3);
        return bytesPerSector is 512 or 1024 or 2048 or 4096 && (fat16 == "FAT" || fat32 == "FAT");
    }

    private static List<DiskPartition> ReadGpt(Stream disk, byte[] header, int sectorSize)
    {
        var entriesLba = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(72));
        var count = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(80));
        var entrySize = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(84));
        if (count is <= 0 or > 1024 || entrySize is < 128 or > 1024)
        {
            return [];
        }

        var table = ReadAt(disk, entriesLba * sectorSize, count * entrySize);
        var partitions = new List<DiskPartition>();
        for (var index = 0; index < count && (index + 1) * entrySize <= table.Length; index++)
        {
            var entry = table.AsSpan(index * entrySize, entrySize);
            var type = new Guid(entry[..16]);
            if (type == Guid.Empty)
            {
                continue;
            }

            var first = BinaryPrimitives.ReadInt64LittleEndian(entry[32..]);
            var last = BinaryPrimitives.ReadInt64LittleEndian(entry[40..]);
            var name = Encoding.Unicode.GetString(entry.Slice(56, 72)).TrimEnd('\0');
            var start = first * sectorSize;
            var content = type == EfiSystemType ? PartitionContent.EfiSystem
                : type == LinuxDataType ? PartitionContent.Linux
                : type == BasicDataType ? (HasFatAt(disk, start) ? PartitionContent.Fat : PartitionContent.Ntfs)
                : PartitionContent.Other;
            partitions.Add(new DiskPartition(partitions.Count, start, (last - first + 1) * sectorSize, content, type.ToString(), name));
        }

        return partitions;
    }

    internal static byte[] ReadAt(Stream stream, long offset, int count)
    {
        if (stream.CanSeek && offset >= stream.Length)
        {
            return [];
        }

        stream.Position = offset;
        var buffer = new byte[count];
        var read = 0;
        while (read < count)
        {
            var got = stream.Read(buffer, read, count - read);
            if (got <= 0)
            {
                break;
            }

            read += got;
        }

        return read == count ? buffer : buffer[..read];
    }
}
