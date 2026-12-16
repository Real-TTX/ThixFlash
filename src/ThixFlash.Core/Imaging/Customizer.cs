using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DiscUtils;
using DiscUtils.Ext;
using DiscUtils.Fat;
using DiscUtils.Streams;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Imaging;

/// <summary>
/// What comes onto the drive after the image: the own files of the person (into the FAT volume; a folder with everything in it) and the
/// Raspberry Pi setup (into the boot partition, in the style the system on the card understands).
/// </summary>
internal static partial class Customizer
{
    /// <summary>Copies the own files onto a FAT volume; returns the bytes copied.</summary>
    public static long CopyFiles(FatFileSystem fat, IReadOnlyList<InjectedFile> files, Action<long>? copied, CancellationToken cancellationToken)
    {
        long total = 0;
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = ToFatPath(file.TargetPath);
            if (file.IsEmbedded)
            {
                total += WriteFile(fat, target, new MemoryStream(Convert.FromBase64String(file.ContentBase64)), cancellationToken);
                copied?.Invoke(total);
                continue;
            }

            if (Directory.Exists(file.SourcePath))
            {
                foreach (var path in Directory.EnumerateFiles(file.SourcePath, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(file.SourcePath, path);
                    using var source = File.OpenRead(path);
                    total += WriteFile(fat, Combine(target, ToFatPath(relative)), source, cancellationToken);
                    copied?.Invoke(total);
                }

                continue;
            }

            using var single = File.OpenRead(file.SourcePath);
            total += WriteFile(fat, target, single, cancellationToken);
            copied?.Invoke(total);
        }

        return total;
    }

    /// <summary>The size of the own files (a folder with everything in it).</summary>
    public static long SizeOf(IReadOnlyList<InjectedFile> files) => files.Sum(file =>
        file.IsEmbedded ? (file.ContentBase64.Length * 3L / 4)
        : Directory.Exists(file.SourcePath) ? Directory.EnumerateFiles(file.SourcePath, "*", SearchOption.AllDirectories).Sum(path => new FileInfo(path).Length)
        : File.Exists(file.SourcePath) ? new FileInfo(file.SourcePath).Length : 0);

    /// <summary>Writes a file (its folders are made); returns its length.</summary>
    public static long WriteFile(FatFileSystem fat, string path, Stream content, CancellationToken cancellationToken)
    {
        // the folder on the FAT volume: "\" separates there on every system (Path.GetDirectoryName would see none on macOS)
        var separator = path.LastIndexOf('\\');
        var folder = separator > 0 ? path[..separator] : "";
        if (folder.Length > 0 && !fat.DirectoryExists(folder))
        {
            fat.CreateDirectory(folder);
        }

        using var target = fat.OpenFile(path, FileMode.Create, FileAccess.ReadWrite);
        var buffer = new byte[1 << 20];
        long written = 0;
        int read;
        while ((read = content.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            target.Write(buffer, 0, read);
            written += read;
        }

        return written;
    }

    public static void WriteText(FatFileSystem fat, string path, string text) =>
        WriteFile(fat, ToFatPath(path), new MemoryStream(new UTF8Encoding(false).GetBytes(text)), CancellationToken.None);

    /// <summary>
    /// The Raspberry Pi setup into the boot partition. Which style the system takes is read from its root partition (/etc/os-release),
    /// else from the date in issue.txt (Raspberry Pi OS from October 2025 on is Trixie with cloud-init).
    /// </summary>
    public static string ApplyRaspberryPi(Stream disk, DiskPartition boot, FatFileSystem fat, RaspberryPiJobSetup setup, Action<string> log)
    {
        var system = FindSystem(disk, fat);
        var (files, addition) = RaspberryPiSetup.Build(setup, system);
        foreach (var (name, text) in files)
        {
            WriteText(fat, name, text);
        }

        if (addition.Length > 0 && fat.FileExists("cmdline.txt"))
        {
            string cmdline;
            using (var reader = new StreamReader(fat.OpenFile("cmdline.txt", FileMode.Open, FileAccess.Read)))
            {
                cmdline = reader.ReadToEnd();
            }

            WriteText(fat, "cmdline.txt", RaspberryPiSetup.ExtendCmdline(cmdline, addition));
        }

        var description = system.Codename.Length > 0 ? $"{system.Id} {system.Codename}" : system.Id.Length > 0 ? system.Id : "unknown system";
        log($"Raspberry Pi setup written ({system.Style}, {description})");
        return system.Style == PiSetupStyle.FirstRunScript ? T("Einrichtung per firstrun.sh", "Setup via firstrun.sh") : T("Einrichtung per cloud-init", "Setup via cloud-init");
    }

    private static PiSystem FindSystem(Stream disk, FatFileSystem fat)
    {
        foreach (var partition in PartitionReader.Read(disk).Where(partition => partition.Content == PartitionContent.Linux))
        {
            try
            {
                using var ext = new ExtFileSystem(new SubStream(disk, partition.Start, partition.Length));
                foreach (var path in new[] { @"etc\os-release", @"usr\lib\os-release" })
                {
                    if (ext.FileExists(path))
                    {
                        using var reader = new StreamReader(ext.OpenFile(path, FileMode.Open, FileAccess.Read));
                        return PiSystem.FromOsRelease(reader.ReadToEnd());
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or InvalidFileSystemException or NotSupportedException or ArgumentException or InvalidOperationException)
            {
                // a root partition DiscUtils cannot read (e.g. a newer ext4 feature): the date of the image decides
            }
        }

        if (fat.FileExists("issue.txt"))
        {
            using var reader = new StreamReader(fat.OpenFile("issue.txt", FileMode.Open, FileAccess.Read));
            var match = IssueDate().Match(reader.ReadToEnd());
            if (match.Success && DateTime.TryParseExact(match.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                return date < new DateTime(2023, 10, 1) ? new PiSystem("debian", "bullseye", 11)
                    : date < new DateTime(2025, 10, 1) ? new PiSystem("debian", "bookworm", 12)
                    : new PiSystem("debian", "trixie", 13);
            }
        }

        return PiSystem.Unknown;
    }

    /// <summary>"drivers/net/x.inf" → "drivers\net\x.inf" (DiscUtils), without leading separators.</summary>
    public static string ToFatPath(string path) => path.Replace('/', '\\').Trim('\\');

    private static string Combine(string folder, string relative) => folder.Length == 0 ? relative : folder + "\\" + relative;

    [GeneratedRegex(@"Raspberry Pi reference (\d{4}-\d{2}-\d{2})")]
    private static partial Regex IssueDate();
}
