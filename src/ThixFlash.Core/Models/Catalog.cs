namespace ThixFlash.Core.Models;

/// <summary>
/// A system of the Raspberry Pi catalog (the list the Raspberry Pi Imager shows, from downloads.raspberrypi.com): a folder of further entries or
/// an image to download.
/// </summary>
public sealed record CatalogEntry
{
    public string Name { get; init; } = "";

    public string Description { get; init; } = "";

    /// <summary>The image (an .img.xz most of the time); empty for a folder.</summary>
    public string Url { get; init; } = "";

    /// <summary>The entries of a folder ("Raspberry Pi OS (other)", "Other general-purpose OS").</summary>
    public IReadOnlyList<CatalogEntry> Children { get; init; } = [];

    /// <summary>Where the entries of a folder are, when they are loaded on demand (subitems_url).</summary>
    public string ChildrenUrl { get; init; } = "";

    /// <summary>The size of the download.</summary>
    public long DownloadSize { get; init; }

    /// <summary>The size of the unpacked image.</summary>
    public long ImageSize { get; init; }

    /// <summary>SHA-256 of the unpacked image (hex): checked after the download.</summary>
    public string ImageSha256 { get; init; } = "";

    public string ReleaseDate { get; init; } = "";

    /// <summary>The boards it runs on (pi5-64bit, pi4-64bit, …).</summary>
    public IReadOnlyList<string> Devices { get; init; } = [];

    /// <summary>How the system takes the setup ("systemd", "cloudinit-rpi", empty: none).</summary>
    public string InitFormat { get; init; } = "";

    public bool IsFolder => Url.Length == 0 && (Children.Count > 0 || ChildrenUrl.Length > 0);

    /// <summary>The setup of ThixFlash (user, Wi-Fi, SSH …) applies.</summary>
    public bool SupportsSetup => InitFormat.Length > 0;

    public string FileName => Url.Length == 0 ? "" : Uri.TryCreate(Url, UriKind.Absolute, out var uri) ? Path.GetFileName(uri.LocalPath) : Path.GetFileName(Url);
}
