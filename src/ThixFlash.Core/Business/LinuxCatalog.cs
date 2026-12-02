using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Business;

/// <summary>
/// The newest releases of the Linux distributions, read from their own sources – ThixFlash keeps no list of versions that would age: Ubuntu
/// from changelogs.ubuntu.com (the releases still supported) and the checksums of releases.ubuntu.com, Debian from the checksums of
/// cdimage.debian.org, Fedora from fedoraproject.org/releases.json, Linux Mint from the newest release folder of its mirror at kernel.org. Every
/// image comes with its SHA-256 from the same source; the download is checked against it.
/// </summary>
internal static partial class LinuxCatalog
{
    public const string UbuntuReleasesUrl = "https://changelogs.ubuntu.com/meta-release";
    public const string UbuntuImagesUrl = "https://releases.ubuntu.com/";
    public const string DebianUrl = "https://cdimage.debian.org/debian-cd/";
    public const string FedoraReleasesUrl = "https://fedoraproject.org/releases.json";
    public const string LinuxMintUrl = "https://mirrors.edge.kernel.org/linuxmint/stable/";

    /// <summary>How many Ubuntu releases are offered (the newest ones still supported).</summary>
    private const int UbuntuReleases = 2;

    /// <summary>The folders of the Linux tab.</summary>
    public static IReadOnlyList<CatalogEntry> Distributions { get; } =
    [
        new() { Name = "Ubuntu", Description = "Desktop und Server – die neuesten Versionen, die Ubuntu noch pflegt.", Feed = CatalogFeed.Ubuntu },
        new() { Name = "Debian", Description = "Netinstall und die Live-Systeme mit GNOME, KDE Plasma, Xfce und Cinnamon.", Feed = CatalogFeed.Debian },
        new() { Name = "Fedora", Description = "Workstation, KDE Plasma Desktop und Server.", Feed = CatalogFeed.Fedora },
        new() { Name = "Linux Mint", Description = "Cinnamon, MATE und Xfce.", Feed = CatalogFeed.LinuxMint },
    ];

    /// <summary>
    /// The images of a distribution; <paramref name="fetch"/> reads an address (the cache of CatalogService behind it), <paramref name="sizeOf"/> asks
    /// for the length of a download the source names no size for (0: unknown – the size is only shown).
    /// </summary>
    public static async Task<IReadOnlyList<CatalogEntry>> LoadAsync(CatalogFeed feed, Func<string, Task<string>> fetch, Func<string, Task<long>> sizeOf)
    {
        var entries = await ImagesAsync(feed, fetch);
        var sizes = await Task.WhenAll(entries.Select(entry => entry.DownloadSize > 0 ? Task.FromResult(entry.DownloadSize) : sizeOf(entry.Url)));
        return [.. entries.Select((entry, index) => sizes[index] > 0 ? entry with { DownloadSize = sizes[index], ImageSize = sizes[index] } : entry)];
    }

    private static async Task<IReadOnlyList<CatalogEntry>> ImagesAsync(CatalogFeed feed, Func<string, Task<string>> fetch)
    {
        switch (feed)
        {
            case CatalogFeed.Ubuntu:
            {
                var releases = ParseUbuntuReleases(await fetch(UbuntuReleasesUrl)).Take(UbuntuReleases).ToList();
                var sums = await Task.WhenAll(releases.Select(release => fetch($"{UbuntuImagesUrl}{release.Dist}/SHA256SUMS")));
                return releases.SelectMany((release, index) => ParseUbuntuImages(release, sums[index])).ToList();
            }

            case CatalogFeed.Debian:
            {
                var sums = await Task.WhenAll(fetch(DebianNetinstSums("amd64")), fetch(DebianNetinstSums("arm64")), fetch(DebianLiveSums));
                return [.. ParseDebianNetinst(sums[0], "amd64"), .. ParseDebianNetinst(sums[1], "arm64"), .. ParseDebianLive(sums[2])];
            }

            case CatalogFeed.Fedora:
                return ParseFedora(await fetch(FedoraReleasesUrl));

            case CatalogFeed.LinuxMint:
            {
                var release = NewestLinuxMint(await fetch(LinuxMintUrl));
                return release.Length == 0 ? [] : ParseLinuxMint(release, await fetch($"{LinuxMintUrl}{release}/sha256sum.txt"));
            }

            default:
                return [];
        }
    }

