using Microsoft.Win32.SafeHandles;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Infrastructure.Disks;

/// <summary>The drives of Linux (<see cref="LinuxDisks"/>) as ThixFlash knows drives.</summary>
internal static class LinuxDrives
{
    public static List<TargetDrive> List() => [.. LinuxDisks.List(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), AppContext.BaseDirectory).Select(Describe)];

    internal static TargetDrive Describe(LinuxDisk disk) => new()
    {
        Id = disk.Id,
        Number = disk.Number,
        Model = disk.Model,
        Size = disk.Size,
        SectorSize = disk.SectorSize,
        Bus = disk.Bus switch
        {
            "usb" => DriveBus.Usb,
            "sd" => DriveBus.SdCard,
            "sata" => DriveBus.Sata,
            "nvme" => DriveBus.Nvme,
            "virtual" => DriveBus.Virtual,
            "" => DriveBus.Unknown,
            _ => DriveBus.Other,
        },
        IsRemovable = disk.IsRemovable,
        IsExternalDisk = !disk.IsRemovable && disk.Bus == "usb",
        IsSystem = disk.IsNeeded || disk.Bus is not ("usb" or "sd"),
        IsReadOnly = disk.IsReadOnly,
        Style = disk.Table switch { "gpt" => PartitionStyle.Gpt, "dos" => PartitionStyle.Mbr, "" => PartitionStyle.Raw, _ => PartitionStyle.Unknown },
        Volumes = [.. disk.Volumes.Select(volume => new DriveVolume(string.Join(", ", volume.MountPoints), volume.Label, volume.FileSystem, volume.Size))],
    };

    /// <summary>Erases the drive with one partition: a table by sfdisk, then the file system by its own program.</summary>
    public static void Erase(string id, bool isNtfs, bool isGpt, string label, Action<string> log)
    {
        var (program, arguments) = isNtfs ? ("mkfs.ntfs", new[] { "--quick", "--label", label }) : ("mkfs.exfat", ["-n", label]);
        if (ProcessRunner.Find(program, "/usr/sbin/" + program, "/sbin/" + program) is not { } tool)
        {
            throw new NotSupportedException(F("Dafür fehlt das Paket „{0}“. Installiere es oder wähle FAT32.", "The package “{0}” is missing for this. Install it or choose FAT32.", isNtfs ? "ntfs-3g" : "exfatprogs"));
        }

        var script = isGpt ? "label: gpt\n,,EBD0A0A2-B9E5-4433-87C0-68B6B72699C7\n" : "label: dos\n,,7\n";
        Check(ProcessRunner.Run("/bin/sh", ["-c", $"printf '{script}' | sfdisk --quiet --wipe always --wipe-partitions always \"$0\" && udevadm settle", id], TimeSpan.FromMinutes(1)), "sfdisk");
        var partition = id + (char.IsAsciiDigit(id[^1]) ? "p1" : "1");
        Check(ProcessRunner.Run(tool, [.. arguments, partition], TimeSpan.FromMinutes(10)), program);
        log($"{partition} formatted with {program}");

        static void Check(ProcessResult result, string program)
        {
            if (!result.Succeeded)
            {
                throw new IOException($"{program}: {result.Message}");
            }
        }
    }
}

/// <summary>/dev/sdX: its volumes unmounted, and held so that nothing mounts it again while it is written; opened without the cache of Linux.</summary>
internal sealed class LinuxDiskTarget : DiskTarget
{
    private readonly LinuxDisk _disk;
    private SafeFileHandle? _claim;

    public LinuxDiskTarget(string id) =>
        _disk = LinuxDisks.List().FirstOrDefault(candidate => candidate.Id == id) ?? throw new IOException(T("Das Laufwerk ist nicht mehr da.", "The drive is no longer there."));

    public override string Id => _disk.Id;

    public override long Length => _disk.Size;

    public override int SectorSize => _disk.SectorSize;

    public override void TakeOver(Action<string> log)
    {
        LinuxDisks.TakeApart(Id);
        try
        {
            _claim ??= LinuxDisks.Open(Id, write: false, isExclusive: true);
        }
        catch (IOException exception)
        {
            log(exception.Message);
            throw new IOException(T("Das Laufwerk wird noch benutzt. Schließe die Programme, die darauf zugreifen.", "The drive is still in use. Close the programs that use it."), exception);
        }

        log($"{Id} unmounted");
    }

    public override Stream Open(bool write) => new DeviceStream(LinuxDisks.Open(Id, write, isExclusive: false), Length, SectorSize, write);

    public override void Release(bool eject, Action<string> log)
    {
        if (_claim is not null)
        {
            log(LinuxDisks.Reread(_claim) ? "Partitions read again" : "The partitions could not be read again");
        }

        Dispose();
        if (eject)
        {
            LinuxDisks.Run("udevadm", "settle", "--timeout=5");
            log(LinuxDisks.Eject(LinuxDisks.List().FirstOrDefault(disk => disk.Id == Id) ?? _disk) ?? $"{Id} ejected");
        }
    }

    public override void Dispose()
    {
        _claim?.Dispose();
        _claim = null;
    }
}
