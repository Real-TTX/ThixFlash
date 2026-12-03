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

    public static ImageInfo Inspect(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            throw new BusinessException("Die Datei gibt es nicht (mehr).", "Image");
        }

        try
        {
            var info = ImageInspector.Inspect(path, CanWindowsToGo);
            if (info.Kind == ImageKind.Unknown)
            {
                throw new BusinessException($"„{Path.GetFileName(path)}“ ist kein Image, das ThixFlash kennt (ISO, IMG – auch gepackt als .xz, .gz, .zip, .bz2, .zst).", "Image");
            }

            return info;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or InvalidFileSystemException
                                              or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            Log.Warning($"Image {Path.GetFileName(path)} could not be read: {exception.Message}");
            throw new BusinessException(exception is UnauthorizedAccessException
                ? $"„{Path.GetFileName(path)}“ darf ThixFlash nicht lesen."
                : $"„{Path.GetFileName(path)}“ ließ sich nicht lesen – ist die Datei vollständig? ({exception.Message})", "Image");
        }
    }

    /// <summary>The German words for how an image goes onto the drive.</summary>
    public static string ModeName(WriteMode mode) => mode switch
    {
        WriteMode.Files => "Dateien kopieren (ISO-Modus)",
        WriteMode.WindowsToGo => "Windows To Go (Windows startet vom Laufwerk)",
        _ => "Abbild schreiben (DD-Modus)",
    };

    /// <summary>A short line about the mode for the person.</summary>
    public static string ModeHint(WriteMode mode, ImageInfo image) => mode switch
    {
        WriteMode.Files when image.IsUnraid => "Wie mit Unraids USB Creator: die Dateien kommen auf FAT32 „UNRAID“ (MBR), der Stick startet per UEFI. Für einen PC, der nur mit BIOS startet, danach make_bootable auf dem Stick als Administrator ausführen.",
        WriteMode.Files when image.IsWindows => "Die Dateien des ISO kommen auf eine FAT32-Partition; eine install.wim über 4 GB wird geteilt. Windows-Optionen und eigene Dateien sind möglich.",
        WriteMode.Files => "Die Dateien des ISO kommen auf eine FAT32-Partition: startet per UEFI, eigene Dateien sind möglich, der Stick bleibt beschreibbar.",
        WriteMode.WindowsToGo => "Windows wird auf das Laufwerk installiert und startet von dort – auf jedem PC. Braucht ein schnelles Laufwerk ab 32 GB.",
        _ when image.Kind == ImageKind.Iso => "Das ISO wird Byte für Byte geschrieben – der sicherste Weg für Linux (UEFI und BIOS).",
        _ => "Das Image wird Byte für Byte geschrieben, gepackte Images werden dabei entpackt.",
    };
}
