using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using DiscUtils;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Infrastructure.Disks;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Imaging;

/// <summary>
/// exFAT and NTFS come from the tools of the system: Windows diskpart, macOS diskutil, Linux mkfs.exfat and mkfs.ntfs (NTFS not on macOS). FAT32 is ThixFlash's own
/// (FlashEngine.CreateFatVolume) – it has no 32-GB limit like Windows' format.
/// </summary>
internal static class SystemFormatter
{
    public static void Format(DiskTarget target, FormatFileSystem fileSystem, PartitionScheme scheme, string label, Action<string> log)
    {
        if (OperatingSystem.IsWindows() && target is WindowsDiskTarget)
        {
            var number = WindowsDisks.NumberOf(target.Id);
            Diskpart.Run(
            [
                $"select disk {number}",
                "clean",
                scheme == PartitionScheme.Gpt ? "convert gpt" : "convert mbr",
                "create partition primary",
                $"format fs={(fileSystem == FormatFileSystem.Ntfs ? "ntfs" : "exfat")} quick label=\"{label}\"",
                "assign",
            ], log);
            return;
        }

        if (OperatingSystem.IsMacOS() && target is MacDiskTarget)
        {
            if (fileSystem == FormatFileSystem.Ntfs)
            {
                throw new NotSupportedException(T("NTFS kann macOS nicht anlegen – wähle exFAT oder FAT32.", "macOS cannot create NTFS – choose exFAT or FAT32."));
            }

            MacDisks.EraseDisk(target.Id, "ExFAT", label, scheme == PartitionScheme.Gpt ? "GPT" : "MBR");
            log($"{target.Id} erased as exFAT");
            return;
        }

        if (OperatingSystem.IsLinux() && target is LinuxDiskTarget)
        {
            LinuxDisks.TakeApart(target.Id);
            LinuxDrives.Erase(target.Id, fileSystem == FormatFileSystem.Ntfs, scheme == PartitionScheme.Gpt, label, log);
            return;
        }

        throw new NotSupportedException(F("{0} gibt es auf diesem System nicht – wähle FAT32.", "{0} is not available on this system – choose FAT32.", FlashEngine.FileSystemName(fileSystem)));
    }
}

/// <summary>diskpart with a script (Windows; the worker has administrator rights).</summary>
[SupportedOSPlatform("windows")]
internal static class Diskpart
{
    public static string Run(IReadOnlyList<string> commands, Action<string> log)
    {
        var script = Path.Combine(Path.GetTempPath(), $"thixflash-diskpart-{Guid.NewGuid():N}.txt");
        File.WriteAllText(script, string.Join("\r\n", commands.Append("exit")) + "\r\n", Encoding.ASCII);
        try
        {
            var result = ProcessRunner.Run(Path.Combine(Environment.SystemDirectory, "diskpart.exe"), ["/s", script], TimeSpan.FromMinutes(10));
            log($"diskpart: exit {result.ExitCode}");
            if (!result.Succeeded)
            {
                throw new IOException(F("diskpart ist fehlgeschlagen: {0}", "diskpart failed: {0}", LastLines(result.Output)));
            }

            return result.Output;
        }
        finally
        {
            File.Delete(script);
        }
    }

    private static string LastLines(string output) =>
        string.Join(" ", output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(3));
}

/// <summary>
/// The boot sector for an old BIOS on a Windows setup stick (MBR): bootsect.exe from the ISO writes the code of the MBR and of the FAT32
/// volume, which needs the volume mounted with a drive letter – only on Windows.
/// </summary>
internal static class BiosBoot
{
    public static string Install(FlashJob job, DiscFileSystem iso, string temp, Action<string> log)
    {
        if (!OperatingSystem.IsWindows() || !WindowsDisks.IsDevice(job.DriveId) || !iso.FileExists(@"boot\bootsect.exe"))
        {
            return T(" Den Bootsektor für alte BIOS-Rechner schreibt ThixFlash nur unter Windows und nur für Windows-Images; der Stick startet per UEFI.",
                " ThixFlash writes the boot sector for old BIOS computers only on Windows and only for Windows images; the stick starts via UEFI.");
        }

        return InstallOnWindows(job, iso, temp, log);
    }

