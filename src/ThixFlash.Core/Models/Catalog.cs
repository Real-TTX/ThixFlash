namespace ThixFlash.Core.Models;

/// <summary>A tab of "Images herunterladen" (a section of catalog/images.json): its entries, or the list of the Raspberry Pi Imager.</summary>
public sealed record CatalogSection
{
    public string Id { get; init; } = "";

    public string Name { get; init; } = "";

    public IReadOnlyList<CatalogEntry> Entries { get; init; } = [];

    /// <summary>The list of the Raspberry Pi Imager this tab shows instead of entries (its address).</summary>
    public string ImagerUrl { get; init; } = "";
}

/// <summary>
/// Where the versions of a product come from (its "source" in catalog/images.json; catalog/README.md describes it). The catalog names no
/// version: ThixFlash reads them from the source every time.
/// </summary>
public sealed record ImageSourceSpec
{
    /// <summary>"text" (a regular expression over a checksum file or a listing), "github" (the releases of a repository), "json".</summary>
    public string Kind { get; init; } = "";

    /// <summary>text, json: the address read (text: may name values of the releases, "{release}").</summary>
    public string Url { get; init; } = "";

    /// <summary>text: the expression over the text (Multiline); its groups version, file, sha256 and any other become values.</summary>
    public string Pattern { get; init; } = "";

    /// <summary>text: the address of the download (template; default: the folder of <see cref="Url"/> + {file}).</summary>
    public string Download { get; init; } = "";

    /// <summary>text, json: the address of the checksum when the source has none (template; read right before the download).</summary>
    public string Checksum { get; init; } = "";

    /// <summary>
    /// text, json: how the SHA-256 is found in the text of <see cref="Checksum"/> – an expression with the group sha256 whose {values} are filled in
    /// (escaped); empty: a checksum file (the line that names the file, or its only hash).
    /// </summary>
    public string ChecksumPattern { get; init; } = "";

    /// <summary>text: only the newest version per value of this group (the newest point release of each release, …).</summary>
    public string Distinct { get; init; } = "";

    /// <summary>text: what the version is called (template; default {version}).</summary>
    public string Label { get; init; } = "";

    /// <summary>text: the releases read first (their groups – release and any other – become values of <see cref="Url"/>).</summary>
    public string ReleasesUrl { get; init; } = "";

    public string ReleasesPattern { get; init; } = "";

    /// <summary>github: owner/name.</summary>
    public string Repo { get; init; } = "";

    /// <summary>github: the expression over the name of the file of a release (a group version, else the tag).</summary>
    public string Asset { get; init; } = "";

    /// <summary>github: the last matching file of a release instead of the first.</summary>
    public bool PickLast { get; init; }

    /// <summary>json: the path to the items ("a.b.c"; arrays on the way are walked through).</summary>
    public string Items { get; init; } = "";

    /// <summary>json: field → expression every item must match.</summary>
    public IReadOnlyDictionary<string, string> Match { get; init; } = new Dictionary<string, string>();

    /// <summary>json: the fields of version, download, SHA-256 and size.</summary>
    public string VersionField { get; init; } = "";

    /// <summary>json: an expression over the download address with a group version (instead of <see cref="VersionField"/>).</summary>
    public string VersionPattern { get; init; } = "";

    public string DownloadField { get; init; } = "";

    public string Sha256Field { get; init; } = "";

    public string SizeField { get; init; } = "";
}

/// <summary>
/// An entry of "Images herunterladen": a folder of further entries, a product of the catalog (its versions come from its source), one version
/// of an image to download (resolved, or from the list of the Raspberry Pi Imager) or an image the person downloads on the official page in the
/// browser (Windows: Microsoft hands out its links only there).
/// </summary>
public sealed record CatalogEntry
{
    /// <summary>The id of a product of the catalog ("proxmox-ve"); empty for the entries of the Raspberry Pi Imager.</summary>
    public string Id { get; init; } = "";

    public string Name { get; init; } = "";

    public string Description { get; init; } = "";

    /// <summary>The image (an .iso, an .img.xz …); empty for a folder, a product and a download in the browser.</summary>
    public string Url { get; init; } = "";

    /// <summary>The entries of a folder.</summary>
    public IReadOnlyList<CatalogEntry> Children { get; init; } = [];

    /// <summary>Where the entries of a folder of the Raspberry Pi Imager are (subitems_url).</summary>
    public string ChildrenUrl { get; init; } = "";

    /// <summary>A product: where its versions come from.</summary>
    public ImageSourceSpec? Source { get; init; }

    /// <summary>A product: how many versions it offers (the newest first).</summary>
    public int VersionCount { get; init; } = 1;

    /// <summary>A resolved version: what it is called ("9.3-1", "26.04.1 LTS (Resolute Raccoon)").</summary>
    public string Version { get; init; } = "";

    /// <summary>A resolved version: the newest of its product.</summary>
    public bool IsNewest { get; init; }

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

    /// <summary>Where the SHA-256 of the download is, when the source does not name it with the version (read right before the download).</summary>
    public string ChecksumUrl { get; init; } = "";

    /// <summary>The expression that finds the SHA-256 of this version in the text of <see cref="ChecksumUrl"/> (group sha256); empty: a checksum file.</summary>
    public string ChecksumPattern { get; init; } = "";

    /// <summary>SHA-256 of the unpacked image (hex): checked while it is written.</summary>
    public string ImageSha256 { get; init; } = "";

    public string ReleaseDate { get; init; } = "";

    /// <summary>The boards it runs on (pi5-64bit, pi4-64bit, …).</summary>
    public IReadOnlyList<string> Devices { get; init; } = [];

    /// <summary>How the system takes the setup ("systemd", "cloudinit", "cloudinit-rpi"; "none" or empty: not at all).</summary>
    public string InitFormat { get; init; } = "";

    public bool IsFolder => Url.Length == 0 && PageUrl.Length == 0 && Source is null && (Children.Count > 0 || ChildrenUrl.Length > 0);

    /// <summary>A product of the catalog: its versions are read from its source.</summary>
    public bool IsProduct => Url.Length == 0 && Source is not null;

    /// <summary>The image is downloaded on <see cref="PageUrl"/> in the browser; ThixFlash waits for it in the download folder.</summary>
    public bool IsBrowserDownload => Url.Length == 0 && PageUrl.Length > 0;

    /// <summary>The download has a checksum (named, or read before the download).</summary>
    public bool HasChecksum => DownloadSha256.Length > 0 || ChecksumUrl.Length > 0 || ImageSha256.Length > 0;

    /// <summary>The setup of ThixFlash (user, Wi-Fi, SSH …) applies.</summary>
    public bool SupportsSetup => Imaging.RaspberryPiBoot.FromCatalog(InitFormat) is not (null or PiSetupFormat.None);

    public string FileName => Url.Length == 0 ? "" : Uri.TryCreate(Url, UriKind.Absolute, out var uri) ? Path.GetFileName(uri.LocalPath) : Path.GetFileName(Url);
}
