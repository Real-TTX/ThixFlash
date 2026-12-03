using ThixFlash.Core.Business;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;

namespace ThixFlash;

/// <summary>The German words of the model values (drives, images, jobs).</summary>
internal static class Texts
{
    /// <summary>"vor 3 Min." / "Heute, 14:28" …</summary>
    public static string Ago(DateTimeOffset value)
    {
        var span = AppClock.UtcNow - value.ToUniversalTime();
        return span.TotalMinutes < 1 ? "gerade eben"
            : span.TotalMinutes < 60 ? $"vor {(int)span.TotalMinutes} Min."
            : Ui.FormatTime(value);
    }

    /// <summary>"1 Profil", "3 Profile".</summary>
    public static string Count(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{Ui.FormatCount(count)} {many}";

    public static string BusName(DriveBus bus) => bus switch
    {
        DriveBus.Usb => "USB",
        DriveBus.SdCard => "SD-Karte",
        DriveBus.Sata => "SATA",
        DriveBus.Nvme => "NVMe",
        DriveBus.Thunderbolt => "Thunderbolt",
        DriveBus.FireWire => "FireWire",
        DriveBus.Virtual => "Virtuell",
        _ => "Unbekannt",
    };

    /// <summary>"USB-Stick", "SD-Karte", "Externe Festplatte", "Image-Datei".</summary>
    public static string DriveKind(TargetDrive drive) =>
        drive.IsFile ? "Image-Datei"
        : drive.Bus == DriveBus.SdCard ? "Speicherkarte"
        : drive.IsExternalDisk ? "Externe Festplatte"
        : drive.Bus == DriveBus.Usb ? "USB-Stick"
        : "Wechseldatenträger";

    public static string DriveIcon(TargetDrive drive) => drive.Bus == DriveBus.SdCard ? "layers" : drive.IsExternalDisk ? "server" : "hard-drive";

    /// <summary>"SanDisk Ultra · 29,8 GB · E:".</summary>
    public static string DriveLine(TargetDrive drive) =>
        string.Join(" · ", new[] { drive.Name, Ui.FormatSize(drive.Size), drive.MountPoints }.Where(part => part.Length > 0));

    public static string FlavorName(ImageFlavor flavor) => flavor switch
    {
        ImageFlavor.WindowsInstaller => "Windows",
        ImageFlavor.Linux => "Linux",
        ImageFlavor.RaspberryPi => "Raspberry Pi",
        ImageFlavor.Unraid => "Unraid",
        _ => "Image",
    };

    public static string FlavorIcon(ImageFlavor flavor) => flavor switch
    {
        ImageFlavor.WindowsInstaller => "monitor",
        ImageFlavor.Linux => "terminal",
        ImageFlavor.RaspberryPi => "server",
        ImageFlavor.Unraid => "database",
        _ => "image",
    };

    public static string CompressionName(ImageCompression compression) => compression switch
    {
        ImageCompression.Gzip => "gzip",
        ImageCompression.Xz => "xz",
        ImageCompression.Zip => "ZIP",
        ImageCompression.Bzip2 => "bzip2",
        ImageCompression.Zstd => "zstd",
        _ => "",
    };

    public static string SchemeName(PartitionScheme scheme) => scheme == PartitionScheme.Gpt ? "GPT – für UEFI (empfohlen)" : "MBR – für UEFI und ältere BIOS";

    public static string BackupFormatName(BackupFormat format) => format switch
    {
        BackupFormat.ImgGz => ".img.gz – gepackt (leere Bereiche fast ohne Platz)",
        BackupFormat.Zip => ".zip – gepackt, öffnet sich überall",
        _ => ".img – ungepackt, Byte für Byte",
    };

    public static string BackupExtension(BackupFormat format) => format switch
    {
        BackupFormat.ImgGz => ".img.gz",
        BackupFormat.Zip => ".zip",
        _ => ".img",
    };

    public static string FileSystemName(FormatFileSystem fileSystem) => fileSystem switch
    {
        FormatFileSystem.ExFat => "exFAT – große Dateien, Windows und Mac",
        FormatFileSystem.Ntfs => "NTFS – Windows",
        _ => "FAT32 – überall lesbar (Dateien bis 4 GB)",
    };

    public static string PhaseName(JobPhase phase) => phase switch
    {
        JobPhase.Preparing => "Vorbereiten",
        JobPhase.Unmounting => "Aushängen",
        JobPhase.Partitioning => "Partitionieren",
        JobPhase.Writing => "Schreiben",
        JobPhase.Copying => "Kopieren",
        JobPhase.Splitting => "install.wim teilen",
        JobPhase.Customizing => "Einrichten",
        JobPhase.Verifying => "Prüfen",
        JobPhase.Reading => "Lesen",
        JobPhase.Formatting => "Formatieren",
        JobPhase.Applying => "Windows aufspielen",
        _ => "Abschließen",
    };

    /// <summary>"Ubuntu auf SanDisk Ultra" / "Sicherung von SanDisk Ultra" / "SanDisk Ultra formatieren".</summary>
    public static string JobTitle(FlashJob job) => job.Kind switch
    {
        JobKind.Backup => $"Sicherung von {job.DriveName}",
        JobKind.Format => $"{job.DriveName} formatieren",
        _ => $"{Path.GetFileName(job.ImagePath)} auf {job.DriveName}",
    };

    /// <summary>"12,4 MB/s".</summary>
    public static string Speed(double bytesPerSecond) => bytesPerSecond < 1 ? "" : Ui.FormatSize((long)bytesPerSecond) + "/s";

    public static string HistoryKind(HistoryEntry entry) => entry.Kind switch
    {
        JobKind.Backup => "Sicherung",
        JobKind.Format => "Formatiert",
        _ => entry.Mode switch
        {
            WriteMode.Files => "Geschrieben (ISO-Modus)",
            WriteMode.WindowsToGo => "Windows To Go",
            _ => "Geschrieben",
        },
    };

    public static string HistoryState(HistoryEntry entry) => entry.Success ? "Erfolgreich" : entry.Cancelled ? "Abgebrochen" : "Fehlgeschlagen";

    public static string HistoryToken(HistoryEntry entry) => entry.Success ? "Mat.Success" : entry.Cancelled ? "Mat.TextFaint" : "Mat.Danger";

    /// <summary>The profile's kind for the list.</summary>
    public static string ProfileKind(Profile profile) => profile.Flavor switch
    {
        ImageFlavor.RaspberryPi => "Raspberry Pi",
        ImageFlavor.Unraid => "Unraid",
        ImageFlavor.WindowsInstaller => "Windows",
        ImageFlavor.Linux => "Linux",
        _ => "Image",
    };

    public static string CloudState(SyncState state) => state switch
    {
        SyncState.Synced => "In der Cloud",
        SyncState.Pending => "Wird abgeglichen",
        _ => "Nur auf diesem Gerät",
    };

    /// <summary>"1 Min. 12 s".</summary>
    public static string Duration(double seconds) => Ui.FormatDuration(TimeSpan.FromSeconds(seconds));

    /// <summary>The words of a FlashService constant (tests read them too).</summary>
    public static string DriveHint(int hiddenExternal) => hiddenExternal == 0
        ? "Stecke einen USB-Stick oder eine Speicherkarte ein – sie erscheinen hier von selbst."
        : $"Stecke einen USB-Stick oder eine Speicherkarte ein. {(hiddenExternal == 1 ? "Eine externe Festplatte ist" : $"{hiddenExternal} externe Festplatten sind")} ausgeblendet (Einstellungen › Schreiben).";
}