    // ---- Ubuntu ------------------------------------------------------------------------------------------------------------

    internal sealed record UbuntuRelease(string Dist, string Name, string Version, bool IsLts);

    /// <summary>The releases still supported, newest first (meta-release: blocks of "Key: value" lines).</summary>
    internal static List<UbuntuRelease> ParseUbuntuReleases(string metaRelease)
    {
        var releases = new List<UbuntuRelease>();
        foreach (var block in metaRelease.ReplaceLineEndings("\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in block.Split('\n'))
            {
                var colon = line.IndexOf(':');
                if (colon > 0)
                {
                    fields.TryAdd(line[..colon].Trim(), line[(colon + 1)..].Trim());
                }
            }

            if (fields.GetValueOrDefault("Supported") != "1" || !fields.TryGetValue("Dist", out var dist) || !fields.TryGetValue("Version", out var version))
            {
                continue;
            }

            releases.Add(new UbuntuRelease(dist, fields.GetValueOrDefault("Name", ""), version.Split(' ')[0], version.Contains("LTS", StringComparison.Ordinal)));
        }

        return [.. releases.OrderByDescending(release => release.Version, VersionOrder.Instance)];
    }

    /// <summary>The newest desktop and server image of a release (SHA256SUMS lists the point releases side by side).</summary>
    internal static List<CatalogEntry> ParseUbuntuImages(UbuntuRelease release, string sums) =>
    [
        .. UbuntuImage().Matches(sums.ReplaceLineEndings("\n"))
            .GroupBy(match => (Kind: match.Groups["kind"].Value, Arch: match.Groups["arch"].Value))
            .Select(group => group.OrderByDescending(match => match.Groups["version"].Value, VersionOrder.Instance).First())
            .OrderBy(match => match.Groups["kind"].Value == "desktop" ? 0 : 1)
            .ThenBy(match => match.Groups["arch"].Value == "amd64" ? 0 : 1)
            .Select(match =>
            {
                var desktop = match.Groups["kind"].Value == "desktop";
                var lts = release.IsLts ? " LTS" : "";
                return Image(
                    $"Ubuntu {match.Groups["version"].Value}{lts} {(desktop ? "Desktop" : "Server")}",
                    desktop ? $"{release.Name}: zum Ausprobieren ohne Installation und zum Installieren." : $"{release.Name}: zum Installieren auf einem Server, ohne Desktop.",
                    $"{UbuntuImagesUrl}{release.Dist}/{match.Groups["file"].Value}",
                    match.Groups["arch"].Value,
                    match.Groups["sha"].Value);
            }),
    ];

    // ---- Debian ------------------------------------------------------------------------------------------------------------

    private static string DebianNetinstSums(string arch) => $"{DebianUrl}current/{arch}/iso-cd/SHA256SUMS";

    private const string DebianLiveSums = DebianUrl + "current-live/amd64/iso-hybrid/SHA256SUMS";

    internal static List<CatalogEntry> ParseDebianNetinst(string sums, string arch) =>
    [
        .. DebianNetinst().Matches(sums.ReplaceLineEndings("\n"))
            .Where(match => match.Groups["arch"].Value == arch)
            .Select(match => Image(
                $"Debian {ShortVersion(match.Groups["version"].Value)} Netinstall",
                "Das kleine Installations-Image: die Pakete kommen während der Installation aus dem Netz.",
                $"{DebianUrl}current/{arch}/iso-cd/{match.Groups["file"].Value}",
                arch,
                match.Groups["sha"].Value)),
    ];

    internal static List<CatalogEntry> ParseDebianLive(string sums)
    {
        var desktops = new[] { ("gnome", "GNOME"), ("kde", "KDE Plasma"), ("xfce", "Xfce"), ("cinnamon", "Cinnamon") };
        var matches = DebianLive().Matches(sums.ReplaceLineEndings("\n"));
        return
        [
            .. desktops.SelectMany(desktop => matches.Where(match => match.Groups["desktop"].Value == desktop.Item1).Take(1).Select(match => Image(
                $"Debian {ShortVersion(match.Groups["version"].Value)} Live mit {desktop.Item2}",
                "Zum Ausprobieren ohne Installation – mit dem Installer, der Debian auf den PC bringt.",
                $"{DebianUrl}current-live/amd64/iso-hybrid/{match.Groups["file"].Value}",
                "amd64",
                match.Groups["sha"].Value))),
        ];
    }

    // ---- Fedora ------------------------------------------------------------------------------------------------------------

    /// <summary>Workstation, KDE Plasma Desktop and Server (the DVD) of the newest release, for PCs and Arm.</summary>
    internal static List<CatalogEntry> ParseFedora(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var items = document.RootElement.EnumerateArray().Select(item => new
        {
            Version = CatalogService.Text(item, "version"),
            Arch = CatalogService.Text(item, "arch"),
            Link = CatalogService.Text(item, "link"),
            Variant = CatalogService.Text(item, "variant"),
            Sha256 = CatalogService.Text(item, "sha256"),
            Size = item.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number && size.TryGetInt64(out var number) ? number
                : long.TryParse(CatalogService.Text(item, "size"), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0,
        }).ToList();

        // "45 Beta" is a test release: only plain numbers count
        var newest = items.Where(item => item.Version.Length > 0 && item.Version.All(char.IsAsciiDigit)).Select(item => item.Version).Max(VersionOrder.Instance);
        if (newest is null)
        {
            return [];
        }

        var editions = new[]
        {
            (Variant: "Workstation", Marker: "-Workstation-Live-", Name: "Workstation", Description: "Fedora mit GNOME – zum Ausprobieren ohne Installation und zum Installieren."),
            (Variant: "KDE", Marker: "-KDE-Desktop-Live-", Name: "KDE Plasma Desktop", Description: "Fedora mit KDE Plasma – zum Ausprobieren ohne Installation und zum Installieren."),
            (Variant: "Server", Marker: "-Server-dvd-", Name: "Server", Description: "Das vollständige Installations-Image für Server."),
        };
        var entries = new List<CatalogEntry>();
        foreach (var edition in editions)
        {
            foreach (var arch in new[] { "x86_64", "aarch64" })
            {
                var item = items.FirstOrDefault(item => item.Version == newest && item.Arch == arch && item.Variant == edition.Variant
                    && item.Link.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && item.Link.EndsWith(".iso", StringComparison.OrdinalIgnoreCase)
                    && item.Link.Contains(edition.Marker, StringComparison.Ordinal));
                if (item is not null)
                {
                    entries.Add(Image($"Fedora {newest} {edition.Name}", edition.Description, item.Link, arch, item.Sha256) with { DownloadSize = item.Size, ImageSize = item.Size });
                }
            }
        }

        return entries;
    }

    // ---- Linux Mint --------------------------------------------------------------------------------------------------------

    /// <summary>The newest release folder of the mirror's listing ("22.3"; empty when there is none).</summary>
    internal static string NewestLinuxMint(string listing) =>
        LinuxMintRelease().Matches(listing).Select(match => match.Groups["version"].Value).Max(VersionOrder.Instance) ?? "";

    internal static List<CatalogEntry> ParseLinuxMint(string release, string sums)
    {
        var editions = new[]
        {
            ("cinnamon", "Cinnamon", "Die Hauptausgabe – zum Ausprobieren ohne Installation und zum Installieren."),
            ("mate", "MATE", "Mit dem klassischen Desktop MATE."),
            ("xfce", "Xfce", "Mit Xfce – leicht, auch für ältere PCs."),
        };
        var matches = LinuxMintImage().Matches(sums.ReplaceLineEndings("\n"));
        return
        [
            .. editions.SelectMany(edition => matches.Where(match => match.Groups["edition"].Value == edition.Item1).Take(1).Select(match => Image(
                $"Linux Mint {match.Groups["version"].Value} {edition.Item2}",
                edition.Item3,
                $"{LinuxMintUrl}{release}/{match.Groups["file"].Value}",
                "amd64",
                match.Groups["sha"].Value))),
        ];
    }

    // ---- Parts -------------------------------------------------------------------------------------------------------------

    /// <summary>An ISO to download: its checksum is the one of the download and of the image (nothing to unpack).</summary>
    private static CatalogEntry Image(string name, string description, string url, string arch, string sha256) => new()
    {
        Name = name,
        Description = description,
        Url = url,
        Architecture = ArchitectureName(arch),
        DownloadSha256 = sha256.ToLowerInvariant(),
        ImageSha256 = sha256.ToLowerInvariant(),
    };

    /// <summary>"amd64"/"x86_64" → "x64", "arm64"/"aarch64" → "Arm64".</summary>
    internal static string ArchitectureName(string arch) => arch switch
    {
        "amd64" or "x86_64" => "x64",
        "arm64" or "aarch64" => "Arm64",
        _ => arch,
    };

    /// <summary>"13.8.0" → "13.8" (Debian names its point releases so).</summary>
    private static string ShortVersion(string version) => version.EndsWith(".0", StringComparison.Ordinal) && version.Count(c => c == '.') == 2 ? version[..^2] : version;

    /// <summary>Orders "26.04.1" after "26.04" and "22.10" after "22.3": the parts as numbers.</summary>
    internal sealed class VersionOrder : IComparer<string>
    {
        public static readonly VersionOrder Instance = new();

        public int Compare(string? x, string? y)
        {
            var left = Parts(x);
            var right = Parts(y);
            for (var index = 0; index < Math.Max(left.Length, right.Length); index++)
            {
                var difference = (index < left.Length ? left[index] : 0).CompareTo(index < right.Length ? right[index] : 0);
                if (difference != 0)
                {
                    return difference;
                }
            }

            return 0;
        }

        private static long[] Parts(string? version) =>
            (version ?? "").Split('.').Select(part => long.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0).ToArray();
    }

    // sha256sum lines: "<hash> *<file>" (binary) or "<hash>  <file>"
    [GeneratedRegex(@"^(?<sha>[0-9a-fA-F]{64}) [ *](?<file>ubuntu-(?<version>\d+\.\d+(?:\.\d+)?)-(?<kind>desktop|live-server)-(?<arch>amd64|arm64)\.iso)\s*$", RegexOptions.Multiline)]
    private static partial Regex UbuntuImage();

    [GeneratedRegex(@"^(?<sha>[0-9a-fA-F]{64}) [ *](?<file>debian-(?<version>\d+(?:\.\d+)*)-(?<arch>amd64|arm64)-netinst\.iso)\s*$", RegexOptions.Multiline)]
    private static partial Regex DebianNetinst();

    [GeneratedRegex(@"^(?<sha>[0-9a-fA-F]{64}) [ *](?<file>debian-live-(?<version>\d+(?:\.\d+)*)-amd64-(?<desktop>gnome|kde|xfce|cinnamon)\.iso)\s*$", RegexOptions.Multiline)]
    private static partial Regex DebianLive();

    [GeneratedRegex(@"href=""(?<version>\d+(?:\.\d+)*)/""")]
    private static partial Regex LinuxMintRelease();

    [GeneratedRegex(@"^(?<sha>[0-9a-fA-F]{64}) [ *](?<file>linuxmint-(?<version>\d+(?:\.\d+)*)-(?<edition>cinnamon|mate|xfce)-64bit\.iso)\s*$", RegexOptions.Multiline)]
    private static partial Regex LinuxMintImage();
}
