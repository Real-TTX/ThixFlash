namespace ThixFlash.Core.Models;

/// <summary>What an image file holds.</summary>
public enum ImageKind
{
    Unknown = 0,

    /// <summary>A copy of a whole drive (.img, .raw, .bin – also compressed): written byte for byte.</summary>
    RawDisk = 1,

    /// <summary>An optical disc image (.iso): written byte for byte when it is hybrid, or its files onto a FAT32 stick.</summary>
    Iso = 2,

    /// <summary>A zip with the files of a stick (Unraid): its files onto a new FAT32 stick.</summary>
    Archive = 3,
}

/// <summary>How an image file is packed.</summary>
public enum ImageCompression
{
    None = 0,
    Gzip = 1,
    Xz = 2,
    Zip = 3,
    Bzip2 = 4,
    Zstd = 5,
}

/// <summary>How a system for the Raspberry Pi takes its setup at the first start (the "init_format" of the Raspberry Pi Imager).</summary>
public enum PiSetupFormat
{
    /// <summary>Not at all (or unknown: a script the system does not know could keep it from starting).</summary>
    None = 0,

    /// <summary>A script run once by systemd (firstrun.sh): Raspberry Pi OS up to Bookworm.</summary>
    Script = 1,

    /// <summary>cloud-init (user-data, network-config): Ubuntu Server.</summary>
    CloudInit = 2,

    /// <summary>cloud-init with the Raspberry Pi's own part (interfaces, USB gadget, Connect): Raspberry Pi OS from Trixie on.</summary>
    CloudInitPi = 3,
}

/// <summary>What kind of system an image starts.</summary>
public enum ImageFlavor
{
    Other = 0,
    WindowsInstaller = 1,
    Linux = 2,
    RaspberryPi = 3,

    /// <summary>Unraid OS: a zip of files that go onto a FAT32 stick named UNRAID (the stick stays the system disk of the server).</summary>
    Unraid = 4,
}

/// <summary>How an image goes onto the drive.</summary>
public enum WriteMode
{
    /// <summary>Byte for byte (DD): raw images and hybrid ISOs.</summary>
    Raw = 0,

    /// <summary>
    /// The files of the ISO onto a new FAT32 partition (ISO mode): Windows installers, ISOs that are not hybrid; own files can go along. An archive
    /// (Unraid) goes so too: its files onto FAT32 "UNRAID" on MBR.
    /// </summary>
    Files = 1,

    /// <summary>A Windows that runs from the drive (Windows To Go): only on Windows, from a Windows installer.</summary>
    WindowsToGo = 2,
}

/// <summary>An edition in a Windows image (install.wim / install.esd).</summary>
public sealed record WindowsEdition(int Index, string Name, string Description, long Size);

/// <summary>What ThixFlash found in an image file (ImageService.Inspect).</summary>
public sealed record ImageInfo
{
    public string Path { get; init; } = "";

    public string FileName => System.IO.Path.GetFileName(Path);

    /// <summary>The size of the file.</summary>
    public long FileSize { get; init; }

    /// <summary>The size once unpacked (null: not known before it is read – an xz or gzip stream).</summary>
    public long? ContentSize { get; init; }

    public ImageKind Kind { get; init; }

    public ImageCompression Compression { get; init; }

    public ImageFlavor Flavor { get; init; }

    /// <summary>"Windows 11", "Ubuntu 24.04 LTS", "Raspberry Pi OS" – or the volume name of the ISO.</summary>
    public string Title { get; init; } = "";

    /// <summary>The volume name of an ISO ("CCCOMA_X64FRE_DE-DE_DV9").</summary>
    public string Label { get; init; } = "";

    /// <summary>An ISO that is also a disk image (isohybrid: an MBR or a GPT in front): DD works.</summary>
    public bool IsHybrid { get; init; }

    /// <summary>
    /// An installer that looks for its ISO itself, as an ISO 9660 file system on the whole drive (Proxmox VE, Backup Server, Mail Gateway: their
    /// initrd checks every disk for .pve-cd-id.txt): only DD works – with the files on FAT32 it starts, but the installer stops at "searching for
    /// block device containing the ISO".
    /// </summary>
    public bool NeedsWholeIso { get; init; }

    /// <summary>Starts on UEFI (EFI/BOOT/BOOT*.EFI).</summary>
    public bool HasEfiBoot { get; init; }

    /// <summary>Starts on a BIOS (El Torito, isolinux, bootmgr).</summary>
    public bool HasBiosBoot { get; init; }

    /// <summary>The largest file of an ISO and its size (above 4 GB it does not fit on FAT32 as it is: install.wim is split).</summary>
    public string LargestFile { get; init; } = "";

    public long LargestFileSize { get; init; }

    /// <summary>A Windows installer: the editions in install.wim / install.esd.</summary>
    public IReadOnlyList<WindowsEdition> Editions { get; init; } = [];

    /// <summary>Windows 11 or later (the hardware checks the Windows options can take away).</summary>
    public bool IsWindows11 { get; init; }

    /// <summary>A raw image with a FAT boot partition: own files and the Raspberry Pi setup go there.</summary>
    public bool HasFatPartition { get; init; }

    /// <summary>A system for the Raspberry Pi: how it takes its setup (user, Wi-Fi, SSH …).</summary>
    public PiSetupFormat PiSetup { get; init; }

    /// <summary>The ways it can be written; the first is the one ThixFlash suggests.</summary>
    public IReadOnlyList<WriteMode> Modes { get; init; } = [];

    public WriteMode DefaultMode => Modes.Count > 0 ? Modes[0] : WriteMode.Raw;

    /// <summary>The space the image needs on the drive (the unpacked size, or the files of an ISO).</summary>
    public long RequiredSize { get; init; }

    public bool IsWindows => Flavor == ImageFlavor.WindowsInstaller;

    public bool IsUnraid => Flavor == ImageFlavor.Unraid;
}
