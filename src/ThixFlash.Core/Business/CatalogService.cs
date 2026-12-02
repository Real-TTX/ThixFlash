using System.Text.Json;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Business;

/// <summary>
/// The catalog of systems for the Raspberry Pi – the list the Raspberry Pi Imager shows, read from downloads.raspberrypi.com (kept for the next
/// start without network) – and the download of an image into the download folder (a file of the same size is taken as it is). The checksum of
/// the unpacked image is checked while it is written.
/// </summary>
public static class CatalogService
{
    public const string CatalogUrl = "https://downloads.raspberrypi.com/os_list_imagingutility_v4.json";

    private static readonly HttpClient Http = CreateClient();

    /// <summary>Tests: the JSON of a catalog address instead of the network.</summary>
    internal static Func<string, string>? FetchForTests { get; set; }

    private static string CacheFile => Path.Combine(AppPaths.DataDirectory, "catalog.json");

    /// <summary>The catalog (from the network, else the copy of the last time).</summary>
    public static async Task<IReadOnlyList<CatalogEntry>> LoadAsync(CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureDownloadsAllowed();
        string json;
        try
        {
            json = await FetchAsync(CatalogUrl, cancellationToken);
            Directory.CreateDirectory(AppPaths.DataDirectory);
            await File.WriteAllTextAsync(CacheFile, json, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            Log.Warning($"Catalog not reachable: {exception.Message}");
            json = File.Exists(CacheFile)
                ? await File.ReadAllTextAsync(CacheFile, CancellationToken.None)
                : throw new BusinessException("Der Katalog ist nicht erreichbar – ist der Computer online?");
        }

        return Parse(json);
    }

    /// <summary>The entries of a folder that are loaded on demand.</summary>
    public static async Task<IReadOnlyList<CatalogEntry>> LoadFolderAsync(CatalogEntry folder, CancellationToken cancellationToken = default)
    {
        if (folder.Children.Count > 0 || folder.ChildrenUrl.Length == 0)
        {
            return folder.Children;
        }

        try
        {
            return Parse(await FetchAsync(folder.ChildrenUrl, cancellationToken));
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException)
        {
            throw new BusinessException("Dieser Teil des Katalogs ist nicht erreichbar – ist der Computer online?");
        }
    }

    /// <summary>Downloads the image of an entry into the download folder; returns the file.</summary>
    public static async Task<string> DownloadAsync(CatalogEntry entry, IProgress<(long Done, long Total)> progress, CancellationToken cancellationToken)
    {
        AccessPolicy.EnsureDownloadsAllowed();
        if (!Uri.TryCreate(entry.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new BusinessException("Für diesen Eintrag gibt es keinen Download.");
        }

        var folder = SettingsService.DownloadFolder();
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, entry.FileName);
        if (File.Exists(target) && entry.DownloadSize > 0 && new FileInfo(target).Length == entry.DownloadSize)
        {
            progress.Report((entry.DownloadSize, entry.DownloadSize));
            return target;
        }

        var part = target + ".part";
        try
        {
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? entry.DownloadSize;
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
            {
                var buffer = new byte[1 << 20];
                long done = 0;
                var lastReport = Environment.TickCount64;
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    done += read;
                    if (Environment.TickCount64 - lastReport > 200)
                    {
                        lastReport = Environment.TickCount64;
                        progress.Report((done, total));
                    }
                }

                progress.Report((done, total));
            }

            File.Move(part, target, overwrite: true);
            Log.Info($"Downloaded {entry.FileName}");
            return target;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or TaskCanceledException)
        {
            TryDelete(part);
            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            throw new BusinessException($"Der Download ist fehlgeschlagen: {exception.Message}");
        }
        catch (OperationCanceledException)
        {
            TryDelete(part);
            throw;
        }
    }

    /// <summary>The entries of the catalog JSON (os_list, or a plain array of a subitems file).</summary>
    internal static IReadOnlyList<CatalogEntry> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var list = root.ValueKind == JsonValueKind.Array ? root : root.TryGetProperty("os_list", out var osList) ? osList : default;
        return list.ValueKind == JsonValueKind.Array ? Entries(list) : [];
    }

    private static List<CatalogEntry> Entries(JsonElement array)
    {
        var entries = new List<CatalogEntry>();
        foreach (var item in array.EnumerateArray())
        {
            var url = Text(item, "url");
            var children = item.TryGetProperty("subitems", out var subitems) && subitems.ValueKind == JsonValueKind.Array ? Entries(subitems) : [];
            var childrenUrl = Text(item, "subitems_url");
            if (url.Length > 0 && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                continue; // "Erase", "Use custom": the Imager's own actions
            }

            if (url.Length == 0 && children.Count == 0 && childrenUrl.Length == 0)
            {
                continue;
            }

            entries.Add(new CatalogEntry
            {
                Name = Text(item, "name"),
                Description = Text(item, "description"),
                Url = url,
                Children = children,
                ChildrenUrl = childrenUrl,
                DownloadSize = Number(item, "image_download_size"),
                ImageSize = Number(item, "extract_size"),
                ImageSha256 = Text(item, "extract_sha256"),
                ReleaseDate = Text(item, "release_date"),
                Devices = item.TryGetProperty("devices", out var devices) && devices.ValueKind == JsonValueKind.Array
                    ? devices.EnumerateArray().Where(device => device.ValueKind == JsonValueKind.String).Select(device => device.GetString()!).ToList()
                    : [],
                InitFormat = Text(item, "init_format"),
            });
        }

        return entries;
    }

    private static string Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static long Number(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : 0;

    private static async Task<string> FetchAsync(string url, CancellationToken cancellationToken)
    {
        if (FetchForTests is { } fake)
        {
            return fake(url);
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new IOException("Not an https address.");
        }

        return await Http.GetStringAsync(uri, cancellationToken);
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(60) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"ThixFlash/{AppInfo.BuildNumber}");
        return client;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Could not remove {Path.GetFileName(path)}: {exception.Message}");
        }
    }
}
