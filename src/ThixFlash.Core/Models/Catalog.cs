namespace ThixFlash.Core.Models;

/// <summary>The tabs of "Images herunterladen".</summary>
public enum CatalogSection
{
    /// <summary>Windows 11 and 10 from Microsoft (downloaded in the browser).</summary>
    Windows,

    /// <summary>The distributions (Ubuntu, Debian, Fedora, Linux Mint) with their newest releases.</summary>
    Linux,

    /// <summary>The catalog of the Raspberry Pi Imager.</summary>
    RaspberryPi,
}

/// <summary>Where the entries of a folder come from when it is opened.</summary>
public enum CatalogFeed
{
    /// <summary>The children of the entry, or the catalog file of the Raspberry Pi Imager at <see cref="CatalogEntry.ChildrenUrl"/>.</summary>
    None,

    /// <summary>changelogs.ubuntu.com (the releases still supported) and the checksums of releases.ubuntu.com.</summary>
    Ubuntu,

    /// <summary>The checksums of cdimage.debian.org (netinst and the live systems of the current release).</summary>
    Debian,

    /// <summary>fedoraproject.org/releases.json.</summary>
    Fedora,

    /// <summary>The newest release folder of the Linux Mint mirror at kernel.org and its checksums.</summary>
    LinuxMint,
}

/// <summary>
/// An entry of "Images herunterladen": a folder of further entries, an image ThixFlash downloads itself (Linux, the systems of the Raspberry Pi
/// Imager) or an image the person downloads on the official page in the browser (Windows: Microsoft hands out its links only there).
/// </summary>
public sealed record CatalogEntry
{
    public string Name { get; init; } = "";

    public string Description { get; init; } = "";

    /// <summary>The image (an .iso, an .img.xz …); empty for a folder and for a download in the browser.</summary>
    public string Url { get; init; } = "";

    /// <summary>The entries of a folder ("Raspberry Pi OS (other)", "Other general-purpose OS").</summary>
    public IReadOnlyList<CatalogEntry> Children { get; init; } = [];

    /// <summary>Where the entries of a folder are, when they are loaded on demand (subitems_url of the Raspberry Pi Imager).</summary>
    public string ChildrenUrl { get; init; } = "";

    /// <summary>The source that lists the entries of this folder (a Linux distribution).</summary>
    public CatalogFeed Feed { get; init; }

    /// <summary>The official page on which the image is downloaded in the browser.</summary>
    public string PageUrl { get; init; } = "";

    /// <summary>The names of the file the browser saves ("Win11_*x64*.iso"): ThixFlash takes it from the download folder.</summary>
    public IReadOnlyList<string> BrowserFilePatterns { get; init; } = [];

    /// <summary>"x64", "Arm64" – empty when it does not matter (the Raspberry Pi names its boards in <see cref="Devices"/>).</summary>
    public string Architecture { get; init; } = "";

    /// <summary>The size of the download.</summary>
    public long DownloadSize { get; init; }

    /// <summary>The size of the unpacked image.</summary>
    public long ImageSize { get; init; }

    /// <summary>SHA-256 of the download itself (hex): checked right after the download.</summary>
    public string DownloadSha256 { get; init; } = "";

    /// <summary>SHA-256 of the unpacked image (hex): checked while it is written.</summary>
    public string ImageSha256 { get; init; } = "";

    public string ReleaseDate { get; init; } = "";

    /// <summary>The boards it runs on (pi5-64bit, pi4-64bit, …).</summary>
    public IReadOnlyList<string> Devices { get; init; } = [];

    /// <summary>How the system takes the setup ("systemd", "cloudinit-rpi", empty: none).</summary>
    public string InitFormat { get; init; } = "";

    public bool IsFolder => Url.Length == 0 && PageUrl.Length == 0 && (Children.Count > 0 || ChildrenUrl.Length > 0 || Feed != CatalogFeed.None);

    /// <summary>The image is downloaded on <see cref="PageUrl"/> in the browser; ThixFlash waits for it in the download folder.</summary>
    public bool IsBrowserDownload => Url.Length == 0 && PageUrl.Length > 0;

    /// <summary>The setup of ThixFlash (user, Wi-Fi, SSH …) applies.</summary>
    public bool SupportsSetup => InitFormat.Length > 0;

    public string FileName => Url.Length == 0 ? "" : Uri.TryCreate(Url, UriKind.Absolute, out var uri) ? Path.GetFileName(uri.LocalPath) : Path.GetFileName(Url);
}
