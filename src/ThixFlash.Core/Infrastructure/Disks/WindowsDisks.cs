using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Infrastructure.Disks;

/// <summary>
/// The drives of a Windows computer: every \\.\PhysicalDriveN with what the storage stack says of it (bus, removable, model, size, write
/// protection) and the volumes Windows mounted from it. Only questions: no administrator rights needed.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsDisks
{
    private const string DevicePrefix = @"\\.\PhysicalDrive";

    public static bool IsDevice(string id) => id.StartsWith(DevicePrefix, StringComparison.OrdinalIgnoreCase);

    public static int NumberOf(string id) => int.Parse(id[DevicePrefix.Length..], System.Globalization.CultureInfo.InvariantCulture);

    public static List<TargetDrive> List()
    {
        var volumesByDisk = VolumesByDisk(out var systemDisks);
        var drives = new List<TargetDrive>();
        var misses = 0;
        for (var number = 0; number < 64 && misses < 12; number++)
        {
            using var handle = WindowsNative.OpenForQuery(DevicePrefix + number);
            if (handle.IsInvalid)
            {
                misses++;
                continue;
            }

            misses = 0;
            if (Describe(handle, number, volumesByDisk.GetValueOrDefault(number) ?? [], systemDisks.Contains(number)) is { } drive)
            {
                drives.Add(drive);
            }
        }

        return drives;
    }

    private static TargetDrive? Describe(SafeFileHandle handle, int number, List<DriveVolume> volumes, bool isSystem)
    {
        // STORAGE_PROPERTY_QUERY { StorageDeviceProperty, PropertyStandardQuery }
        var descriptor = WindowsNative.Query(handle, WindowsNative.IoctlStorageQueryProperty, 1024, new byte[12]);
        var geometry = WindowsNative.Query(handle, WindowsNative.IoctlDiskGetDriveGeometryEx, 256);
        if (descriptor is null || descriptor.Length < 32 || geometry is null || geometry.Length < 32)
        {
            return null; // a card reader without a card, a drive that went away
        }

        var removable = descriptor[10] != 0;
        var vendor = WindowsNative.AsciiAt(descriptor, BitConverter.ToInt32(descriptor, 12));
        var product = WindowsNative.AsciiAt(descriptor, BitConverter.ToInt32(descriptor, 16));
        var bus = BitConverter.ToInt32(descriptor, 28) switch
        {
            7 => DriveBus.Usb,
            0x0C or 0x0D => DriveBus.SdCard,
            0x0B or 3 or 2 => DriveBus.Sata,
            0x11 => DriveBus.Nvme,
            4 => DriveBus.FireWire,
            0x0E or 0x0F => DriveBus.Virtual,
            0 => DriveBus.Unknown,
            _ => DriveBus.Other,
        };

        var sectorSize = BitConverter.ToInt32(geometry, 20);
        var size = BitConverter.ToInt64(geometry, 24);
        if (size <= 0)
        {
            return null;
        }

        var writable = WindowsNative.DeviceIoControl(handle, WindowsNative.IoctlDiskIsWritable, null, 0, null, 0, out _, IntPtr.Zero)
                       || System.Runtime.InteropServices.Marshal.GetLastWin32Error() != WindowsNative.ErrorWriteProtect;
        var model = string.Join(' ', new[] { vendor, product }.Where(part => part.Length > 0));
        return new TargetDrive
        {
            Id = DevicePrefix + number,
            Number = number,
            Model = model,
            Size = size,
            SectorSize = sectorSize is 512 or 4096 ? sectorSize : 512,
            Bus = bus,
            IsRemovable = removable,
            IsExternalDisk = !removable && bus is DriveBus.Usb or DriveBus.FireWire or DriveBus.Thunderbolt,
            IsSystem = isSystem,
            IsReadOnly = !writable,
            Volumes = volumes,
        };
    }

    /// <summary>The mounted volumes per disk number, and the disks that hold Windows, its boot volume or a page file.</summary>
    private static Dictionary<int, List<DriveVolume>> VolumesByDisk(out HashSet<int> systemDisks)
    {
        var result = new Dictionary<int, List<DriveVolume>>();
        systemDisks = [];
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        var systemVolume = WindowsNative.VolumeOf(systemRoot);
        foreach (var volume in WindowsNative.Volumes())
        {
            var disks = WindowsNative.DiskNumbersOf(volume);
            if (disks.Count == 0)
            {
                continue;
            }

            var mountPoints = WindowsNative.MountPointsOf(volume);
            var root = mountPoints.FirstOrDefault() ?? volume;
            var (label, fileSystem, size) = WindowsNative.InformationOf(root);
            var holdsSystem = string.Equals(volume, systemVolume, StringComparison.OrdinalIgnoreCase)
                              || mountPoints.Any(point => File.Exists(Path.Combine(point, "pagefile.sys")) || File.Exists(Path.Combine(point, "hiberfil.sys")));
            foreach (var disk in disks)
            {
                if (holdsSystem)
                {
                    systemDisks.Add(disk);
                }

                if (!result.TryGetValue(disk, out var list))
                {
                    result[disk] = list = [];
                }

                list.Add(new DriveVolume(mountPoints.FirstOrDefault()?.TrimEnd('\\') ?? "", label, fileSystem, size));
            }
        }

        return result;
    }

    /// <summary>Every volume that lies on the disk (\\?\Volume{…} without the backslash: the form that opens).</summary>
    public static List<string> VolumesOn(int number) =>
        WindowsNative.Volumes().Where(volume => WindowsNative.DiskNumbersOf(volume).Contains(number)).Select(volume => volume.TrimEnd('\\')).ToList();

    /// <summary>The drive letters of the volumes on the disk ("E:").</summary>
    public static List<string> LettersOn(int number) =>
        WindowsNative.Volumes().Where(volume => WindowsNative.DiskNumbersOf(volume).Contains(number))
            .SelectMany(WindowsNative.MountPointsOf).Where(point => point.Length == 3).Select(point => point[..2]).ToList();
}