    [SupportedOSPlatform("windows")]
    private static string InstallOnWindows(FlashJob job, DiscFileSystem iso, string temp, Action<string> log)
    {
        Directory.CreateDirectory(temp);
        var bootsect = Path.Combine(temp, "bootsect.exe");
        using (var input = iso.OpenFile(@"boot\bootsect.exe", FileMode.Open, FileAccess.Read))
        using (var output = File.Create(bootsect))
        {
            input.CopyTo(output);
        }

        var number = WindowsDisks.NumberOf(job.DriveId);
        string? letter = null;
        for (var attempt = 0; attempt < 40 && letter is null; attempt++)
        {
            letter = WindowsDisks.LettersOn(number).FirstOrDefault();
            if (letter is null)
            {
                Thread.Sleep(250);
            }
        }

        if (letter is null)
        {
            return T(" Der BIOS-Bootsektor fehlt: Windows hat dem Stick keinen Laufwerksbuchstaben gegeben.", " The BIOS boot sector is missing: Windows did not give the stick a drive letter.");
        }

        var result = ProcessRunner.Run(bootsect, ["/nt60", letter, "/force", "/mbr"], TimeSpan.FromMinutes(2));
        log($"bootsect {letter}: exit {result.ExitCode}");
        return result.Succeeded
            ? T(" Der Stick startet auch auf alten BIOS-Rechnern.", " The stick also starts on old BIOS computers.")
            : F(" Der BIOS-Bootsektor ließ sich nicht schreiben ({0}).", " The BIOS boot sector could not be written ({0}).", result.Message);
    }
}

/// <summary>
/// Windows To Go: a Windows that runs from the drive (Windows only, from a Windows installer). diskpart makes a FAT32 system partition and an
/// NTFS partition, PowerShell mounts the ISO, DISM applies the chosen edition, bcdboot makes it start; the internal disks of the computer it
/// runs on stay offline (SAN policy), the Windows options go to Windows\Panther\unattend.xml.
/// </summary>
internal static partial class WindowsToGo
{
    public static JobResult Run(FlashJob job, IProgress<JobProgress> progress, Action<string> log, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows() || !WindowsDisks.IsDevice(job.DriveId))
        {
            return JobResult.Failed(T("Windows To Go gibt es nur unter Windows.", "Windows To Go is only available on Windows."));
        }

