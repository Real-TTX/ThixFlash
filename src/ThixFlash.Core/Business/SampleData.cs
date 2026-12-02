using System.IO.Compression;
using System.Text;
using DiscUtils;
using DiscUtils.Fat;
using DiscUtils.Iso9660;
using DiscUtils.Partitions;
using DiscUtils.Streams;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Business;

/// <summary>
/// Sample data for the snapshots, the self test and the tests: small but real image files (a Windows installer ISO with install.wim and its
/// editions, a hybrid Linux ISO, a packed Raspberry Pi OS image with a boot partition), drives standing in for sticks and cards, profiles and a
/// history. Everything lives in the data folder of the run (never the person's).
/// </summary>
public static class SampleData
{
    public const string WindowsIso = "Win11_24H2_German_x64.iso";
    public const string LinuxIso = "ubuntu-24.04.1-desktop-amd64.iso";
    public const string PiImage = "2024-11-19-raspios-bookworm-arm64.img.gz";

    public static string Folder => Path.Combine(AppPaths.DataDirectory, "samples");

    public static string PathOf(string name) => Path.Combine(Folder, name);

    /// <summary>The drives of the pictures: a stick, a card, an external SSD.</summary>
    public static IReadOnlyList<TargetDrive> Drives { get; } =
    [
        new TargetDrive
        {
            Id = @"\\.\PhysicalDrive2", Number = 2, Model = "SanDisk Ultra", Size = 30_752_636_928, Bus = DriveBus.Usb, IsRemovable = true, Style = PartitionStyle.Mbr,
            Volumes = [new DriveVolume("E:", "SANDISK", "FAT32", 30_748_000_256)],
        },
        new TargetDrive
        {
            Id = @"\\.\PhysicalDrive3", Number = 3, Model = "Generic SD/MMC", Size = 63_864_569_856, Bus = DriveBus.SdCard, IsRemovable = true, Style = PartitionStyle.Mbr,
            Volumes = [new DriveVolume("F:", "bootfs", "FAT32", 536_870_912)],
        },
        new TargetDrive
        {
            Id = @"\\.\PhysicalDrive4", Number = 4, Model = "Samsung PSSD T7", Size = 1_000_204_886_016, Bus = DriveBus.Usb, IsExternalDisk = true, Style = PartitionStyle.Gpt,
            Volumes = [new DriveVolume("G:", "T7", "exFAT", 1_000_067_000_000)],
        },
    ];

