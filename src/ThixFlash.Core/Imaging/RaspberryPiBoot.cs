using System.Globalization;
using System.Text.RegularExpressions;
using DiscUtils.Fat;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Imaging;

/// <summary>
/// Looks at the boot partition of an image: is it a system for the Raspberry Pi, and how does it take its setup? Only the names of the files count:
/// a packed image is unpacked for its directory, not for what is in the files.
/// </summary>
internal static partial class RaspberryPiBoot
{
    public static (bool IsPi, PiSetupFormat Format) Look(FatFileSystem fat)
    {
        var names = fat.GetFiles("").Select(file => Path.GetFileName(file.Replace('\\', '/')).ToLowerInvariant()).ToHashSet();
        var hasFirmware = names.Contains("bootcode.bin") || names.Contains("start4.elf") || names.Contains("start.elf")
                          || names.Any(name => name.StartsWith("kernel", StringComparison.Ordinal) && name.EndsWith(".img", StringComparison.Ordinal));
        if (!names.Contains("config.txt") || !hasFirmware && !names.Contains("cmdline.txt"))
        {
            return (false, PiSetupFormat.None);
        }

        // issue.txt is the mark of Raspberry Pi OS (and what is built from it); every other system may stumble over a script it does not know
        var isPiOs = names.Contains("issue.txt");
        return (true, !names.Contains("cmdline.txt") ? PiSetupFormat.None
            : names.Contains("user-data") ? isPiOs ? PiSetupFormat.CloudInitPi : PiSetupFormat.CloudInit
            : isPiOs ? PiSetupFormat.Script
            : PiSetupFormat.None);
    }

    /// <summary>"2026-12-18-raspios-trixie-arm64-lite.img.xz" → "Raspberry Pi OS Lite (Trixie, 64-bit)"; null: another name.</summary>
    public static string? TitleOf(string fileName)
    {
        var match = RaspiosName().Match(fileName);
        if (!match.Success)
        {
            return null;
        }

        var words = CultureInfo.InvariantCulture.TextInfo;
        var variant = match.Groups["variant"].Success ? " " + words.ToTitleCase(match.Groups["variant"].Value.ToLowerInvariant()) : "";
        var bits = match.Groups["arch"].Value.Equals("arm64", StringComparison.OrdinalIgnoreCase) ? "64-bit" : "32-bit";
        return $"Raspberry Pi OS{variant} ({words.ToTitleCase(match.Groups["codename"].Value.ToLowerInvariant())}, {bits})";
    }

    /// <summary>The words of the catalog of the Raspberry Pi Imager ("init_format"); null: none given or one ThixFlash does not know.</summary>
    public static PiSetupFormat? FromCatalog(string initFormat) => initFormat switch
    {
        "systemd" => PiSetupFormat.Script,
        "cloudinit" => PiSetupFormat.CloudInit,
        "cloudinit-rpi" => PiSetupFormat.CloudInitPi,
        "none" => PiSetupFormat.None,
        _ => null,
    };

    [GeneratedRegex(@"raspios-(?<codename>[a-z]+)-(?<arch>arm64|armhf)(-(?<variant>lite|full))?(?![a-z0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex RaspiosName();
}
