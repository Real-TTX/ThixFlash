using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Business;

/// <summary>
/// The versions of a product of the catalog, read from its source – newest first, as many as the product offers:
/// <list type="bullet">
/// <item>text: a regular expression over a checksum file or a listing (Multiline, line ends as \n); its named groups are values for the
/// templates ({version}, {file}, {sha256}, {dir} = the folder of the address, any other). Optionally first over the releases
/// (meta-release of Ubuntu, the folders of a mirror …): the newest of them, and each one's groups fill the address of its text.</item>
/// <item>github: the releases of a repository (no pre-releases, no drafts) and the file whose name matches; GitHub names its SHA-256.</item>
/// <item>json: the items of a JSON file that match, with the fields of version, download, SHA-256 and size (or a checksum read from elsewhere).</item>
/// </list>
/// Only https addresses count. An expression runs at most two seconds.
/// </summary>
internal static partial class ImageResolver
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

    private static readonly string[] UnpackedExtensions = [".iso", ".img", ".raw", ".bin"];

    /// <summary>One version as the source names it.</summary>
    internal sealed record Found(string Version, string Label, string Url, string Sha256, string ChecksumUrl, long Size, string ChecksumPattern = "");

    public static async Task<IReadOnlyList<CatalogEntry>> ResolveAsync(CatalogEntry product, Func<string, Task<string>> fetch)
    {
        var spec = product.Source ?? throw new FormatException($"{product.Name} has no source.");
        var found = spec.Kind switch
        {
            "text" => await TextAsync(spec, fetch, product.VersionCount),
            "github" => await GitHubAsync(spec, fetch),
            "json" => Json(spec, await fetch(spec.Url)),
            _ => throw new FormatException($"Unknown kind of source: {spec.Kind}"),
        };
        return
        [
            .. found
                .Where(image => IsHttps(image.Url) && (image.ChecksumUrl.Length == 0 || IsHttps(image.ChecksumUrl)))
                .GroupBy(image => image.Version)
                .Select(group => group.First())
                .OrderByDescending(image => image.Version, VersionOrder.Instance)
                .Take(product.VersionCount)
                .Select((image, index) => ToEntry(product, image, index == 0)),
        ];
    }

    /// <summary>A plain image (its checksum is also the one of the image), not a packed one (.xz, .bz2, .zip …).</summary>
    internal static bool IsUnpacked(string fileName) => UnpackedExtensions.Any(extension => fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The SHA-256 of a file in a checksum file: the line that names it ("hash  file", "hash *dir/file", "SHA256 (file) = hash") – or the only
    /// hash of a file of one ("file.iso.sha256"). Empty when there is none.
    /// </summary>
    internal static string ChecksumFor(string text, string fileName)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        foreach (var line in lines)
        {
            var names = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)
                .Select(token => token.Trim('*', '(', ')'))
                .Select(token => token[(token.LastIndexOf('/') + 1)..]);
            if (names.Any(name => name.Equals(fileName, StringComparison.OrdinalIgnoreCase)) && Sha256Token().Match(line) is { Success: true } match)
            {
                return match.Value.ToLowerInvariant();
            }
        }

        var all = Sha256Token().Matches(text);
        return all.Count == 1 ? all[0].Value.ToLowerInvariant() : "";
    }

    /// <summary>The SHA-256 by the expression of the source (group sha256) – or, without one, as a checksum file names it. Empty when there is none.</summary>
    internal static string ChecksumFor(string text, string fileName, string pattern)
    {
        if (pattern.Length == 0)
        {
            return ChecksumFor(text, fileName);
        }

        try
        {
            var match = new Regex(pattern, RegexOptions.CultureInvariant, RegexTimeout).Match(text);
            var sha256 = match.Success ? match.Groups["sha256"].Value : "";
            return sha256.Length == 64 && Sha256Token().IsMatch(sha256) ? sha256.ToLowerInvariant() : "";
        }
        catch (Exception exception) when (exception is ArgumentException or RegexMatchTimeoutException)
        {
            return "";
        }
    }

    private static CatalogEntry ToEntry(CatalogEntry product, Found image, bool newest)
    {
        var unpacked = IsUnpacked(Path.GetFileName(new Uri(image.Url).LocalPath));
        return new CatalogEntry
        {
            Id = product.Id,
            Name = product.Name,
            Description = product.Description,
            Architecture = product.Architecture,
            Version = image.Label,
            IsNewest = newest,
            Url = image.Url,
            DownloadSha256 = image.Sha256,
            ImageSha256 = unpacked ? image.Sha256 : "",
            ChecksumUrl = image.ChecksumUrl,
            ChecksumPattern = image.ChecksumUrl.Length > 0 ? image.ChecksumPattern : "",
            DownloadSize = image.Size,
            ImageSize = unpacked ? image.Size : 0,
        };
    }

    // ---- text ----------------------------------------------------------------------------------------------------------------

    private static async Task<List<Found>> TextAsync(ImageSourceSpec spec, Func<string, Task<string>> fetch, int count)
    {
        List<Dictionary<string, string>> releases = [[]];
        if (spec.ReleasesUrl.Length > 0)
        {
            releases =
            [
                .. Values(spec.ReleasesPattern, await fetch(spec.ReleasesUrl))
                    .GroupBy(values => values.GetValueOrDefault("release", ""))
                    .Select(group => group.First())
                    .OrderByDescending(values => values.GetValueOrDefault("release", ""), VersionOrder.Instance)
                    .Take(count),
            ];
        }

        // a release whose text is not there (yet) is left out – as long as one of them answers
        var addresses = releases.Select(values => Fill(spec.Url, values)).ToList();
        var texts = await Task.WhenAll(addresses.Select(async address =>
        {
            try
            {
                return (Text: await fetch(address), Error: (Exception?)null);
            }
            catch (HttpRequestException exception) when (releases.Count > 1)
            {
                return (Text: "", Error: exception);
            }
        }));
        if (texts.All(text => text.Error is not null))
        {
            throw texts[0].Error!;
        }

        var found = new List<(Found Image, Dictionary<string, string> Values)>();
        for (var index = 0; index < releases.Count; index++)
        {
            if (texts[index].Error is not null)
            {
                continue;
            }

            var address = addresses[index];
            var folder = address[..(address.LastIndexOf('/') + 1)];
            foreach (var groups in Values(spec.Pattern, texts[index].Text))
            {
                var values = new Dictionary<string, string>(releases[index], StringComparer.Ordinal) { ["dir"] = folder };
                foreach (var (name, value) in groups)
                {
                    values[name] = value;
                }

                var version = values.GetValueOrDefault("version", "");
                if (version.Length == 0)
                {
                    continue;
                }

                var download = spec.Download.Length > 0 ? Fill(spec.Download, values) : folder + values.GetValueOrDefault("file", "");
                var sha256 = values.GetValueOrDefault("sha256", "").ToLowerInvariant();
                var checksum = sha256.Length == 0 && spec.Checksum.Length > 0 ? Fill(spec.Checksum, values) : "";
                var label = spec.Label.Length > 0 ? Fill(spec.Label, values) : version;
                found.Add((new Found(version, label, download, sha256, checksum, 0, FillPattern(spec.ChecksumPattern, values)), values));
            }
        }

        return spec.Distinct.Length == 0
            ? [.. found.Select(item => item.Image)]
            : [.. found.GroupBy(item => item.Values.GetValueOrDefault(spec.Distinct, ""))
                .Select(group => group.OrderByDescending(item => item.Image.Version, VersionOrder.Instance).First().Image)];
    }

    /// <summary>The named groups of every match (a group that did not take part is "").</summary>
    private static List<Dictionary<string, string>> Values(string pattern, string text)
    {
        var regex = new Regex(pattern, RegexOptions.Multiline | RegexOptions.CultureInvariant, RegexTimeout);
        var names = regex.GetGroupNames().Where(name => !int.TryParse(name, out _)).ToList();
        return
        [
            .. regex.Matches(text.ReplaceLineEndings("\n")).Select(match =>
                names.ToDictionary(name => name, name => match.Groups[name].Success ? match.Groups[name].Value : "", StringComparer.Ordinal)),
        ];
    }

    /// <summary>"https://x/{dist}/SHA256SUMS" with dist = noble → "https://x/noble/SHA256SUMS"; an unknown name becomes "".</summary>
    internal static string Fill(string template, IReadOnlyDictionary<string, string> values) =>
        Placeholder().Replace(template, match => values.GetValueOrDefault(match.Groups[1].Value, ""));

    /// <summary>An expression with {values}: they are filled in as literal text (7.4.1 matches only itself); a quantifier such as {64} stays.</summary>
    internal static string FillPattern(string pattern, IReadOnlyDictionary<string, string> values) =>
        Placeholder().Replace(pattern, match => Regex.Escape(values.GetValueOrDefault(match.Groups[1].Value, "")));

    // ---- github --------------------------------------------------------------------------------------------------------------

    private static async Task<List<Found>> GitHubAsync(ImageSourceSpec spec, Func<string, Task<string>> fetch)
    {
        var asset = new Regex(spec.Asset, RegexOptions.CultureInvariant, RegexTimeout);
        using var document = JsonDocument.Parse(await fetch($"https://api.github.com/repos/{spec.Repo}/releases?per_page=20"));
        var found = new List<Found>();
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return found;
        }

        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (Bool(release, "draft") || Bool(release, "prerelease") || !release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var matching = assets.EnumerateArray()
                .Select(item => (Item: item, Match: asset.Match(Field(item, "name"))))
                .Where(pair => pair.Match.Success)
                .ToList();
            if (matching.Count == 0)
            {
                continue;
            }

            var (file, match) = spec.PickLast ? matching[^1] : matching[0];
            var version = match.Groups["version"] is { Success: true } group ? group.Value : Field(release, "tag_name").TrimStart('v');
            var digest = Field(file, "digest");
            var sha256 = digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..].ToLowerInvariant() : "";
            found.Add(new Found(version, version, Field(file, "browser_download_url"), sha256, "", Size(Field(file, "size"))));
        }

        return found;
    }

    // ---- json ----------------------------------------------------------------------------------------------------------------

    internal static List<Found> Json(ImageSourceSpec spec, string json)
    {
        using var document = JsonDocument.Parse(json);
        var matches = spec.Match.Select(pair => (Field: pair.Key, Regex: new Regex(pair.Value, RegexOptions.CultureInvariant, RegexTimeout))).ToList();
        var versionPattern = spec.VersionPattern.Length > 0 ? new Regex(spec.VersionPattern, RegexOptions.CultureInvariant, RegexTimeout) : null;
        var found = new List<Found>();
        foreach (var item in Walk(document.RootElement, spec.Items.Split('.', StringSplitOptions.RemoveEmptyEntries)))
        {
            if (item.ValueKind != JsonValueKind.Object || !matches.All(match => match.Regex.IsMatch(Field(item, match.Field))))
            {
                continue;
            }

            var url = Field(item, spec.DownloadField);
            var version = versionPattern is null ? Field(item, spec.VersionField)
                : versionPattern.Match(url) is { Success: true } match ? match.Groups["version"].Value : "";
            if (version.Length == 0 || url.Length == 0)
            {
                continue;
            }

            var sha256 = Field(item, spec.Sha256Field).ToLowerInvariant();
            var values = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["version"] = version,
                ["file"] = Uri.TryCreate(url, UriKind.Absolute, out var address) ? Path.GetFileName(address.LocalPath) : "",
            };
            var checksum = sha256.Length == 0 && spec.Checksum.Length > 0 ? Fill(spec.Checksum, values) : "";
            found.Add(new Found(version, version, url, sha256, checksum, Size(Field(item, spec.SizeField)), FillPattern(spec.ChecksumPattern, values)));
        }

        return found;
    }

    /// <summary>The elements at the path; arrays on the way (and at its end) are walked through.</summary>
    private static IEnumerable<JsonElement> Walk(JsonElement element, IReadOnlyList<string> path, int step = 0)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray())
            {
                foreach (var found in Walk(child, path, step))
                {
                    yield return found;
                }
            }

            yield break;
        }

        if (step == path.Count)
        {
            yield return element;
            yield break;
        }

        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(path[step], out var next))
        {
            foreach (var found in Walk(next, path, step + 1))
            {
                yield return found;
            }
        }
    }

    /// <summary>A field as text (a number as its digits); "" when there is none.</summary>
    private static string Field(JsonElement item, string name) =>
        name.Length == 0 || item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out var value) ? ""
        : value.ValueKind == JsonValueKind.String ? value.GetString() ?? ""
        : value.ValueKind == JsonValueKind.Number ? value.GetRawText()
        : "";

    private static bool Bool(JsonElement item, string name) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static long Size(string text) => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : 0;

    private static bool IsHttps(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    /// <summary>Orders "26.04.1" after "26.04", "9.3-1" after "9.2-1" and "22.10" after "22.3": the runs of digits as numbers.</summary>
    internal sealed partial class VersionOrder : IComparer<string>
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
            [.. Digits().Matches(version ?? "").Select(match => long.TryParse(match.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0)];

        [GeneratedRegex(@"\d+")]
        private static partial Regex Digits();
    }

    /// <summary>{name} – a name starts with a letter, so the quantifier {64} of an expression is none.</summary>
    [GeneratedRegex(@"\{([A-Za-z_][A-Za-z0-9_]*)\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\b[0-9a-fA-F]{64}\b")]
    private static partial Regex Sha256Token();
}