    /// <summary>Creates the sample files, profiles and history (once per data folder).</summary>
    public static void Create()
    {
        Directory.CreateDirectory(Folder);
        CreateWindowsIso(PathOf(WindowsIso));
        CreateLinuxIso(PathOf(LinuxIso));
        CreatePiImage(PathOf(PiImage));
        if (ProfileService.List().Count > 0)
        {
            return;
        }

        ProfileService.Create(new ProfileInput
        {
            Name = "Windows 11 ohne TPM-Prüfung",
            Description = "Für ältere PCs: lokales Konto, keine Datenschutzfragen",
            ImagePath = PathOf(WindowsIso),
            Mode = WriteMode.Files,
            Windows = new WindowsSetupOptions
            {
                RemoveHardwareChecks = true, AllowLocalAccount = true, LocalAccountName = "Anna", UseRegionalSettings = true, DisableDataCollection = true, DisableBitLocker = true,
            },
        });
        ProfileService.Create(new ProfileInput
        {
            Name = "Raspberry Pi – Wohnzimmer",
            Description = "Raspberry Pi OS mit WLAN und SSH",
            ImagePath = PathOf(PiImage),
            ImageUrl = "https://downloads.raspberrypi.com/raspios_arm64/images/",
            Mode = WriteMode.Raw,
            RaspberryPi = new RaspberryPiOptions
            {
                IsEnabled = true, HostName = "wohnzimmer", UserName = "anna", EnableSsh = true, WifiName = "Zuhause", WifiCountry = "DE", TimeZone = "Europe/Berlin", KeyboardLayout = "de",
            },
        });
        ProfileService.Create(new ProfileInput
        {
            Name = "Ubuntu Live mit Treibern",
            Description = "ISO-Modus, damit der Ordner drivers mitkommt",
            ImagePath = PathOf(LinuxIso),
            Mode = WriteMode.Files,
            EmbeddedFiles = [new InjectedFile { TargetPath = "drivers/README.txt", ContentBase64 = Convert.ToBase64String("Treiber für das WLAN des Laptops"u8.ToArray()) }],
        });

        var now = AppClock.Stamp();
        AddHistory(new HistoryEntry
        {
            CreateDate = now.AddDays(-3), UpdateDate = now.AddDays(-3), Kind = JobKind.Backup, DriveName = "Generic SD/MMC", DriveSize = 63_864_569_856,
            ImagePath = PathOf("Wohnzimmer-Pi-2026-11-27.img.gz"), Success = true, Message = "Gesichert: 7,8 GB in Wohnzimmer-Pi-2026-11-27.img.gz.",
            Sha256 = "5e0c3d1a7f8b2c4e6a9d0b1c2e3f4a5b6c7d8e9f0a1b2c3d4e5f6a7b8c9d0e1f", Bytes = 8_375_000_000, Seconds = 412, BackupFormat = BackupFormat.ImgGz,
        });
        AddHistory(new HistoryEntry
        {
            CreateDate = now.AddDays(-1), UpdateDate = now.AddDays(-1), Kind = JobKind.Write, Mode = WriteMode.Raw, DriveName = "SanDisk Ultra", DriveSize = 30_752_636_928,
            ImagePath = PathOf(LinuxIso), Success = true, Message = "Geschrieben und geprüft.", Sha256 = "c2e0b0d7f6a4b3c9e8d1f0a2b4c6d8e0f1a3b5c7d9e0f2a4b6c8d0e1f3a5b7c9",
            Bytes = 6_114_656_256, Seconds = 248,
        });
        AddHistory(new HistoryEntry
        {
            CreateDate = now.AddHours(-2), UpdateDate = now.AddHours(-2), Kind = JobKind.Format, DriveName = "SanDisk Ultra", DriveSize = 30_752_636_928,
            Success = true, Message = "Formatiert: FAT32 „SANDISK“.", Seconds = 3, FileSystem = FormatFileSystem.Fat32,
        });
        File.WriteAllBytes(PathOf("Wohnzimmer-Pi-2026-11-27.img.gz"), [0x1F, 0x8B, 0x08, 0, 0, 0, 0, 0, 0, 0x03, 0x03, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
    }

    private static void AddHistory(HistoryEntry entry)
    {
        FlashStore.Save(entry, SyncState.LocalOnly);
        DataEvents.Raise(EntityKind.History, entry.Id);
    }

    /// <summary>A Windows installer ISO: bootmgr, setup.exe, EFI loader, boot\bootsect.exe and sources\install.wim with three editions (Windows 11, build 26100).</summary>
    public static void CreateWindowsIso(string path, long installWimSize = 0)
    {
        if (File.Exists(path))
        {
            return;
        }

        var builder = new CDBuilder { UseJoliet = true, VolumeIdentifier = "CCCOMA_X64FRE_DE-DE_DV9" };
        builder.AddFile("bootmgr", Encoding.ASCII.GetBytes("bootmgr"));
        builder.AddFile("bootmgr.efi", Encoding.ASCII.GetBytes("bootmgr.efi"));
        builder.AddFile("setup.exe", Encoding.ASCII.GetBytes("MZ setup"));
        builder.AddFile("autorun.inf", Encoding.ASCII.GetBytes("[AutoRun.Amd64]\r\nopen=setup.exe\r\n"));
        builder.AddFile(@"boot\bootsect.exe", Encoding.ASCII.GetBytes("MZ bootsect"));
        builder.AddFile(@"efi\boot\bootx64.efi", new byte[8192]);
        builder.AddFile(@"efi\microsoft\boot\efisys.bin", new byte[4096]);
        builder.AddFile(@"sources\boot.wim", Wim(["Microsoft Windows PE (amd64)"], 26100, 0));
        builder.AddFile(@"sources\setup.exe", Encoding.ASCII.GetBytes("MZ sources setup"));
        builder.AddFile(@"sources\api-ms-win-downlevel-shlwapi-l1-1-0.dll", Encoding.ASCII.GetBytes("a long file name"));
        builder.AddFile(@"sources\install.wim", Wim(["Windows 11 Home", "Windows 11 Pro", "Windows 11 Education"], 26100, installWimSize));
        builder.Build(path);
    }

    /// <summary>A hybrid Linux ISO (an MBR with a partition in front, like isohybrid): .disk/info, casper, an EFI loader.</summary>
    public static void CreateLinuxIso(string path)
    {
        if (File.Exists(path))
        {
            return;
        }

        var builder = new CDBuilder { UseJoliet = true, VolumeIdentifier = "Ubuntu 24.04.1 LTS amd64" };
        builder.AddFile(@".disk\info", Encoding.ASCII.GetBytes("Ubuntu 24.04.1 LTS \"Noble Numbat\" - Release amd64 (20240827)"));
        builder.AddFile(@"casper\vmlinuz", new byte[16384]);
        builder.AddFile(@"casper\initrd", new byte[32768]);
        builder.AddFile(@"EFI\boot\bootx64.efi", new byte[8192]);
        builder.AddFile(@"boot\grub\grub.cfg", Encoding.ASCII.GetBytes("menuentry \"Try or Install Ubuntu\" {}"));
        builder.Build(path);

        // isohybrid: a partition table in the first sector (system area of the ISO, not used by ISO 9660)
        using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite);
        var sector = new byte[512];
        sector[446] = 0x80;
        sector[446 + 4] = 0x00 + 0x17;
        BitConverter.GetBytes(0u).CopyTo(sector, 446 + 8);
        BitConverter.GetBytes((uint)(file.Length / 512)).CopyTo(sector, 446 + 12);
        sector[510] = 0x55;
        sector[511] = 0xAA;
        file.Write(sector);
    }

    /// <summary>A packed Raspberry Pi OS image: MBR, a FAT boot partition from 4 MiB on (config.txt, cmdline.txt, start4.elf, issue.txt) and a Linux partition.</summary>
    public static void CreatePiImage(string path, long size = 96L * 1024 * 1024)
    {
        if (File.Exists(path))
        {
            return;
        }

        var raw = new SparseMemoryStream();
        raw.SetLength(size);
        var disk = new DiscUtils.Raw.Disk(raw, Ownership.None, Geometry.FromCapacity(size));
        var mbr = BiosPartitionTable.Initialize(disk);
        var bootSectors = 64L * 1024 * 1024 / 512;
        var boot = mbr.CreatePrimaryBySector(8192, 8192 + bootSectors - 1, 0x0C, false);
        mbr.CreatePrimaryBySector(8192 + bootSectors, size / 512 - 1, 0x83, false);
        using (var fat = FatFileSystem.FormatPartition(disk, boot, "bootfs"))
        {
            Text(fat, "config.txt", "# Raspberry Pi config\narm_64bit=1\n");
            Text(fat, "cmdline.txt", "console=serial0,115200 console=tty1 root=PARTUUID=4e639091-02 rootfstype=ext4 fsck.repair=yes rootwait quiet init=/usr/lib/raspberrypi-sys-mods/firstboot\n");
            Text(fat, "issue.txt", "Raspberry Pi reference 2024-11-19\nGenerated using pi-gen\n");
            Text(fat, "start4.elf", "start4");
            Text(fat, "kernel8.img", "kernel");
        }

        raw.Position = 0;
        using var output = File.Create(path);
        using var gzip = new GZipStream(output, CompressionLevel.Fastest);
        raw.CopyTo(gzip);
    }

    private static void Text(FatFileSystem fat, string name, string text)
    {
        using var stream = fat.OpenFile(name, FileMode.Create, FileAccess.ReadWrite);
        stream.Write(Encoding.ASCII.GetBytes(text));
    }

    /// <summary>A WIM header (MSWIM) with its XML description: what ThixFlash reads of a Windows image. Padded to <paramref name="size"/>.</summary>
    internal static byte[] Wim(IReadOnlyList<string> editions, int build, long size)
    {
        var xml = new StringBuilder("<WIM><TOTALBYTES>1</TOTALBYTES>");
        for (var index = 0; index < editions.Count; index++)
        {
            xml.Append($"<IMAGE INDEX=\"{index + 1}\"><TOTALBYTES>{17_000_000_000L + index * 500_000_000L}</TOTALBYTES><WINDOWS><VERSION><MAJOR>10</MAJOR><BUILD>{build}</BUILD></VERSION></WINDOWS>")
                .Append($"<NAME>{editions[index]}</NAME><DISPLAYNAME>{editions[index]}</DISPLAYNAME><DISPLAYDESCRIPTION>{editions[index]}</DISPLAYDESCRIPTION></IMAGE>");
        }

        xml.Append("</WIM>");
        var xmlBytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(xml.ToString())).ToArray();
        var header = new byte[208];
        Encoding.ASCII.GetBytes("MSWIM").CopyTo(header, 0);
        BitConverter.GetBytes(208).CopyTo(header, 8);
        BitConverter.GetBytes((long)xmlBytes.Length).CopyTo(header, 72);
        BitConverter.GetBytes(208L).CopyTo(header, 80);
        BitConverter.GetBytes((long)xmlBytes.Length).CopyTo(header, 88);
        var wim = header.Concat(xmlBytes).ToArray();
        return size > wim.Length ? [.. wim, .. new byte[size - wim.Length]] : wim;
    }
}
