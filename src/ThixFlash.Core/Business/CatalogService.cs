using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Business;

/// <summary>
/// "Images herunterladen" (catalog/images.json, <see cref="CatalogFile"/>): Windows from Microsoft (its official page in the browser – Microsoft
/// hands out its download links only there; ThixFlash takes the ISO from the download folder once the browser has saved it), Linux, server and NAS
/// systems and tools in their newest versions, read from their own sources (<see cref="ImageResolver"/>), and the systems for the Raspberry Pi
/// from the list of the Raspberry Pi Imager. What is read from the network is kept for the next time without network. ThixFlash downloads into
/// the download folder (a file of the same size is taken as it is), checks the download against its SHA-256 and the unpacked image again while
/// it is written.
/// </summary>
public static class CatalogService
{
    /// <summary>The list of the Raspberry Pi Imager (the tab of the catalog names it; this is the one of the built-in catalog).</summary>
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

    /// <summary>The address of the catalog this ThixFlash reads (its branch on GitHub).</summary>
    public static string CatalogFileUrl => CatalogFile.Url(AppInfo.Channel);

    /// <summary>The tabs of the catalog: the one of the repository (kept for no network), else the one built in.</summary>
    public static async Task<IReadOnlyList<CatalogSection>> LoadSectionsAsync(CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureDownloadsAllowed();
        try
        {
            return CatalogFile.Parse(await FetchAsync(CatalogFileUrl, cancellationToken), CultureInfo.CurrentUICulture);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException or JsonException or FormatException
                                          && !cancellationToken.IsCancellationRequested)
        {
            Log.Warning($"Catalog of the repository not used ({exception.Message}): the built-in one");
            return CatalogFile.Parse(CatalogFile.Embedded(), CultureInfo.CurrentUICulture);
        }
    }

    /// <summary>The entries of a tab: its products and folders, or the list of the Raspberry Pi Imager.</summary>
    public static async Task<IReadOnlyList<CatalogEntry>> LoadAsync(CatalogSection section, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureDownloadsAllowed();
        if (section.ImagerUrl.Length == 0)
        {
            return section.Entries;
        }

        try
        {
            return Parse(await FetchAsync(section.ImagerUrl, cancellationToken));
        }
        catch (Exception exception) when (IsUnreachable(exception, cancellationToken))
        {
            throw new BusinessException(T("Der Katalog ist nicht erreichbar – ist der Computer online?", "The catalog cannot be reached – is the computer online?"));
        }
        catch (JsonException)
        {
            throw new BusinessException(T("Der Katalog des Raspberry Pi Imagers ließ sich nicht lesen.", "The catalog of the Raspberry Pi Imager could not be read."));
        }
    }

    /// <summary>The entries of a folder (of the catalog, or loaded on demand from the Raspberry Pi Imager).</summary>
    public static async Task<IReadOnlyList<CatalogEntry>> LoadFolderAsync(CatalogEntry folder, CancellationToken cancellationToken = default)
    {
        if (folder.Children.Count > 0 || folder.ChildrenUrl.Length == 0)
        {
            return folder.Children;
        }

        AccessPolicy.EnsureDownloadsAllowed();
        try
        {
            return Parse(await FetchAsync(folder.ChildrenUrl, cancellationToken));
        }
        catch (Exception exception) when (IsUnreachable(exception, cancellationToken))
        {
            throw new BusinessException(F("{0} ist nicht erreichbar – ist der Computer online?", "{0} cannot be reached – is the computer online?", folder.Name));
        }
        catch (JsonException exception)
        {
            Log.Warning($"Catalog of {folder.Name} not readable: {exception.Message}");
            throw new BusinessException(F("Die Liste von {0} ließ sich nicht lesen.", "The list of {0} could not be read.", folder.Name));
        }
    }

