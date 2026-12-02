using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Business;

/// <summary>
/// "Images herunterladen": Windows from Microsoft (its official page in the browser – Microsoft hands out its download links only there; ThixFlash
/// takes the ISO from the download folder once the browser has saved it), Linux from the distributions' own sources (<see cref="LinuxCatalog"/>)
/// and the systems for the Raspberry Pi from the list of the Raspberry Pi Imager (downloads.raspberrypi.com). What is read from the network is
/// kept for the next time without network. ThixFlash downloads into the download folder (a file of the same size is taken as it is), checks the
/// download against its SHA-256 and the unpacked image again while it is written.
/// </summary>
public static class CatalogService
{
    public const string CatalogUrl = "https://downloads.raspberrypi.com/os_list_imagingutility_v4.json";

    /// <summary>The marks of a download a browser has not finished (Firefox, Chrome/Edge, Safari).</summary>
    private static readonly string[] UnfinishedSuffixes = [".part", ".crdownload", ".download"];

    private static readonly HttpClient Http = CreateClient();

    /// <summary>Tests: the text of an address instead of the network.</summary>
    internal static Func<string, string>? FetchForTests { get; set; }

    /// <summary>Tests: the content (and its length) of a download instead of the network.</summary>
    internal static Func<string, (Stream Content, long Length)>? DownloadForTests { get; set; }

    /// <summary>Tests: the folders the browser saves into.</summary>
    internal static IReadOnlyList<string>? BrowserFoldersForTests { get; set; }

    /// <summary>How often the download folders are looked at while the browser downloads.</summary>
    internal static TimeSpan BrowserPollInterval { get; set; } = TimeSpan.FromSeconds(2);

    private static string CacheFolder => Path.Combine(AppPaths.DataDirectory, "catalog");

    /// <summary>The entries of a tab (from the network, else the copy of the last time).</summary>
    public static async Task<IReadOnlyList<CatalogEntry>> LoadAsync(CatalogSection section, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureDownloadsAllowed();
        switch (section)
        {
            case CatalogSection.Windows:
                return WindowsEntries(CultureInfo.CurrentUICulture);
            case CatalogSection.Linux:
                return LinuxCatalog.Distributions;
            default:
                try
                {
                    return Parse(await FetchAsync(CatalogUrl, cancellationToken));
                }
                catch (Exception exception) when (IsUnreachable(exception, cancellationToken))
                {
                    throw new BusinessException("Der Katalog ist nicht erreichbar – ist der Computer online?");
                }
                catch (JsonException)
                {
                    throw new BusinessException("Der Katalog des Raspberry Pi Imagers ließ sich nicht lesen.");
                }
        }
    }

    /// <summary>The entries of a folder that are loaded on demand (a distribution, a folder of the Raspberry Pi Imager).</summary>
    public static async Task<IReadOnlyList<CatalogEntry>> LoadFolderAsync(CatalogEntry folder, CancellationToken cancellationToken = default)
    {
        if (folder.Children.Count > 0 || (folder.Feed == CatalogFeed.None && folder.ChildrenUrl.Length == 0))
        {
            return folder.Children;
        }

        AccessPolicy.EnsureDownloadsAllowed();
        try
        {
            return folder.Feed == CatalogFeed.None
                ? Parse(await FetchAsync(folder.ChildrenUrl, cancellationToken))
                : await LinuxCatalog.LoadAsync(folder.Feed, url => FetchAsync(url, cancellationToken), url => SizeOfAsync(url, cancellationToken));
        }
        catch (Exception exception) when (IsUnreachable(exception, cancellationToken))
        {
            throw new BusinessException($"{folder.Name} ist nicht erreichbar – ist der Computer online?");
        }
        catch (Exception exception) when (exception is JsonException or FormatException)
        {
            Log.Warning($"Catalog of {folder.Name} not readable: {exception.Message}");
            throw new BusinessException($"Die Liste von {folder.Name} ließ sich nicht lesen.");
        }
    }

