using System.Text.RegularExpressions;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Infrastructure.Disks;

/// <summary>
/// The drives of a Mac, from diskutil: "diskutil list -plist physical" for the whole disks and their partitions, "diskutil info -plist diskN"
/// for bus, removable, internal, model and block size. Internal disks are the system's: they are marked so and never written.
/// </summary>
internal static partial class MacDisks
{
    private const string DevicePrefix = "/dev/disk";

    /// <summary>Tests and the demo run answer diskutil themselves (arguments → plist).</summary>
    internal static Func<string[], string?>? DiskutilForTests { get; set; }

    public static bool IsDevice(string id) => id.StartsWith(DevicePrefix, StringComparison.Ordinal) && WholeDisk().IsMatch(id);

    public static int NumberOf(string id) => int.Parse(id[DevicePrefix.Length..], System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>"/dev/disk4" → "/dev/rdisk4": the raw device, much faster for whole-disk copies.</summary>
    public static string RawDeviceOf(string id) => "/dev/rdisk" + NumberOf(id);

    public static List<TargetDrive> List()
    {
        var listing = Diskutil("list", "-plist", "physical");
        if (listing is null)
        {
            return [];
        }

        var drives = new List<TargetDrive>();
        foreach (var disk in Plist.ParseDictionary(listing).Items("AllDisksAndPartitions"))
        {
            var identifier = disk.Text("DeviceIdentifier");
            if (!WholeDisk().IsMatch(DevicePrefix + identifier[4..]) || Diskutil("info", "-plist", identifier) is not { } infoText)
            {
                continue;
            }

            var info = Plist.ParseDictionary(infoText);
            var volumes = disk.Items("Partitions")
                .Select(partition => new DriveVolume(partition.Text("MountPoint"), partition.Text("VolumeName"), ContentName(partition.Text("Content")), partition.Number("Size")))
                .ToList();
            if (disk.Text("MountPoint").Length > 0)
            {
                volumes.Insert(0, new DriveVolume(disk.Text("MountPoint"), disk.Text("VolumeName"), ContentName(disk.Text("Content")), disk.Number("Size")));
            }

            var internalDisk = info.Flag("Internal") || info.Flag("OSInternalMedia");
            var removable = info.Flag("RemovableMedia") || info.Flag("Removable") || info.Text("RemovableMediaOrExternalDevice") == "Removable";
            var bus = info.Text("BusProtocol") switch
            {
                "USB" => DriveBus.Usb,
                "Secure Digital" or "SD" => DriveBus.SdCard,
                "SATA" => DriveBus.Sata,
                "PCI-Express" or "PCI" or "Apple Fabric" => DriveBus.Nvme,
                "Thunderbolt" => DriveBus.Thunderbolt,
                "FireWire" => DriveBus.FireWire,
                "Disk Image" or "Virtual Interface" => DriveBus.Virtual,
                "" => DriveBus.Unknown,
                _ => DriveBus.Other,
            };
            var size = info.Number("TotalSize") > 0 ? info.Number("TotalSize") : info.Number("Size");
            drives.Add(new TargetDrive
            {
                Id = DevicePrefix + identifier[4..],
                Number = NumberOf(DevicePrefix + identifier[4..]),
                Model = info.Text("MediaName").Length > 0 ? info.Text("MediaName") : info.Text("IORegistryEntryName"),
                Size = size > 0 ? size : disk.Number("Size"),
                SectorSize = info.Number("DeviceBlockSize") is 512 or 4096 ? (int)info.Number("DeviceBlockSize") : 512,
                Bus = bus,
                IsRemovable = removable && !internalDisk,
                IsExternalDisk = !removable && !internalDisk && bus is DriveBus.Usb or DriveBus.Thunderbolt or DriveBus.FireWire,
                IsSystem = internalDisk || volumes.Any(volume => volume.MountPoint == "/"),
                IsReadOnly = info.ContainsKey("WritableMedia") && !info.Flag("WritableMedia"),
                Style = disk.Text("Content") switch
                {
                    "GUID_partition_scheme" => PartitionStyle.Gpt,
                    "FDisk_partition_scheme" => PartitionStyle.Mbr,
                    "" => PartitionStyle.Raw,
                    _ => PartitionStyle.Unknown,
                },
                Volumes = volumes,
            });
        }

        return drives;
    }

    /// <summary>Unmounts every volume of the disk (also busy ones).</summary>
    public static void UnmountDisk(string id) => Run("unmountDisk", "force", id);

    /// <summary>Ejects the disk: it can be pulled out.</summary>
    public static void Eject(string id) => Run("eject", id);

    /// <summary>Mounts what is on the disk now (after writing a new partition table).</summary>
    public static void MountDisk(string id) => Run("mountDisk", id);

    /// <summary>Erases the disk with one volume (exFAT, FAT32) through diskutil.</summary>
    public static void EraseDisk(string id, string fileSystem, string label, string scheme) => Run("eraseDisk", fileSystem, label, scheme, id);

    private static void Run(params string[] arguments)
    {
        if (DiskutilForTests is { } answer)
        {
            answer(arguments);
            return;
        }

        var result = ProcessRunner.Run("/usr/sbin/diskutil", arguments, TimeSpan.FromMinutes(2));
        if (result.ExitCode != 0)
        {
            throw new IOException($"diskutil {arguments[0]}: {result.Error.Trim()} {result.Output.Trim()}".Trim());
        }
    }

    private static string? Diskutil(params string[] arguments)
    {
        if (DiskutilForTests is { } answer)
        {
            return answer(arguments);
        }

        var result = ProcessRunner.Run("/usr/sbin/diskutil", arguments, TimeSpan.FromSeconds(20));
        return result.ExitCode == 0 ? result.Output : null;
    }

    /// <summary>"Windows_FAT_32" → "FAT32", "Linux" → "Linux".</summary>
    private static string ContentName(string content) => content switch
    {
        "DOS_FAT_32" or "Windows_FAT_32" or "Microsoft Basic Data" => "FAT32",
        "Windows_NTFS" => "NTFS",
        "Apple_APFS" => "APFS",
        "Apple_HFS" => "HFS+",
        "EFI" => "EFI",
        _ => content,
    };

    [GeneratedRegex(@"^/dev/disk\d+$")]
    private static partial Regex WholeDisk();
}
