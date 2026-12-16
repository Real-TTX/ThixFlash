using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using DiscUtils;
using DiscUtils.Fat;
using DiscUtils.Iso9660;
using DiscUtils.Streams;
using DiscUtils.Udf;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Imaging;

/// <summary>
/// Looks into an image file and says what it is (ImageInfo): packed or not, an ISO (Windows installer, Linux, hybrid or not, UEFI/BIOS,
/// the largest file, the Windows editions) or a disk image (its partitions, a Raspberry Pi system) – and how it can be written.
/// </summary>
internal static partial class ImageInspector
{
    /// <summary>A packed disk image: so much of its start is unpacked to look at its partition table and boot partition.</summary>
    private const int PackedPrefix = 72 * 1024 * 1024;

    public static ImageInfo Inspect(string path, bool canWindowsToGo)
    {
        var fileSize = new FileInfo(path).Length;
        if (InspectArchive(path, fileSize) is { } archive)
        {
            return archive;
        }

        using var source = ImageSource.Open(path);
        if (source.Compression != ImageCompression.None)
        {
            return InspectPackedDisk(path, fileSize, source);
        }

        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        if (IsIso(file))
        {
            return InspectIso(path, fileSize, file, canWindowsToGo);
        }

        return InspectDisk(path, fileSize, file, ImageCompression.None, fileSize, fileSize);
    }