    /// <summary>Windows 11 (PCs and Arm) and Windows 10: the pages of Microsoft in the language of the computer.</summary>
    internal static IReadOnlyList<CatalogEntry> WindowsEntries(CultureInfo culture)
    {
        var locale = culture.Name.Length == 5 && culture.Name[2] == '-' ? culture.Name.ToLowerInvariant() : "en-us";
        var page = $"https://www.microsoft.com/{locale}/software-download/";
        return
        [
            new()
            {
                Name = "Windows 11",
                Description = "Für PCs mit Intel- oder AMD-Prozessor – Home, Pro und Education in einem ISO.",
                Architecture = "x64",
                PageUrl = page + "windows11",
                BrowserFilePatterns = ["Win11_*x64*.iso"],
            },
            new()
            {
                Name = "Windows 11 für Arm",
                Description = "Für PCs mit Arm-Prozessor (Snapdragon) – Home, Pro und Education in einem ISO.",
                Architecture = "Arm64",
                PageUrl = page + "windows11arm64",
                BrowserFilePatterns = ["Win11_*Arm64*.iso"],
            },
            new()
            {
                Name = "Windows 10",
                Description = "Microsoft pflegt Windows 10 seit Oktober 2025 nicht mehr. Unter Windows zeigt die Seite das Media Creation Tool: dort „ISO-Datei“ wählen und im Download-Ordner speichern.",
                Architecture = "x64",
                PageUrl = page + "windows10ISO",
                BrowserFilePatterns = ["Win10_*.iso", "Windows*.iso"],
            },
        ];
    }

    /// <summary>Downloads the image of an entry into the download folder and checks it; returns the file.</summary>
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
        var existing = File.Exists(target) ? new FileInfo(target).Length : 0;
        var existingChecked = false;
        if (existing > 0 && existing == entry.DownloadSize)
        {
            if (await IsIntactAsync(target, entry, progress, cancellationToken))
            {
                return target;
            }

            existingChecked = true;
        }

        var part = target + ".part";
        HttpResponseMessage? response = null;
        try
        {
            Stream content;
            long total;
            if (DownloadForTests is { } fake)
            {
                (content, total) = fake(uri.AbsoluteUri);
            }
            else
            {
                response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                response.EnsureSuccessStatusCode();
                total = response.Content.Headers.ContentLength ?? entry.DownloadSize;
                content = await response.Content.ReadAsStreamAsync(cancellationToken);
            }

            // the same file from an earlier download (the sources without a size in their list)
            if (!existingChecked && existing > 0 && existing == total && await IsIntactAsync(target, entry, progress, cancellationToken))
            {
                await content.DisposeAsync();
                return target;
            }

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (content)
            await using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
            {
                var buffer = new byte[1 << 20];
                long done = 0;
                var lastReport = Environment.TickCount64;
                int read;
                while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    hash.AppendData(buffer, 0, read);
                    done += read;
                    if (Environment.TickCount64 - lastReport > 200)
                    {
                        lastReport = Environment.TickCount64;
                        progress.Report((done, total));
                    }
                }

                progress.Report((done, total));
            }

