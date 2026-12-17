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
        return span.TotalMinutes < 1 ? T("gerade eben", "just now")
            : span.TotalMinutes < 60 ? F("vor {0} Min.", "{0} min ago", (int)span.TotalMinutes)
            : Ui.FormatTime(value);
    }

    /// <summary>"1 Profil", "3 Profile" (pass the words as pairs: <c>Count(n, T("Profil", "profile"), T("Profile", "profiles"))</c>).</summary>
    public static string Count(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{Ui.FormatCount(count)} {many}";

    public static string BusName(DriveBus bus) => bus switch
    {
        DriveBus.Usb => "USB",
        DriveBus.SdCard => T("SD-Karte", "SD card"),
        DriveBus.Sata => "SATA",
        DriveBus.Nvme => "NVMe",
        DriveBus.Thunderbolt => "Thunderbolt",
        DriveBus.FireWire => "FireWire",
        DriveBus.Virtual => T("Virtuell", "Virtual"),
        _ => T("Unbekannt", "Unknown"),
    };

    /// <summary>"USB-Stick", "SD-Karte", "Externe Festplatte", "Image-Datei".</summary>
    public static string DriveKind(TargetDrive drive) =>
        drive.IsFile ? T("Image-Datei", "Image file")
        : drive.Bus == DriveBus.SdCard ? T("Speicherkarte", "Memory card")
        : drive.IsExternalDisk ? T("Externe Festplatte", "External disk")
        : drive.Bus == DriveBus.Usb ? T("USB-Stick", "USB stick")
        : T("Wechseldatenträger", "Removable drive");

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
        _ => T("Image", "Image"),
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

    public static string SchemeName(PartitionScheme scheme) => scheme == PartitionScheme.Gpt
        ? T("GPT – für UEFI (empfohlen)", "GPT – for UEFI (recommended)")
        : T("MBR – für UEFI und ältere BIOS", "MBR – for UEFI and older BIOS");

    public static string BackupFormatName(BackupFormat format) => format switch
    {
        BackupFormat.ImgGz => T(".img.gz – gepackt (leere Bereiche fast ohne Platz)", ".img.gz – packed (empty areas take almost no space)"),
        BackupFormat.Zip => T(".zip – gepackt, öffnet sich überall", ".zip – packed, opens anywhere"),
        _ => T(".img – ungepackt, Byte für Byte", ".img – unpacked, byte for byte"),
    };

    public static string BackupExtension(BackupFormat format) => format switch
    {
        BackupFormat.ImgGz => ".img.gz",
        BackupFormat.Zip => ".zip",
        _ => ".img",
    };

    public static string FileSystemName(FormatFileSystem fileSystem) => fileSystem switch
    {
        FormatFileSystem.ExFat => T("exFAT – große Dateien, Windows und Mac", "exFAT – large files, Windows and Mac"),
        FormatFileSystem.Ntfs => "NTFS – Windows",
        _ => T("FAT32 – überall lesbar (Dateien bis 4 GB)", "FAT32 – readable anywhere (files up to 4 GB)"),
    };

    public static string PhaseName(JobPhase phase) => phase switch
    {
        JobPhase.Preparing => T("Vorbereiten", "Preparing"),
        JobPhase.Unmounting => T("Aushängen", "Unmounting"),
        JobPhase.Partitioning => T("Partitionieren", "Partitioning"),
        JobPhase.Writing => T("Schreiben", "Writing"),
        JobPhase.Copying => T("Kopieren", "Copying"),
        JobPhase.Splitting => T("install.wim teilen", "Splitting install.wim"),
        JobPhase.Customizing => T("Einrichten", "Setting up"),
        JobPhase.Verifying => T("Prüfen", "Verifying"),
        JobPhase.Reading => T("Lesen", "Reading"),
        JobPhase.Formatting => T("Formatieren", "Formatting"),
        JobPhase.Applying => T("Windows aufspielen", "Applying Windows"),
        _ => T("Abschließen", "Finishing"),
    };

    /// <summary>"Ubuntu auf SanDisk Ultra" / "Sicherung von SanDisk Ultra" / "SanDisk Ultra formatieren".</summary>
    public static string JobTitle(FlashJob job) => job.Kind switch
    {
        JobKind.Backup => F("Sicherung von {0}", "Backup of {0}", job.DriveName),
        JobKind.Format => F("{0} formatieren", "Format {0}", job.DriveName),
        _ => F("{0} auf {1}", "{0} to {1}", Path.GetFileName(job.ImagePath), job.DriveName),
    };

    /// <summary>"12,4 MB/s".</summary>
    public static string Speed(double bytesPerSecond) => bytesPerSecond < 1 ? "" : Ui.FormatSize((long)bytesPerSecond) + "/s";

    public static string HistoryKind(HistoryEntry entry) => entry.Kind switch
    {
        JobKind.Backup => T("Sicherung", "Backup"),
        JobKind.Format => T("Formatiert", "Formatted"),
        _ => entry.Mode switch
        {
            WriteMode.Files => T("Geschrieben (ISO-Modus)", "Written (ISO mode)"),
            WriteMode.WindowsToGo => "Windows To Go",
            _ => T("Geschrieben", "Written"),
        },
    };

    public static string HistoryState(HistoryEntry entry) => entry.Success ? T("Erfolgreich", "Succeeded") : entry.Cancelled ? T("Abgebrochen", "Canceled") : T("Fehlgeschlagen", "Failed");

    public static string HistoryToken(HistoryEntry entry) => entry.Success ? "Mat.Success" : entry.Cancelled ? "Mat.TextFaint" : "Mat.Danger";

    /// <summary>The profile's kind for the list.</summary>
    public static string ProfileKind(Profile profile) => profile.Flavor switch
    {
        ImageFlavor.RaspberryPi => "Raspberry Pi",
        ImageFlavor.Unraid => "Unraid",
        ImageFlavor.WindowsInstaller => "Windows",
        ImageFlavor.Linux => "Linux",
        _ => T("Image", "Image"),
    };

    public static string CloudState(SyncState state) => state switch
    {
        SyncState.Synced => T("In der Cloud", "In the cloud"),
        SyncState.Pending => T("Wird abgeglichen", "Syncing"),
        _ => T("Nur auf diesem Gerät", "Only on this device"),
    };

    /// <summary>"1 Min. 12 s".</summary>
    public static string Duration(double seconds) => Ui.FormatDuration(TimeSpan.FromSeconds(seconds));

    /// <summary>The words of a FlashService constant (tests read them too).</summary>
    public static string DriveHint(int hiddenExternal) => hiddenExternal == 0
        ? T("Stecke einen USB-Stick oder eine Speicherkarte ein – sie erscheinen hier von selbst.", "Plug in a USB stick or a memory card – it shows up here on its own.")
        : hiddenExternal == 1
            ? T("Stecke einen USB-Stick oder eine Speicherkarte ein. Eine externe Festplatte ist ausgeblendet (Einstellungen › Schreiben).",
                "Plug in a USB stick or a memory card. One external disk is hidden (Settings › Writing).")
            : F("Stecke einen USB-Stick oder eine Speicherkarte ein. {0} externe Festplatten sind ausgeblendet (Einstellungen › Schreiben).",
                "Plug in a USB stick or a memory card. {0} external disks are hidden (Settings › Writing).", hiddenExternal);
}