    /// <summary>An ISO 9660 or UDF file system (the volume descriptors from 32 KiB on).</summary>
    public static bool IsIso(Stream stream)
    {
        var descriptors = PartitionReader.ReadAt(stream, 32768, 2048 * 8);
        for (var offset = 0; offset + 6 <= descriptors.Length; offset += 2048)
        {
            var id = Encoding.ASCII.GetString(descriptors, offset + 1, 5);
            if (id is "CD001" or "BEA01" or "NSR02" or "NSR03")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The files of an ISO: UDF when it has one (Windows installers keep their files only there), else ISO 9660 with Joliet.</summary>
    public static DiscFileSystem OpenIso(Stream iso)
    {
        iso.Position = 0;
        if (UdfReader.Detect(iso))
        {
            iso.Position = 0;
            return new UdfReader(iso);
        }

        iso.Position = 0;
        return new CDReader(iso, joliet: true);
    }

    /// <summary>
    /// A path of the ISO as it goes onto the drive: "/" between the parts, without the version ";1" and the dot ISO 9660 gives a name without
    /// extension ("BOOTMGR." → "BOOTMGR").
    /// </summary>
    public static string CleanPath(string path) => string.Join('/', path.Replace('\\', '/').Trim('/').Split('/').Select(part =>
    {
        var version = part.LastIndexOf(';');
        var name = version > 0 ? part[..version] : part;
        return name.EndsWith('.') && name.Length > 1 ? name[..^1] : name;
    }));

    /// <summary>Every file of the ISO with its length (paths with "\", as DiscUtils gives them, without a leading one).</summary>
    public static List<(string Path, long Length)> FilesOf(DiscFileSystem iso) =>
        iso.GetFiles("", "*.*", SearchOption.AllDirectories)
            .Select(file => (file.TrimStart('\\'), iso.GetFileLength(file)))
            .ToList();

    private static ImageInfo InspectIso(string path, long fileSize, FileStream file, bool canWindowsToGo)
    {
        var head = PartitionReader.ReadAt(file, 0, 1024);
        var hybrid = head.Length == 1024 && head[510] == 0x55 && head[511] == 0xAA && PartitionReader.Read(file).Count > 0;
        using var iso = OpenIso(file);
        var files = FilesOf(iso);
        bool Has(string name) => files.Any(entry => string.Equals(CleanPath(entry.Path), name, StringComparison.OrdinalIgnoreCase));
        bool HasFolder(string name) => files.Any(entry => CleanPath(entry.Path).StartsWith(name + "/", StringComparison.OrdinalIgnoreCase));

        // the path as the file system names it ("BOOTMGR." in ISO 9660), to open it
        string? Find(string name) => files.Select(entry => entry.Path).FirstOrDefault(entry => string.Equals(CleanPath(entry), name, StringComparison.OrdinalIgnoreCase));

        var label = iso.VolumeLabel?.Trim() ?? "";
        var hasEfi = files.Any(entry => EfiLoader().IsMatch(CleanPath(entry.Path)));
        var hasBios = (iso is CDReader { HasBootImage: true }) || Has("bootmgr") || HasFolder("isolinux") || HasFolder("syslinux") || Has("boot/grub/i386-pc/eltorito.img");
        var largest = files.Count > 0 ? files.MaxBy(entry => entry.Length) : ("", 0L);
        var total = files.Sum(entry => entry.Length);

        var windowsImage = new[] { "sources/install.wim", "sources/install.esd" }.FirstOrDefault(Has);
        if (windowsImage is not null && (Has("bootmgr") || Has("setup.exe") || Has("sources/setup.exe")))
        {
            var (editions, build) = ReadEditions(iso, Find(windowsImage)!);
            var isWindows11 = build >= 22000 || label.Contains("WIN11", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(path).Contains("Win11", StringComparison.OrdinalIgnoreCase);
            var version = isWindows11 ? "Windows 11" : build >= 10240 || editions.Count > 0 ? "Windows 10" : "Windows";
            return new ImageInfo
            {
                Path = path,
                FileSize = fileSize,
                ContentSize = fileSize,
                Kind = ImageKind.Iso,
                Flavor = ImageFlavor.WindowsInstaller,
                Title = F("{0} – Installation", "{0} – Installer", version),
                Label = label,
                IsHybrid = false,
                HasEfiBoot = hasEfi,
                HasBiosBoot = hasBios,
                LargestFile = largest.Item1.Replace('\\', '/'),
                LargestFileSize = largest.Item2,
                Editions = editions,
                IsWindows11 = isWindows11,
                Modes = canWindowsToGo ? [WriteMode.Files, WriteMode.WindowsToGo] : [WriteMode.Files],
                RequiredSize = total + total / 20,
            };
        }

        // Proxmox (VE, Backup Server, Mail Gateway): .cd-info and .pve-cd-id.txt next to the folder proxmox – without Rock Ridge "_CD_INFO"
        var cdInfo = files.Select(entry => entry.Path).FirstOrDefault(entry => ProxmoxCdInfo().IsMatch(CleanPath(entry)));
        var needsWholeIso = cdInfo is not null && HasFolder("proxmox");

        var title = (needsWholeIso ? ProxmoxTitle(iso, cdInfo!) : null) ?? LinuxTitle(iso, Find(".disk/info")) ?? (label.Length > 0 ? label : PrettyName(path));
        var isLinux = needsWholeIso || HasFolder("casper") || HasFolder("live") || HasFolder("isolinux") || HasFolder("boot/grub") || HasFolder("arch") || HasFolder("images") || Has(".disk/info");
        IReadOnlyList<WriteMode> modes = needsWholeIso ? [WriteMode.Raw] : hybrid ? [WriteMode.Raw, WriteMode.Files] : hasEfi ? [WriteMode.Files, WriteMode.Raw] : [WriteMode.Raw];
        return new ImageInfo
        {
            Path = path,
            FileSize = fileSize,
            ContentSize = fileSize,
            Kind = ImageKind.Iso,
            Flavor = isLinux ? ImageFlavor.Linux : ImageFlavor.Other,
            Title = title,
            Label = label,
            IsHybrid = hybrid,
            NeedsWholeIso = needsWholeIso,
            HasEfiBoot = hasEfi,
            HasBiosBoot = hasBios,
            LargestFile = largest.Item1.Replace('\\', '/'),
            LargestFileSize = largest.Item2,
            Modes = modes,
            RequiredSize = Math.Max(fileSize, total + total / 20),
        };
    }

    private static (List<WindowsEdition>, int) ReadEditions(DiscFileSystem iso, string windowsImage)
    {
        try
        {
            using var wim = iso.OpenFile(windowsImage, FileMode.Open, FileAccess.Read);
            return WimInfo.Read(wim);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or NotSupportedException)
        {
            return ([], 0);
        }
    }

    /// <summary>"Ubuntu 24.04.1 LTS" from .disk/info (Ubuntu, Debian, Mint) – the first words up to the code name in quotes.</summary>
    private static string? LinuxTitle(DiscFileSystem iso, string? info)
    {
        if (info is null)
        {
            return null;
        }

        try
        {
            using var stream = iso.OpenFile(info, FileMode.Open, FileAccess.Read);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var line = (reader.ReadLine() ?? "").Trim();
            var quote = line.IndexOf('"');
            var title = (quote > 0 ? line[..quote] : line).Trim().TrimEnd('-').Trim();
            return title.Length > 0 ? title : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>"Proxmox VE 9.3" from .cd-info (PRODUCTLONG='Proxmox VE', RELEASE='9.3').</summary>
    private static string? ProxmoxTitle(DiscFileSystem iso, string cdInfo)
    {
        try
        {
            using var stream = iso.OpenFile(cdInfo, FileMode.Open, FileAccess.Read);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            while (reader.ReadLine() is { } line)
            {
                var equals = line.IndexOf('=');
                if (equals > 0)
                {
                    values[line[..equals].Trim()] = line[(equals + 1)..].Trim().Trim('\'', '"');
                }
            }

            var product = values.GetValueOrDefault("PRODUCTLONG", "");
            var release = values.GetValueOrDefault("RELEASE", "");
            var title = $"{product} {release}".Trim();
            return product.Length > 0 && title.All(character => !char.IsControl(character)) ? title : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>A zip that is not one image but the files of a stick: Unraid (null: some other file).</summary>
    private static ImageInfo? InspectArchive(string path, long fileSize)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        if (ImageSource.Sniff(file) != ImageCompression.Zip)
        {
            return null;
        }

        file.Position = 0;
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        if (!UnraidSetup.IsUnraid(zip))
        {
            return null;
        }

        var version = UnraidSetup.VersionOf(zip, Path.GetFileName(path));
        var files = zip.Entries.Where(entry => !entry.FullName.EndsWith('/')).ToList();
        var largest = files.MaxBy(entry => entry.Length);
        var total = files.Sum(entry => entry.Length);
        return new ImageInfo
        {
            Path = path,
            FileSize = fileSize,
            ContentSize = total,
            Kind = ImageKind.Archive,
            Compression = ImageCompression.Zip,
            Flavor = ImageFlavor.Unraid,
            Title = version.Length > 0 ? $"Unraid OS {version}" : "Unraid OS",
            Label = UnraidSetup.VolumeLabel,
            HasEfiBoot = true,
            HasBiosBoot = false,
            LargestFile = largest is null ? "" : UnraidSetup.Clean(largest.FullName),
            LargestFileSize = largest?.Length ?? 0,
            Modes = [WriteMode.Files],
            RequiredSize = total + total / 20,
        };
    }

    private static ImageInfo InspectPackedDisk(string path, long fileSize, ImageSource source)
    {
        // the start of the image: enough for the partition table and the boot partition of a Raspberry Pi system (from 4 MiB on)
        var prefix = new MemoryStream();
        var buffer = new byte[1 << 20];
        while (prefix.Length < PackedPrefix)
        {
            var read = source.Content.Read(buffer, 0, buffer.Length);
            if (read <= 0)
            {
                break;
            }

            prefix.Write(buffer, 0, read);
        }

        prefix.Position = 0;
        if (IsIso(prefix))
        {
            // a packed ISO: written byte for byte (its files are not reachable without unpacking all of it)
            return new ImageInfo
            {
                Path = path,
                FileSize = fileSize,
                ContentSize = source.ContentLength,
                Kind = ImageKind.Iso,
                Compression = source.Compression,
                Flavor = ImageFlavor.Linux,
                Title = PrettyName(path),
                IsHybrid = true,
                Modes = [WriteMode.Raw],
                RequiredSize = source.ContentLength ?? fileSize,
            };
        }

        var known = source.ContentLength ?? (source.Compression == ImageCompression.None ? fileSize : 0);
        return InspectDisk(path, fileSize, new PrefixStream(prefix, Math.Max(known, prefix.Length)), source.Compression, source.ContentLength, known);
    }

    private static ImageInfo InspectDisk(string path, long fileSize, Stream disk, ImageCompression compression, long? contentSize, long requiredSize)
    {
        var partitions = PartitionReader.Read(disk);
        var fat = partitions.FirstOrDefault(partition => partition.IsFatLike && PartitionReader.HasFatAt(disk, partition.Start));
        var isPi = false;
        var title = PrettyName(path);
        if (fat is not null)
        {
            (isPi, var piTitle) = LookForRaspberryPi(disk, fat);
            if (piTitle is not null)
            {
                title = piTitle;
            }
        }

        var end = partitions.Where(partition => partition.Content != PartitionContent.Protective).Select(partition => partition.End).DefaultIfEmpty(0).Max();
        return new ImageInfo
        {
            Path = path,
            FileSize = fileSize,
            ContentSize = contentSize,
            Kind = partitions.Count > 0 || compression != ImageCompression.None || RawExtension().IsMatch(path) ? ImageKind.RawDisk : ImageKind.Unknown,
            Compression = compression,
            Flavor = isPi ? ImageFlavor.RaspberryPi : partitions.Any(partition => partition.Content == PartitionContent.Linux) ? ImageFlavor.Linux : ImageFlavor.Other,
            Title = title,
            HasFatPartition = fat is not null,
            HasEfiBoot = partitions.Any(partition => partition.Content == PartitionContent.EfiSystem),
            Modes = [WriteMode.Raw],
            // a packed image of unknown size needs at least as much as its partitions reach
            RequiredSize = Math.Max(requiredSize, end),
        };
    }

    /// <summary>A boot partition of a Raspberry Pi (config.txt with start*.elf or bootcode.bin or kernel*.img) and its name from issue.txt.</summary>
    private static (bool IsPi, string? Title) LookForRaspberryPi(Stream disk, DiskPartition partition)
    {
        try
        {
            using var fat = new FatFileSystem(new SubStream(disk, partition.Start, partition.Length), Ownership.None);
            var names = fat.GetFiles("").Select(file => Path.GetFileName(file).ToLowerInvariant()).ToHashSet();
            var isPi = names.Contains("config.txt") && (names.Contains("bootcode.bin") || names.Contains("start4.elf") || names.Contains("start.elf")
                                                        || names.Any(name => name.StartsWith("kernel", StringComparison.Ordinal) && name.EndsWith(".img", StringComparison.Ordinal)));
            if (!isPi)
            {
                return (false, null);
            }

            if (names.Contains("issue.txt"))
            {
                using var stream = fat.OpenFile("issue.txt", FileMode.Open, FileAccess.Read);
                using var reader = new StreamReader(stream);
                var issue = reader.ReadToEnd();
                if (issue.Contains("Raspberry Pi reference", StringComparison.OrdinalIgnoreCase))
                {
                    return (true, "Raspberry Pi OS");
                }
            }

            return (true, null);
        }
        catch (Exception exception) when (exception is IOException or InvalidFileSystemException or ArgumentException or InvalidOperationException)
        {
            return (false, null);
        }
    }

    /// <summary>"ubuntu-24.04.1-desktop-amd64.iso" → "ubuntu 24.04.1 desktop amd64".</summary>
    internal static string PrettyName(string path)
    {
        var name = Path.GetFileName(path);
        foreach (var extension in new[] { ".xz", ".gz", ".zip", ".bz2", ".zst", ".img", ".iso", ".raw", ".bin" })
        {
            if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^extension.Length];
            }
        }

        return name.Replace('_', ' ').Replace("-", " ", StringComparison.Ordinal).Trim();
    }

    [GeneratedRegex(@"^efi/boot/boot(x64|ia32|aa64|arm|riscv64)\.efi$", RegexOptions.IgnoreCase)]
    private static partial Regex EfiLoader();

    [GeneratedRegex(@"^[._]cd[-_]info$", RegexOptions.IgnoreCase)]
    private static partial Regex ProxmoxCdInfo();

    [GeneratedRegex(@"\.(img|raw|bin|dd)$", RegexOptions.IgnoreCase)]
    private static partial Regex RawExtension();
}

/// <summary>The unpacked start of an image, as long as the whole image (beyond the start: zeros).</summary>
internal sealed class PrefixStream(MemoryStream prefix, long length) : Stream
{
    private long _position;

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => length;

    public override long Position
    {
        get => _position;
        set => _position = value;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        count = (int)Math.Min(count, Math.Max(0, length - _position));
        var fromPrefix = (int)Math.Clamp(prefix.Length - _position, 0, count);
        if (fromPrefix > 0)
        {
            Array.Copy(prefix.GetBuffer(), _position, buffer, offset, fromPrefix);
        }

        Array.Clear(buffer, offset + fromPrefix, count - fromPrefix);
        _position += count;
        return count;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => _position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => _position + offset,
        _ => length + offset,
    };

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
