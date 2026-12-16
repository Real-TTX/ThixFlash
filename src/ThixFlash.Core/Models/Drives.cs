namespace ThixFlash.Core.Models;

/// <summary>How a drive is connected (Windows: STORAGE_BUS_TYPE, macOS: the BusProtocol of diskutil).</summary>
public enum DriveBus
{
    Unknown = 0,
    Usb = 1,
    SdCard = 2,
    Sata = 3,
    Nvme = 4,
    Thunderbolt = 5,
    FireWire = 6,
    Virtual = 7,
    Other = 8,
}

/// <summary>The partition table of a drive.</summary>
public enum PartitionStyle
{
    Unknown = 0,
    Mbr = 1,
    Gpt = 2,
    Raw = 3,
}

/// <summary>A mounted volume of a drive: its drive letter or mount point, its name and file system.</summary>
public sealed record DriveVolume(string MountPoint, string Label, string FileSystem, long Size);

/// <summary>
/// A whole drive (a USB stick, an SD card, an external disk) as ThixFlash writes and reads it. <see cref="Id"/> is the device of the system
/// (<c>\\.\PhysicalDrive3</c> on Windows, <c>/dev/disk4</c> on macOS) – or, in tests and for "into a file", the path of an image file.
/// </summary>
public sealed record TargetDrive
{
    public string Id { get; init; } = "";

    /// <summary>The number of the system (PhysicalDrive3 → 3, disk4 → 4).</summary>
    public int Number { get; init; }

    /// <summary>Vendor and model ("SanDisk Ultra", "Generic STORAGE DEVICE").</summary>
    public string Model { get; init; } = "";

    public long Size { get; init; }

    public int SectorSize { get; init; } = 512;

    public DriveBus Bus { get; init; }

    /// <summary>Removable media (a stick, a card in a reader).</summary>
    public bool IsRemovable { get; init; }

    /// <summary>A fixed disk on an external bus (a USB hard disk or SSD).</summary>
    public bool IsExternalDisk { get; init; }

    /// <summary>Holds the running system, its boot partition or the page file: never written.</summary>
    public bool IsSystem { get; init; }

    /// <summary>The medium is write protected (the switch of an SD card).</summary>
    public bool IsReadOnly { get; init; }

    public PartitionStyle Style { get; init; }

    public IReadOnlyList<DriveVolume> Volumes { get; init; } = [];

    /// <summary>An image file standing in for a drive (tests, "Image-Datei als Ziel").</summary>
    public bool IsFile { get; init; }

    /// <summary>"SanDisk Ultra" or "USB-Laufwerk" when the model is unknown.</summary>
    public string Name => Model.Trim().Length > 0 ? Model.Trim() : Bus switch
    {
        DriveBus.SdCard => T("SD-Karte", "SD card"),
        DriveBus.Usb => IsRemovable ? T("USB-Stick", "USB stick") : T("USB-Festplatte", "USB disk"),
        _ => T("Laufwerk", "Drive"),
    };

    /// <summary>"E:, F:" or "/Volumes/BOOT" – what the person knows the drive by.</summary>
    public string MountPoints => string.Join(", ", Volumes.Where(volume => volume.MountPoint.Length > 0).Select(volume => volume.MountPoint));

    /// <summary>"BOOT, rootfs".</summary>
    public string Labels => string.Join(", ", Volumes.Where(volume => volume.Label.Length > 0).Select(volume => volume.Label).Distinct());
}