    /// <summary>
    /// The versions of a product, newest first (as many as it offers), read from its source; a size the source does not name comes from a HEAD
    /// request (only shown).
    /// </summary>
    public static async Task<IReadOnlyList<CatalogEntry>> VersionsAsync(CatalogEntry product, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureDownloadsAllowed();
        if (!product.IsProduct)
        {
            return [];
        }

        IReadOnlyList<CatalogEntry> versions;
        try
        {
            versions = await ImageResolver.ResolveAsync(product, url => FetchAsync(url, cancellationToken));
        }
        catch (Exception exception) when (IsUnreachable(exception, cancellationToken))
        {
            throw new BusinessException(F("{0} ist nicht erreichbar – ist der Computer online?", "{0} cannot be reached – is the computer online?", product.Name));
        }
        catch (Exception exception) when (exception is JsonException or FormatException or ArgumentException or System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            Log.Warning($"Versions of {product.Name} not readable: {exception.Message}");
            throw new BusinessException(F("Die Versionen von {0} ließen sich nicht lesen.", "The versions of {0} could not be read.", product.Name));
        }

        if (versions.Count == 0)
        {
            Log.Warning($"No version of {product.Name} found in its source");
            throw new BusinessException(F("Für {0} hat ThixFlash gerade keine Version gefunden.", "ThixFlash found no version of {0} right now.", product.Name));
        }

        var sizes = await Task.WhenAll(versions.Select(version => version.DownloadSize > 0 ? Task.FromResult(version.DownloadSize) : SizeOfAsync(version.Url, cancellationToken)));
        return
        [
            .. versions.Select((version, index) => version.DownloadSize > 0 || sizes[index] <= 0 ? version
                : version with { DownloadSize = sizes[index], ImageSize = ImageResolver.IsUnpacked(version.FileName) ? sizes[index] : 0 }),
        ];
    }

    /// <summary>Downloads the image of an entry into the download folder and checks it; returns the file.</summary>
    public static async Task<string> DownloadAsync(CatalogEntry entry, IProgress<(long Done, long Total)> progress, CancellationToken cancellationToken)
    {
        AccessPolicy.EnsureDownloadsAllowed();
        if (!Uri.TryCreate(entry.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new BusinessException(T("Für diesen Eintrag gibt es keinen Download.", "There is no download for this entry."));
        }

        if (entry.DownloadSha256.Length == 0 && entry.ChecksumUrl.Length > 0)
        {
            entry = await WithChecksumAsync(entry, cancellationToken);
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
                throw new BusinessException(T("Der Download ist beschädigt: seine Prüfsumme stimmt nicht. Bitte noch einmal versuchen.",
                    "The download is damaged: its checksum does not match. Please try again."));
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

            throw new BusinessException(F("Der Download ist fehlgeschlagen: {0}", "The download failed: {0}", exception.Message));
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
            throw new BusinessException(T("Dieser Eintrag wird nicht im Browser heruntergeladen.", "This entry is not downloaded in the browser."));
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
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                url = "https://" + url["http://".Length..]; // Ubuntu and OSMC are listed without encryption, their servers know https
            }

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

            await KeepAsync(cache, text, cancellationToken);
            return text;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException && !cancellationToken.IsCancellationRequested && File.Exists(cache))
        {
            Log.Warning($"{url} not reachable, the copy of the last time is used: {exception.Message}");
            return await File.ReadAllTextAsync(cache, CancellationToken.None);
        }
    }

    /// <summary>
    /// Keeps the text of an address for no network. Only a help: when it cannot be written (the same address read twice at once, e.g. a product
    /// selected twice in quick succession, writes the same file), the text read is used all the same.
    /// </summary>
    private static async Task KeepAsync(string cache, string text, CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(CacheFolder);
            await File.WriteAllTextAsync(cache, text, cancellationToken);
        }
        catch (IOException exception)
        {
            Log.Warning($"The copy of {Path.GetFileName(cache)} for no network was not written: {exception.Message}");
        }
    }

    /// <summary>The checksum the source keeps apart from the version (CHECKSUMS.TXT, file.iso.sha256): without one ThixFlash does not download.</summary>
    private static async Task<CatalogEntry> WithChecksumAsync(CatalogEntry entry, CancellationToken cancellationToken)
    {
        string text;
        try
        {
            text = await FetchAsync(entry.ChecksumUrl, cancellationToken);
        }
        catch (Exception exception) when (IsUnreachable(exception, cancellationToken))
        {
            throw new BusinessException(T("Die Prüfsumme des Downloads ist nicht erreichbar – ist der Computer online?", "The checksum of the download cannot be reached – is the computer online?"));
        }

        var sha256 = ImageResolver.ChecksumFor(text, entry.FileName, entry.ChecksumPattern);
        if (sha256.Length == 0)
        {
            Log.Warning($"No checksum of {entry.FileName} in {entry.ChecksumUrl}");
            throw new BusinessException(T("Die Prüfsumme dieses Downloads ließ sich nicht lesen – ungeprüft lädt ThixFlash ihn nicht.",
                "The checksum of this download could not be read – ThixFlash does not download it unchecked."));
        }

        return entry with { DownloadSha256 = sha256, ImageSha256 = ImageResolver.IsUnpacked(entry.FileName) ? sha256 : entry.ImageSha256 };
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
