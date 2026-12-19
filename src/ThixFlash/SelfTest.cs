using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using DiscUtils.Fat;
using DiscUtils.Streams;
using MatCloud.Contract;
using ThixFlash.Core.Business;
using ThixFlash.Core.Imaging;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;

namespace ThixFlash;

/// <summary>
/// "ThixFlash.exe --self-test &lt;report file&gt;": the published program checks itself – everything trimming or single-file packaging could
/// break silently: JSON of settings, sync and update manifest, SQLite and the store of profiles and history, reading images (ISO 9660, the WIM
/// header, a packed Raspberry Pi image), the engine against image files standing in for drives (a raw write with the Raspberry Pi setup and the
/// check, a Windows setup stick in FAT32 with autounattend.xml, a backup, formatting), the unpacking (gzip, zstd), the protected token store,
/// Windows shortcuts (COM) and the windows of the app. It runs in a fresh temporary data folder (Program sets it), never touches a real drive,
/// writes a report and ends with exit code 0 (all passed) or 1. CI runs it on every Windows build.
/// </summary>
internal static class SelfTest
{
    public const string Argument = "--self-test";

    public static async Task<int> RunAsync(string reportPath)
    {
        App.ApplyLanguage(MatDesktop.MatLanguage.German);
        var report = new StringBuilder($"ThixFlash {AppInfo.Version} self test, data folder {AppPaths.DataDirectory}{Environment.NewLine}");
        var failures = 0;
        TokenStore.UseMemoryForTests(true);
        ProcessRunner.ForTests = (_, _) => new ProcessResult(0, "", "");
        var work = Path.Combine(AppPaths.DataDirectory, "self-test-drives");
        Directory.CreateDirectory(work);
        var stick = new TargetDrive { Id = Path.Combine(work, "stick.img"), Model = "Selbsttest-Stick", Size = 640L * 1024 * 1024, IsFile = true, IsRemovable = true };
        var card = new TargetDrive { Id = Path.Combine(work, "card.img"), Model = "Selbsttest-Karte", Size = 128L * 1024 * 1024, IsFile = true, IsRemovable = true };
        DriveService.ListForTests = () => [stick, card];

        async Task Check(string name, Func<Task<string>> check)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                var note = await check();
                report.AppendLine($"ok    {name} ({watch.ElapsedMilliseconds} ms){(note.Length > 0 ? " – " + note : "")}");
            }
            catch (Exception exception)
            {
                failures++;
                report.AppendLine($"FAIL  {name}: {exception}");
            }
        }

        await Check("settings (JSON)", () =>
        {
            SettingsService.Update(settings => settings with { VerifyAfterWriting = false, Theme = ThemeChoice.Dark, DefaultBackupFormat = BackupFormat.Zip });
            SettingsStore.Reset();
            var read = SettingsService.Get();
            Ensure(read is { VerifyAfterWriting: false, Theme: ThemeChoice.Dark, DefaultBackupFormat: BackupFormat.Zip }, "settings did not survive a save");
            return Task.FromResult("");
        });

        await Check("update manifest (JSON)", () =>
        {
            const string json = """{"version":"0.1.9-20261115","channel":"release","buildNumber":9,"setup":"ThixFlashSetup.exe","sha256":"AB","packages":{"win-x64":{"file":"ThixFlashSetup.exe","sha256":"AB"}}}""";
            var manifest = new HttpResponseMessage { Content = new StringContent(json, Encoding.UTF8, "application/json") }.Content
                .ReadFromJsonAsync<UpdateManifest>().GetAwaiter().GetResult();
            Ensure(manifest is { BuildNumber: 9 } && UpdateService.PackageFor(manifest, "win-x64")?.File == "ThixFlashSetup.exe", "manifest not read");
            return Task.FromResult("");
        });

        await Check("MatCloud contract (JSON)", () =>
        {
            var now = DateTimeOffset.UtcNow;
            var item = new SyncItemDto { Collection = "profiles", Key = Guid.NewGuid().ToString("D"), Data = "{\"name\":\"x\"}", UpdatedAt = now, Revision = 3 };
            var json = JsonSerializer.Serialize(new SyncChangeSet([item], 3, false), CloudContract.Json);
            var back = JsonSerializer.Deserialize<SyncChangeSet>(json, CloudContract.Json);
            Ensure(back is { Latest: 3 } && back.Items[0].Key == item.Key, "change set not read back");
            Ensure(CloudApps.Find(CloudApps.Flash)?.Name == "ThixFlash", "app id missing in the contract");
            return Task.FromResult("");
        });

        await Check("store (SQLite: profiles, history) and sample images", () =>
        {
            SampleData.Create();
            Ensure(ProfileService.List().Count == 3 && HistoryService.List().Count == 3, "samples missing");
            return Task.FromResult($"{ProfileService.List().Count} profiles");
        });

        await Check("images (ISO 9660, WIM, packed Raspberry Pi image, Unraid zip)", () =>
        {
            var windows = ImageService.Inspect(SampleData.PathOf(SampleData.WindowsIso));
            Ensure(windows is { IsWindows: true, IsWindows11: true, Editions.Count: 3 } && windows.Modes.Contains(WriteMode.Files), "Windows ISO not recognised");
            var linux = ImageService.Inspect(SampleData.PathOf(SampleData.LinuxIso));
            Ensure(linux is { Flavor: ImageFlavor.Linux, IsHybrid: true } && linux.Title.StartsWith("Ubuntu", StringComparison.Ordinal), $"Linux ISO: {linux.Title}");
            var pi = ImageService.Inspect(SampleData.PathOf(SampleData.PiImage));
            Ensure(pi is { Flavor: ImageFlavor.RaspberryPi, HasFatPartition: true, Compression: ImageCompression.Gzip }, "Pi image not recognised");
            Ensure(pi.PiSetup == PiSetupFormat.Script && RaspberryPiService.TimeZones.Contains("Europe/Berlin"), "Pi setup: format or time zones missing");
            RaspberryPiService.Remember(new RaspberryPiOptions { IsEnabled = true, HostName = "selbsttest", Password = "geheim123" });
            Ensure(RaspberryPiService.Suggested() is { HostName: "selbsttest", Password: "geheim123" }, "Pi setup of the last card not kept");
            var unraid = ImageService.Inspect(SampleData.PathOf(SampleData.UnraidArchive));
            Ensure(unraid is { Flavor: ImageFlavor.Unraid, Kind: ImageKind.Archive, Title: "Unraid OS 7.4.1" }, "Unraid zip not recognised");
            return Task.FromResult($"{windows.Title}, {linux.Title}, {pi.Title}, {unraid.Title}");
        });

        await Check("Images herunterladen (the built-in catalog, every kind of source from the sample catalog, the dialog)", async () =>
        {
            CatalogService.FetchForTests = SampleCatalog.Fetch;
            try
            {
                var sections = await CatalogService.LoadSectionsAsync();
                IEnumerable<CatalogEntry> Products(IEnumerable<CatalogEntry> entries) => entries.SelectMany(entry => entry.IsFolder ? Products(entry.Children) : [entry]);
                var products = sections.SelectMany(section => Products(section.Entries)).ToList();
                Ensure(products.Count > 20, $"only {products.Count} products in the catalog");
                var counts = new List<string>();
                foreach (var id in new[] { "ubuntu-desktop", "proxmox-ve", "truenas", "opnsense", "shredos", "fedora-workstation", "tails", "unraid" })
                {
                    var versions = await CatalogService.VersionsAsync(products.Single(product => product.Id == id));
                    Ensure(versions.Count > 0 && versions.All(version => version.HasChecksum && version.Url.StartsWith("https://", StringComparison.Ordinal)), $"{id}: no versions");
                    counts.Add($"{id} {versions.Count}");
                }

                Ensure((await CatalogService.LoadAsync(sections.Single(section => section.ImagerUrl.Length > 0))).Count == 3, "Raspberry Pi catalog not read");
                Ensure(products.Where(product => product.Id.StartsWith("windows", StringComparison.Ordinal)).All(product => product.IsBrowserDownload), "Windows entries");
                var dialog = new Dialogs.CatalogDialog();
                dialog.Show();
                await dialog.LoadAsync("linux");
                await dialog.OpenAsync(dialog.ListOf("linux").Entries.First(entry => entry.Name == "Ubuntu"));
                await dialog.Resolving;
                await Settle();
                Ensure(dialog.SelectedVersion?.IsNewest == true, "dialog does not show the versions of Ubuntu");
                dialog.Close();
                return string.Join(", ", counts);
            }
            finally
            {
                CatalogService.FetchForTests = null;
            }
        });

        await Check("unpacking (zstd through SharpCompress)", () =>
        {
            var path = Path.Combine(work, "data.img.zst");
            var data = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("ThixFlash ", 10_000)));
            using (var output = File.Create(path))
            using (var zstd = new SharpCompress.Compressors.ZStandard.CompressionStream(output, 3, 1 << 16, false))
            {
                zstd.Write(data);
            }

            using var source = ImageSource.Open(path);
            using var copy = new MemoryStream();
            source.Content.CopyTo(copy);
            Ensure(source.Compression == ImageCompression.Zstd && copy.ToArray().SequenceEqual(data), "zstd not unpacked");
            return Task.FromResult("");
        });

        await Check("engine: Raspberry Pi image with setup, checked", async () =>
        {
            var job = FlashService.PrepareWrite(new WriteRequest
            {
                DriveId = card.Id,
                ImagePath = SampleData.PathOf(SampleData.PiImage),
                Mode = WriteMode.Raw,
                Verify = true,
                RaspberryPi = new RaspberryPiOptions { IsEnabled = true, HostName = "selbsttest", UserName = "anna", Password = "geheim123", EnableSsh = true, WifiName = "Zuhause", WifiPassword = "wlanpasswort", WifiCountry = "DE" },
            });
            var result = await FlashService.RunAsync(job);
            Ensure(result.Success, result.Message);
            using var disk = File.OpenRead(card.Id);
            var boot = PartitionReader.Read(disk).First(partition => partition.IsFatLike);
            using var fat = new FatFileSystem(new SubStream(disk, boot.Start, boot.Length));
            Ensure(fat.FileExists("firstrun.sh"), "firstrun.sh missing");
            using var cmdline = new StreamReader(fat.OpenFile("cmdline.txt", FileMode.Open, FileAccess.Read));
            Ensure(cmdline.ReadToEnd().Contains("systemd.run=/boot/firstrun.sh", StringComparison.Ordinal), "cmdline.txt not extended");
            return result.Message;
        });

        await Check("engine: Windows setup stick (FAT32, autounattend.xml), backup, format", async () =>
        {
            var job = FlashService.PrepareWrite(new WriteRequest
            {
                DriveId = stick.Id,
                ImagePath = SampleData.PathOf(SampleData.WindowsIso),
                Mode = WriteMode.Files,
                Scheme = PartitionScheme.Gpt,
                Verify = true,
                Windows = new WindowsSetupOptions { RemoveHardwareChecks = true, LocalAccountName = "Anna" },
            });
            var result = await FlashService.RunAsync(job);
            Ensure(result.Success, result.Message);
            using (var disk = File.OpenRead(stick.Id))
            {
                var partition = PartitionReader.Read(disk).Single();
                using var fat = new FatFileSystem(new SubStream(disk, partition.Start, partition.Length));
                Ensure(fat.FileExists(@"sources\install.wim") && fat.FileExists("autounattend.xml") && fat.FileExists(@"sources\api-ms-win-downlevel-shlwapi-l1-1-0.dll"), "files missing");
            }

            var backup = Path.Combine(work, "stick.img.gz");
            var backupResult = await FlashService.RunAsync(FlashService.PrepareBackup(new BackupRequest(stick.Id, backup, BackupFormat.ImgGz)));
            Ensure(backupResult.Success && File.Exists(backup), backupResult.Message);
            var format = await FlashService.RunAsync(FlashService.PrepareFormat(new FormatRequest(stick.Id, FormatFileSystem.Fat32, PartitionScheme.Mbr, "SELBSTTEST")));
            Ensure(format.Success, format.Message);
            return $"{result.Message} / {backupResult.Message}";
        });

        await Check("engine: Unraid stick (FAT32 UNRAID on MBR, server name and address)", async () =>
        {
            var job = FlashService.PrepareWrite(new WriteRequest
            {
                DriveId = stick.Id,
                ImagePath = SampleData.PathOf(SampleData.UnraidArchive),
                Mode = WriteMode.Files,
                Verify = true,
                Unraid = new UnraidOptions { ServerName = "selbsttest", UseStaticAddress = true, IpAddress = "192.168.1.20", Netmask = "255.255.255.0", Gateway = "192.168.1.1", DnsServer = "192.168.1.1" },
            });
            var result = await FlashService.RunAsync(job);
            Ensure(result.Success, result.Message);
            using var disk = File.OpenRead(stick.Id);
            var partition = PartitionReader.Read(disk).Single();
            using var fat = new FatFileSystem(new SubStream(disk, partition.Start, partition.Length));
            Ensure(fat.VolumeLabel.Trim() == "UNRAID" && fat.FileExists("bzroot") && fat.FileExists(@"EFI\boot\bootx64.efi"), "stick not as Unraid wants it");
            using var ident = new StreamReader(fat.OpenFile(@"config\ident.cfg", FileMode.Open, FileAccess.Read));
            Ensure(ident.ReadToEnd().Contains("NAME=\"selbsttest\"", StringComparison.Ordinal), "server name not set");
            return result.Message;
        });

        await Check("install options (installer.json, arguments)", () =>
        {
            Ensure(InstallerOptions.Config is { Autostart: not null, DesktopShortcut: not null, AutomaticUpdates: not null, MinimizeToTray: not null }, "installer.json not read");
            var request = InstallerOptions.Parse([InstallerOptions.QuietArgument, "--autostart=no", "--desktop-shortcut=yes"]);
            Ensure(request is { Action: SetupAction.Install, Choices: { Autostart: false, DesktopShortcut: true } }, "arguments not read");
            return Task.FromResult("");
        });

        await Check("token store", () =>
        {
            TokenStore.UseMemoryForTests(false);
            try
            {
                var stored = TokenStore.Save("self-test", "geheim");
                Ensure(TokenStore.Read("self-test", stored) == "geheim", "token not read back");
                TokenStore.Delete("self-test");
            }
            finally
            {
                TokenStore.UseMemoryForTests(true);
            }

            return Task.FromResult("");
        });

        if (OperatingSystem.IsWindows())
        {
            await Check("shortcut (COM)", () =>
            {
                var link = Path.Combine(AppPaths.DataDirectory, "ThixFlash.lnk");
                Core.Platform.Windows.ShellLink.Write(link, App.ExecutablePath, AppPaths.DataDirectory, "Selbsttest", App.ExecutablePath);
                Ensure(File.Exists(link) && new FileInfo(link).Length > 0, "no .lnk written");
                return Task.FromResult("");
            });

            await Check("drives of this computer (only asking)", () =>
            {
                var drives = Core.Infrastructure.Disks.WindowsDisks.List();
                Ensure(drives.Count > 0 && drives.Any(drive => drive.IsSystem), "no system drive found");
                return Task.FromResult($"{drives.Count} drives");
            });
        }

        await Check("windows and bindings", async () =>
        {
            var window = new MainWindow();
            window.ShowFromTray();
            await Settle();
            await window.WritePage.SetImageAsync(SampleData.PathOf(SampleData.WindowsIso));
            await Settle();
            Ensure(window.WritePage.WindowsTab.IsVisible, "Windows tab not shown");
            await window.WritePage.SetImageAsync(SampleData.PathOf(SampleData.PiImage));
            await Settle();
            Ensure(window.WritePage.RaspberryPiTab.IsVisible, "Raspberry Pi tab not shown");
            await window.WritePage.SetImageAsync(SampleData.PathOf(SampleData.UnraidArchive));
            await Settle();
            Ensure(window.WritePage.UnraidTab.IsVisible && !window.WritePage.RaspberryPiTab.IsVisible, "Unraid tab not shown");
            window.ShowBackups(newBackup: true);
            await Settle();
            window.ShowProfiles();
            await Settle();
            Ensure(window.ProfilesPage.Table.Items.Count == 3, "profiles not listed");
            window.ShowDrives();
            await Settle();
            window.ShowHistory();
            await Settle();
            window.ShowSettings();
            await Settle();
            window.ShowAbout();
            await Settle();
            if (OperatingSystem.IsWindows())
            {
                var setup = Setup.ThixFlashSetup.Create(isUninstall: false, InstallService.IsInstalled, InstallService.InstalledVersion, InstallService.ProgramFolder, _ => Task.CompletedTask);
                setup.Show();
                await Settle();
                setup.Close();
            }

            ProblemReports.WriteHang(TimeSpan.FromSeconds(9), withDump: false);
            Dialogs.ProblemReportDialog.ShowUnseen()?.Close();
            window.IsExiting = true;
            window.Close();
            return "";
        });

        report.AppendLine(failures == 0 ? "PASSED" : $"FAILED ({failures})");
        await File.WriteAllTextAsync(reportPath, report.ToString(), Encoding.UTF8);

        // The temporary data folder goes again (unless the report was written into it).
        DriveService.ListForTests = null;
        FlashStore.Close();
        if (!Path.GetFullPath(reportPath).StartsWith(Path.GetFullPath(AppPaths.DataDirectory), StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Directory.Delete(AppPaths.DataDirectory, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        return failures == 0 ? 0 : 1;
    }

    private static void Ensure(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static async Task Settle()
    {
        for (var round = 0; round < 10; round++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await Task.Delay(30);
        }
    }
}
