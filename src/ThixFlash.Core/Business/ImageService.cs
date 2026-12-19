using DiscUtils;
using ThixFlash.Core.Imaging;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Business;

/// <summary>The image files: what one holds and how it can be written (ImageInspector), with a German message when it cannot be read.</summary>
public static class ImageService
{
    /// <summary>The file types the file dialog offers.</summary>
    public static readonly IReadOnlyList<string> Patterns = ["*.iso", "*.img", "*.raw", "*.bin", "*.dd", "*.xz", "*.gz", "*.zip", "*.bz2", "*.zst"];

    /// <summary>Windows To Go is possible on this computer (Windows with DISM and bcdboot).</summary>
    public static bool CanWindowsToGo => OperatingSystem.IsWindows();

    public static Task<ImageInfo> InspectAsync(string path, CancellationToken cancellationToken = default) => Task.Run(() => Inspect(path), cancellationToken);

    /// <summary>The image looked into last, as long as its file stays the same: looking again right before writing would unpack it again.</summary>
    private static LastLook? _last;

    private sealed record LastLook(string Path, long Length, DateTime Changed, ImageInfo Info);

    public static ImageInfo Inspect(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            throw new BusinessException(T("Die Datei gibt es nicht (mehr).", "The file does not exist (anymore)."), "Image");
        }

        var file = new FileInfo(path);
        if (_last is { } last && last.Path == path && last.Length == file.Length && last.Changed == file.LastWriteTimeUtc)
        {
            return last.Info;
        }

        try
        {
            var info = ImageInspector.Inspect(path, CanWindowsToGo);
            if (info.Kind == ImageKind.Unknown)
            {
                throw new BusinessException(F("„{0}“ ist kein Image, das ThixFlash kennt (ISO, IMG – auch gepackt als .xz, .gz, .zip, .bz2, .zst).",
                    "“{0}” is not an image ThixFlash knows (ISO, IMG – also packed as .xz, .gz, .zip, .bz2, .zst).", Path.GetFileName(path)), "Image");
            }

            _last = new LastLook(path, file.Length, file.LastWriteTimeUtc, info);
            return info;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or InvalidFileSystemException
                                              or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            Log.Warning($"Image {Path.GetFileName(path)} could not be read: {exception.Message}");
            throw new BusinessException(exception is UnauthorizedAccessException
                ? F("„{0}“ darf ThixFlash nicht lesen.", "ThixFlash is not allowed to read “{0}”.", Path.GetFileName(path))
                : F("„{0}“ ließ sich nicht lesen – ist die Datei vollständig? ({1})", "“{0}” could not be read – is the file complete? ({1})", Path.GetFileName(path), exception.Message), "Image");
        }
    }

    /// <summary>An image of "Images herunterladen": its catalog knows how the system takes the setup, better than the files in it tell.</summary>
    public static ImageInfo WithCatalogFormat(ImageInfo image, string initFormat) =>
        image.HasFatPartition && RaspberryPiBoot.FromCatalog(initFormat) is { } format ? image with { PiSetup = format } : image;

    /// <summary>The German words for how an image goes onto the drive.</summary>
    public static string ModeName(WriteMode mode) => mode switch
    {
        WriteMode.Files => T("Dateien kopieren (ISO-Modus)", "Copy files (ISO mode)"),
        WriteMode.WindowsToGo => T("Windows To Go (Windows startet vom Laufwerk)", "Windows To Go (Windows starts from the drive)"),
        _ => T("Abbild schreiben (DD-Modus)", "Write image (DD mode)"),
    };

    /// <summary>A short line about the mode for the person.</summary>
    public static string ModeHint(WriteMode mode, ImageInfo image) => mode switch
    {
        WriteMode.Files when image.IsUnraid => T("Wie mit Unraids USB Creator: die Dateien kommen auf FAT32 „UNRAID“ (MBR), der Stick startet per UEFI. Für einen PC, der nur mit BIOS startet, danach make_bootable auf dem Stick als Administrator ausführen.",
            "As with Unraid’s USB Creator: the files go onto FAT32 “UNRAID” (MBR), the stick starts via UEFI. For a PC that only starts with BIOS, run make_bootable on the stick as administrator afterwards."),
        WriteMode.Files when image.IsWindows => T("Die Dateien des ISO kommen auf eine FAT32-Partition; eine install.wim über 4 GB wird geteilt. Windows-Optionen und eigene Dateien sind möglich.",
            "The files of the ISO go onto a FAT32 partition; an install.wim over 4 GB is split. Windows options and custom files are possible."),
        WriteMode.Files => T("Die Dateien des ISO kommen auf eine FAT32-Partition: startet per UEFI, eigene Dateien sind möglich, der Stick bleibt beschreibbar.",
            "The files of the ISO go onto a FAT32 partition: starts via UEFI, custom files are possible, the stick stays writable."),
        WriteMode.WindowsToGo => T("Windows wird auf das Laufwerk installiert und startet von dort – auf jedem PC. Braucht ein schnelles Laufwerk ab 32 GB.",
            "Windows is installed onto the drive and starts from there – on any PC. Needs a fast drive of 32 GB or more."),
        _ when image.NeedsWholeIso => T("Das ISO wird Byte für Byte geschrieben – anders startet der Installer nicht: er sucht sein ISO auf dem ganzen Laufwerk, kopierte Dateien findet er nicht.",
            "The ISO is written byte for byte – the installer does not start otherwise: it looks for its ISO on the whole drive and does not find copied files."),
        _ when image.Kind == ImageKind.Iso => T("Das ISO wird Byte für Byte geschrieben – der sicherste Weg für Linux (UEFI und BIOS).",
            "The ISO is written byte for byte – the safest way for Linux (UEFI and BIOS)."),
        _ => T("Das Image wird Byte für Byte geschrieben, gepackte Images werden dabei entpackt.", "The image is written byte for byte; packed images are unpacked along the way."),
    };
}
