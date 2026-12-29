using System.Globalization;
using System.Text.RegularExpressions;
using ThixFlash.Core.Infrastructure;

namespace ThixFlash.Core.Imaging;

/// <summary>
/// An install.wim larger than 4 GB does not fit on FAT32: it is split into install.swm, install2.swm … (Windows Setup takes them as they are).
/// Windows: DISM (part of Windows). macOS: wimlib-imagex (Homebrew: brew install wimlib). The WIM is copied out of the ISO first.
/// </summary>
internal static partial class WimSplitter
{
    /// <summary>The size of one part in MB (FAT32 takes 4095 MB per file).</summary>
    public const int PartSizeMb = 3800;

    /// <summary>The program that splits, or null (then a message says what to install).</summary>
    public static string? Tool() => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.SystemDirectory, "dism.exe") is var dism && File.Exists(dism) ? dism : null
        : ProcessRunner.Find("wimlib-imagex", "/opt/homebrew/bin/wimlib-imagex", "/usr/local/bin/wimlib-imagex", "/usr/bin/wimlib-imagex");

    public static string MissingToolMessage => OperatingSystem.IsWindows()
        ? T("DISM fehlt auf diesem Computer – ohne ihn lässt sich die install.wim (über 4 GB) nicht teilen.",
            "DISM is missing on this computer – without it the install.wim (over 4 GB) cannot be split.")
        : OperatingSystem.IsLinux() ? T("Die install.wim ist größer als 4 GB und muss geteilt werden. Dafür fehlt wimlib: Installiere das Paket „wimtools“ und starte erneut.",
            "The install.wim is larger than 4 GB and has to be split. wimlib is missing for this: install the package “wimtools” and start again.")
        : T("Die install.wim ist größer als 4 GB und muss geteilt werden. Dafür braucht ThixFlash wimlib: im Terminal „brew install wimlib“ ausführen und erneut starten.",
            "The install.wim is larger than 4 GB and has to be split. ThixFlash needs wimlib for this: run “brew install wimlib” in Terminal and start again.");

    /// <summary>Splits <paramref name="wim"/> into <paramref name="folder"/>/install*.swm; returns the parts in order.</summary>
    public static List<string> Split(string wim, string folder, Action<double> progress, CancellationToken cancellationToken)
    {
        var tool = Tool() ?? throw new IOException(MissingToolMessage);
        Directory.CreateDirectory(folder);
        var first = Path.Combine(folder, "install.swm");
        string[] arguments = OperatingSystem.IsWindows()
            ? ["/Split-Image", $"/ImageFile:{wim}", $"/SWMFile:{first}", $"/FileSize:{PartSizeMb}", "/English"]
            : ["split", wim, first, PartSizeMb.ToString(CultureInfo.InvariantCulture)];
        var result = ProcessRunner.RunAsync(tool, arguments, line =>
        {
            var match = Percent().Match(line);
            if (match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var percent))
            {
                progress(percent / 100);
            }
        }, cancellationToken: cancellationToken).GetAwaiter().GetResult();
        cancellationToken.ThrowIfCancellationRequested();
        if (!result.Succeeded)
        {
            throw new IOException(F("Die install.wim ließ sich nicht teilen: {0}", "The install.wim could not be split: {0}", result.Message));
        }

        return Directory.GetFiles(folder, "install*.swm")
            .OrderBy(path => int.TryParse(PartNumber().Match(Path.GetFileName(path)).Groups[1].Value, out var number) ? number : 1)
            .ToList();
    }

    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s*%")]
    private static partial Regex Percent();

    [GeneratedRegex(@"install(\d*)\.swm", RegexOptions.IgnoreCase)]
    private static partial Regex PartNumber();
}
