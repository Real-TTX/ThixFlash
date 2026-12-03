using System.Globalization;
using System.Text.Json;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Business;

/// <summary>
/// catalog/images.json – the tabs, folders and products of "Images herunterladen" (catalog/README.md describes the file). The app reads the file
/// of its branch on GitHub (release: main, nightly: dev), so a new image needs no new ThixFlash; the copy built in stands in without network. A
/// kind of source this version does not know leaves its product out (a newer catalog never breaks an older ThixFlash); a newer "format" is not
/// read at all.
/// </summary>
internal static class CatalogFile
{
    /// <summary>The format this version reads.</summary>
    public const int Format = 1;

    private const string Repository = "https://raw.githubusercontent.com/Real-TTX/ThixFlash/";

    /// <summary>The catalog of the branch of this build: nightly reads dev, every other main.</summary>
    public static string Url(string channel) => $"{Repository}{(channel == "nightly" ? "dev" : "main")}/catalog/images.json";

    /// <summary>The catalog built into this ThixFlash.</summary>
    public static string Embedded()
    {
        using var stream = typeof(CatalogFile).Assembly.GetManifestResourceStream("catalog-images.json")
            ?? throw new InvalidOperationException("The catalog is not built in.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>The tabs of the catalog; {locale} of the pages becomes the language of the computer ("de-de").</summary>
    public static IReadOnlyList<CatalogSection> Parse(string json, CultureInfo culture)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("sections", out var sections) || sections.ValueKind != JsonValueKind.Array)
        {
            throw new FormatException("The catalog has no sections.");
        }

        if (root.TryGetProperty("format", out var format) && format.TryGetInt32(out var number) && number > Format)
        {
            throw new FormatException($"The catalog has format {number}, this ThixFlash reads {Format}.");
        }

        var locale = Locale(culture);
        var result = new List<CatalogSection>();
        foreach (var section in sections.EnumerateArray())
        {
            var name = Text(section, "name");
            if (name.Length == 0)
            {
                continue;
            }

            var source = section.TryGetProperty("source", out var sourceElement) ? sourceElement : default;
            if (source.ValueKind == JsonValueKind.Object)
            {
                if (Text(source, "kind") == "raspberrypi" && IsHttps(Text(source, "url")))
                {
                    result.Add(new CatalogSection { Id = Text(section, "id"), Name = name, ImagerUrl = Text(source, "url") });
                }

                continue;
            }

            var entries = Entries(section, locale);
            if (entries.Count > 0)
            {
                result.Add(new CatalogSection { Id = Text(section, "id"), Name = name, Entries = entries });
            }
        }

        return result;
    }

    /// <summary>"de-DE" → "de-de" (Microsoft's pages); a culture without a region is "en-us".</summary>
    internal static string Locale(CultureInfo culture) =>
        culture.Name.Length == 5 && culture.Name[2] == '-' ? culture.Name.ToLowerInvariant() : "en-us";

    private static List<CatalogEntry> Entries(JsonElement parent, string locale)
    {
        var entries = new List<CatalogEntry>();
        if (!parent.TryGetProperty("entries", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return entries;
        }

        foreach (var item in array.EnumerateArray())
        {
            if (Entry(item, locale) is { } entry)
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    private static CatalogEntry? Entry(JsonElement item, string locale)
    {
        var entry = new CatalogEntry
        {
            Id = Text(item, "id"),
            Name = Text(item, "name"),
            Description = Text(item, "description"),
            Architecture = Text(item, "architecture"),
            VersionCount = item.TryGetProperty("versions", out var versions) && versions.TryGetInt32(out var count) ? Math.Clamp(count, 1, 10) : 1,
        };
        if (entry.Name.Length == 0)
        {
            return null;
        }

        if (item.TryGetProperty("entries", out _))
        {
            var children = Entries(item, locale);
            return children.Count > 0 ? entry with { Children = children } : null;
        }

        if (!item.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var kind = Text(source, "kind");
        if (kind == "browser")
        {
            var page = Text(source, "page").Replace("{locale}", locale, StringComparison.Ordinal);
            var files = Strings(source, "files");
            return IsHttps(page) && files.Count > 0 ? entry with { PageUrl = page, BrowserFilePatterns = files } : null;
        }

        var releases = source.TryGetProperty("releases", out var releasesElement) && releasesElement.ValueKind == JsonValueKind.Object ? releasesElement : default;
        var spec = kind switch
        {
            "text" => new ImageSourceSpec
            {
                Kind = kind,
                Url = Text(source, "url"),
                Pattern = Text(source, "pattern"),
                Download = Text(source, "download"),
                Checksum = Text(source, "checksum"),
                ChecksumPattern = Text(source, "checksumPattern"),
                Distinct = Text(source, "distinct"),
                Label = Text(source, "label"),
                ReleasesUrl = releases.ValueKind == JsonValueKind.Object ? Text(releases, "url") : "",
                ReleasesPattern = releases.ValueKind == JsonValueKind.Object ? Text(releases, "pattern") : "",
            },
            "github" => new ImageSourceSpec
            {
                Kind = kind,
                Repo = Text(source, "repo"),
                Asset = Text(source, "asset"),
                PickLast = Text(source, "pick") == "last",
            },
            "json" => new ImageSourceSpec
            {
                Kind = kind,
                Url = Text(source, "url"),
                Items = Text(source, "items"),
                Match = source.TryGetProperty("match", out var match) && match.ValueKind == JsonValueKind.Object
                    ? match.EnumerateObject().Where(field => field.Value.ValueKind == JsonValueKind.String).ToDictionary(field => field.Name, field => field.Value.GetString() ?? "")
                    : new Dictionary<string, string>(),
                VersionField = Text(source, "version"),
                VersionPattern = Text(source, "versionPattern"),
                DownloadField = Text(source, "download"),
                Sha256Field = Text(source, "sha256"),
                SizeField = Text(source, "size"),
                Checksum = Text(source, "checksum"),
                ChecksumPattern = Text(source, "checksumPattern"),
            },
            _ => null,
        };
        if (spec is null)
        {
            Log.Info($"Catalog: {entry.Name} has a kind of source this ThixFlash does not know ({kind}), left out");
            return null;
        }

        var complete = spec.Kind switch
        {
            "text" => spec.Url.Length > 0 && spec.Pattern.Length > 0 && (spec.ReleasesUrl.Length == 0 || spec.ReleasesPattern.Length > 0),
            "github" => spec.Repo.Contains('/') && spec.Asset.Length > 0,
            _ => IsHttps(spec.Url) && spec.DownloadField.Length > 0 && (spec.VersionField.Length > 0 || spec.VersionPattern.Length > 0),
        };
        return complete ? entry with { Source = spec } : null;
    }

    private static bool IsHttps(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    private static string Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static List<string> Strings(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? [.. value.EnumerateArray().Where(element => element.ValueKind == JsonValueKind.String).Select(element => element.GetString() ?? "").Where(text => text.Length > 0)]
            : [];
}
