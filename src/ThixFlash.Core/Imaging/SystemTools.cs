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
/// exFAT and NTFS come from the tools of the system: Windows diskpart, macOS diskutil (NTFS only on Windows). FAT32 is ThixFlash's own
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
                throw new NotSupportedException("NTFS kann macOS nicht anlegen – wähle exFAT oder FAT32.");
            }

            MacDisks.EraseDisk(target.Id, "ExFAT", label, scheme == PartitionScheme.Gpt ? "GPT" : "MBR");
            log($"{target.Id} erased as exFAT");
            return;
        }

        throw new NotSupportedException($"{FlashEngine.FileSystemName(fileSystem)} gibt es auf diesem System nicht – wähle FAT32.");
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
                throw new IOException($"diskpart ist fehlgeschlagen: {LastLines(result.Output)}");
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
            return " Den Bootsektor für alte BIOS-Rechner schreibt ThixFlash nur unter Windows und nur für Windows-Images; der Stick startet per UEFI.";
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
            return " Der BIOS-Bootsektor fehlt: Windows hat dem Stick keinen Laufwerksbuchstaben gegeben.";
        }

        var result = ProcessRunner.Run(bootsect, ["/nt60", letter, "/force", "/mbr"], TimeSpan.FromMinutes(2));
        log($"bootsect {letter}: exit {result.ExitCode}");
        return result.Succeeded ? " Der Stick startet auch auf alten BIOS-Rechnern." : $" Der BIOS-Bootsektor ließ sich nicht schreiben ({result.Message}).";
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
            return JobResult.Failed("Windows To Go gibt es nur unter Windows.");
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
            return JobResult.Failed("Es sind keine zwei Laufwerksbuchstaben frei.");
        }

        var (system, windows) = (free[0], free[1]);
        progress.Report(new JobProgress(JobPhase.Partitioning, 0, 0, 0, "Partitionen werden angelegt …"));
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

        progress.Report(new JobProgress(JobPhase.Preparing, 0, 0, 0, "ISO wird eingebunden …"));
        var mounted = Mount(job.ImagePath);
        try
        {
            var image = new[] { "install.wim", "install.esd" }.Select(name => $@"{mounted}:\sources\{name}").FirstOrDefault(File.Exists)
                        ?? throw new IOException("Im ISO ist keine install.wim oder install.esd.");
            var meter = new ProgressMeter(progress, JobPhase.Applying, 1000, "Windows wird installiert (das dauert) …");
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
                return JobResult.Failed($"DISM konnte Windows nicht aufspielen: {apply.Message}");
            }

            progress.Report(new JobProgress(JobPhase.Customizing, 0, 0, 0, "Start wird eingerichtet …"));
            var bcdboot = Path.Combine($@"{windows}:\Windows\System32", "bcdboot.exe");
            var boot = ProcessRunner.Run(File.Exists(bcdboot) ? bcdboot : Path.Combine(Environment.SystemDirectory, "bcdboot.exe"),
                [$@"{windows}:\Windows", "/s", $"{system}:", "/f", "ALL"], TimeSpan.FromMinutes(5));
            if (!boot.Succeeded)
            {
                return JobResult.Failed($"bcdboot ist fehlgeschlagen: {boot.Message}");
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
            return new JobResult { Success = true, Message = $"Windows To Go ist eingerichtet. Starte den Computer vom Laufwerk („{job.DriveName}“)." };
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
        return result.Succeeded && letter != default ? letter : throw new IOException($"Das ISO ließ sich nicht einbinden: {result.Message}");
    }

    private static void Dismount(string iso) =>
        ProcessRunner.Run("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", $"Dismount-DiskImage -ImagePath '{iso.Replace("'", "''", StringComparison.Ordinal)}'"],
            TimeSpan.FromMinutes(1));

    [GeneratedRegex(@"(\d+(?:\.\d+)?)%")]
    private static partial Regex Percent();
}
