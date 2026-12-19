using System.Text;
using DiscUtils.Fat;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Imaging;

/// <summary>
/// What comes onto the drive after the image: the own files of the person (into the FAT volume; a folder with everything in it) and the
/// Raspberry Pi setup (into the boot partition, in the style the system on the card understands).
/// </summary>
internal static class Customizer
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

    /// <summary>The Raspberry Pi setup into the boot partition, in the format the system takes.</summary>
    public static string ApplyRaspberryPi(FatFileSystem fat, RaspberryPiJobSetup setup, Action<string> log)
    {
        var (files, addition) = RaspberryPiSetup.Build(setup);
        foreach (var (name, text) in files)
        {
            WriteText(fat, name, text);
        }

        var cmdline = "";
        if (fat.FileExists("cmdline.txt"))
        {
            using var reader = new StreamReader(fat.OpenFile("cmdline.txt", FileMode.Open, FileAccess.Read));
            cmdline = reader.ReadToEnd();
        }

        if (cmdline.Trim().Length == 0)
        {
            throw new InvalidDataException(T("Die Boot-Partition hat keine cmdline.txt – dieses System nimmt die Raspberry-Pi-Einrichtung nicht an.",
                "The boot partition has no cmdline.txt – this system does not take the Raspberry Pi setup."));
        }

        WriteText(fat, "cmdline.txt", RaspberryPiSetup.ExtendCmdline(cmdline, addition));
        log($"Raspberry Pi setup written ({setup.Format})");
        return setup.Format == PiSetupFormat.Script ? T("Einrichtung per firstrun.sh", "Setup via firstrun.sh") : T("Einrichtung per cloud-init", "Setup via cloud-init");
    }

    /// <summary>"drivers/net/x.inf" → "drivers\net\x.inf" (DiscUtils), without leading separators.</summary>
    public static string ToFatPath(string path) => path.Replace('/', '\\').Trim('\\');

    private static string Combine(string folder, string relative) => folder.Length == 0 ? relative : folder + "\\" + relative;
}