        return RunOnWindows(job, progress, log, cancellationToken);
    }

    [SupportedOSPlatform("windows")]
    private static JobResult RunOnWindows(FlashJob job, IProgress<JobProgress> progress, Action<string> log, CancellationToken cancellationToken)
    {
        var number = WindowsDisks.NumberOf(job.DriveId);
        var free = FreeLetters().Take(2).ToList();
        if (free.Count < 2)
        {
            return JobResult.Failed(T("Es sind keine zwei Laufwerksbuchstaben frei.", "There are not two free drive letters."));
        }

        var (system, windows) = (free[0], free[1]);
        progress.Report(new JobProgress(JobPhase.Partitioning, 0, 0, 0, T("Partitionen werden angelegt …", "Creating the partitions …")));
        var gpt = job.Scheme == PartitionScheme.Gpt;
        Diskpart.Run(
        [
            $"select disk {number}",
            "clean",
            gpt ? "convert gpt" : "convert mbr",
            "create partition primary size=350",
            "format fs=fat32 quick label=\"SYSTEM\"",
            gpt ? "rem system" : "active",
            $"assign letter={system}",
            "create partition primary",
            $"format fs=ntfs quick label=\"{FlashEngine.VolumeLabel(job.VolumeLabel, "WINDOWS")}\"",
            $"assign letter={windows}",
        ], log);
        cancellationToken.ThrowIfCancellationRequested();

        progress.Report(new JobProgress(JobPhase.Preparing, 0, 0, 0, T("ISO wird eingebunden …", "Mounting the ISO …")));
        var mounted = Mount(job.ImagePath);
        try
        {
            var image = new[] { "install.wim", "install.esd" }.Select(name => $@"{mounted}:\sources\{name}").FirstOrDefault(File.Exists)
                        ?? throw new IOException(T("Im ISO ist keine install.wim oder install.esd.", "The ISO contains no install.wim or install.esd."));
            var meter = new ProgressMeter(progress, JobPhase.Applying, 1000, T("Windows wird installiert (das dauert) …", "Installing Windows (this takes a while) …"));
            var dism = Path.Combine(Environment.SystemDirectory, "dism.exe");
            var apply = ProcessRunner.RunAsync(dism, ["/Apply-Image", $"/ImageFile:{image}", $"/Index:{job.WindowsEdition}", $@"/ApplyDir:{windows}:\", "/English"],
                line =>
                {
                    var match = Percent().Match(line);
                    if (match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var percent))
                    {
                        meter.Report((long)(percent * 10));
                    }
                }, cancellationToken: cancellationToken).GetAwaiter().GetResult();
            cancellationToken.ThrowIfCancellationRequested();
            if (!apply.Succeeded)
            {
                return JobResult.Failed(F("DISM konnte Windows nicht aufspielen: {0}", "DISM could not apply Windows: {0}", apply.Message));
            }

            progress.Report(new JobProgress(JobPhase.Customizing, 0, 0, 0, T("Start wird eingerichtet …", "Making the drive bootable …")));
            var bcdboot = Path.Combine($@"{windows}:\Windows\System32", "bcdboot.exe");
            var boot = ProcessRunner.Run(File.Exists(bcdboot) ? bcdboot : Path.Combine(Environment.SystemDirectory, "bcdboot.exe"),
                [$@"{windows}:\Windows", "/s", $"{system}:", "/f", "ALL"], TimeSpan.FromMinutes(5));
            if (!boot.Succeeded)
            {
                return JobResult.Failed(F("bcdboot ist fehlgeschlagen: {0}", "bcdboot failed: {0}", boot.Message));
            }

            // the internal disks of the computer it starts on stay offline (no accidental changes to them)
            var sanPolicy = Path.Combine(Path.GetTempPath(), $"thixflash-san-{Guid.NewGuid():N}.xml");
            File.WriteAllText(sanPolicy, SanPolicyXml, Encoding.UTF8);
            ProcessRunner.Run(dism, [$@"/Image:{windows}:\", $"/Apply-Unattend:{sanPolicy}", "/English"], TimeSpan.FromMinutes(5));
            File.Delete(sanPolicy);

            if (!job.Windows.IsEmpty)
            {
                var panther = $@"{windows}:\Windows\Panther";
                Directory.CreateDirectory(panther);
                File.WriteAllText(Path.Combine(panther, "unattend.xml"), WindowsUnattend.Build(job.Windows, forInstalledWindows: true), new UTF8Encoding(false));
            }

            ProcessRunner.Run(Path.Combine(Environment.SystemDirectory, "mountvol.exe"), [$"{system}:", "/D"], TimeSpan.FromSeconds(30));
            return new JobResult { Success = true, Message = F("Windows To Go ist eingerichtet. Starte den Computer vom Laufwerk („{0}“).",
                "Windows To Go is set up. Start the computer from the drive (“{0}”).", job.DriveName) };
        }
        finally
        {
            Dismount(job.ImagePath);
        }
    }

    private const string SanPolicyXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <unattend xmlns="urn:schemas-microsoft-com:unattend">
          <settings pass="offlineServicing">
            <component name="Microsoft-Windows-PartitionManager" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
              <SanPolicy>4</SanPolicy>
            </component>
            <component name="Microsoft-Windows-PartitionManager" processorArchitecture="arm64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
              <SanPolicy>4</SanPolicy>
            </component>
          </settings>
        </unattend>
        """;

    private static IEnumerable<char> FreeLetters()
    {
        var used = DriveInfo.GetDrives().Select(drive => char.ToUpperInvariant(drive.Name[0])).ToHashSet();
        for (var letter = 'Z'; letter >= 'H'; letter--)
        {
            if (!used.Contains(letter))
            {
                yield return letter;
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static char Mount(string iso)
    {
        var script = $"$d = Mount-DiskImage -ImagePath '{iso.Replace("'", "''", StringComparison.Ordinal)}' -PassThru; ($d | Get-Volume).DriveLetter";
        var result = ProcessRunner.Run("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", script], TimeSpan.FromMinutes(2));
        var letter = result.Output.Trim().FirstOrDefault(char.IsLetter);
        return result.Succeeded && letter != default ? letter : throw new IOException(F("Das ISO ließ sich nicht einbinden: {0}", "The ISO could not be mounted: {0}", result.Message));
    }

    private static void Dismount(string iso) =>
        ProcessRunner.Run("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", $"Dismount-DiskImage -ImagePath '{iso.Replace("'", "''", StringComparison.Ordinal)}'"],
            TimeSpan.FromMinutes(1));

    [GeneratedRegex(@"(\d+(?:\.\d+)?)%")]
    private static partial Regex Percent();
}