            if (entry.DownloadSha256.Length > 0 && !Convert.ToHexStringLower(hash.GetHashAndReset()).Equals(entry.DownloadSha256, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(part);
                Log.Warning($"Download of {entry.FileName} does not match its checksum");
                throw new BusinessException("Der Download ist beschädigt: seine Prüfsumme stimmt nicht. Bitte noch einmal versuchen.");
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
        finally
        {
            response?.Dispose();
        }
    }

    /// <summary>The folders a browser saves into: the download folder of ThixFlash and the Downloads folder of the user.</summary>
    public static IReadOnlyList<string> BrowserFolders() => BrowserFoldersForTests
        ?? [.. new[] { SettingsService.DownloadFolder(), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads") }
            .Select(Path.GetFullPath).Distinct(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)];

    /// <summary>
    /// Waits until the browser has saved the image of a page into a download folder: a file of the entry's names, written after
    /// <paramref name="sinceUtc"/>, finished (no .part, .crdownload or .download beside it) and no longer growing. Returns it.
    /// </summary>
    public static async Task<string> WaitForBrowserDownloadAsync(CatalogEntry entry, DateTime sinceUtc, CancellationToken cancellationToken)
    {
        if (!entry.IsBrowserDownload)
        {
            throw new BusinessException("Dieser Eintrag wird nicht im Browser heruntergeladen.");
        }

        // the clocks of file systems are coarse
        var since = sinceUtc - TimeSpan.FromSeconds(5);
        (string Path, long Length, DateTime WriteTime)? previous = null;
        while (true)
        {
            var current = FindBrowserFile(entry, since);
            if (current is { } file && previous == file)
            {
                Log.Info($"Took {System.IO.Path.GetFileName(file.Path)} from the browser's download");
                return file.Path;
            }

            previous = current;
            await Task.Delay(BrowserPollInterval, cancellationToken);
        }
    }

    private static (string Path, long Length, DateTime WriteTime)? FindBrowserFile(CatalogEntry entry, DateTime since)
    {
        var options = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true, RecurseSubdirectories = false };
        (string Path, long Length, DateTime WriteTime)? newest = null;
        foreach (var folder in BrowserFolders().Where(Directory.Exists))
        {
            foreach (var path in entry.BrowserFilePatterns.SelectMany(pattern => Directory.EnumerateFiles(folder, pattern, options)))
            {
                var info = new FileInfo(path);
                if (info.Length == 0 || info.LastWriteTimeUtc < since
                    || UnfinishedSuffixes.Any(suffix => File.Exists(path + suffix) || Directory.Exists(path + suffix)))
                {
                    continue;
                }

                if (newest is null || info.LastWriteTimeUtc > newest.Value.WriteTime)
                {
                    newest = (path, info.Length, info.LastWriteTimeUtc);
                }
            }
        }

        return newest;
    }

    /// <summary>The entries of the catalog JSON of the Raspberry Pi Imager (os_list, or a plain array of a subitems file).</summary>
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
                DownloadSha256 = Text(item, "image_download_sha256"),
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

    internal static string Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static long Number(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : 0;

    /// <summary>The network did not answer (a cancel by the person is no such case: it goes on as a cancel).</summary>
    private static bool IsUnreachable(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException or TaskCanceledException or IOException && !cancellationToken.IsCancellationRequested;

    /// <summary>The text of an address – kept, and the kept one when the network does not answer.</summary>
    private static async Task<string> FetchAsync(string url, CancellationToken cancellationToken)
    {
        var cache = Path.Combine(CacheFolder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..24] + ".txt");
        try
        {
            string text;
            if (FetchForTests is { } fake)
            {
                text = fake(url);
            }
            else
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                {
                    throw new IOException("Not an https address.");
                }

                text = await Http.GetStringAsync(uri, cancellationToken);
            }

            Directory.CreateDirectory(CacheFolder);
            await File.WriteAllTextAsync(cache, text, cancellationToken);
            return text;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException && !cancellationToken.IsCancellationRequested && File.Exists(cache))
        {
            Log.Warning($"{url} not reachable, the copy of the last time is used: {exception.Message}");
            return await File.ReadAllTextAsync(cache, CancellationToken.None);
        }
    }

    /// <summary>The length of a download (HEAD); 0 when the server does not say it within a few seconds – it is only shown.</summary>
    private static async Task<long> SizeOfAsync(string url, CancellationToken cancellationToken)
    {
        if (FetchForTests is not null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return 0; // tests and snapshots never touch the network
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, uri);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            return response.IsSuccessStatusCode ? response.Content.Headers.ContentLength ?? 0 : 0;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException && !cancellationToken.IsCancellationRequested)
        {
            return 0;
        }
    }

    /// <summary>An earlier download is taken when its checksum (if the source names one) is right.</summary>
    private static async Task<bool> IsIntactAsync(string path, CatalogEntry entry, IProgress<(long Done, long Total)> progress, CancellationToken cancellationToken)
    {
        var length = new FileInfo(path).Length;
        if (entry.DownloadSha256.Length == 0)
        {
            progress.Report((length, length));
            return true;
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true))
        {
            var buffer = new byte[1 << 20];
            long done = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                done += read;
                progress.Report((done, length));
            }
        }

        var intact = Convert.ToHexStringLower(hash.GetHashAndReset()).Equals(entry.DownloadSha256, StringComparison.OrdinalIgnoreCase);
        if (!intact)
        {
            Log.Warning($"{entry.FileName} in the download folder does not match its checksum: it is downloaded again");
        }

        return intact;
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
