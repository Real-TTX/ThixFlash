using System.IO.Compression;
using System.Text;
using System.Text.Json;
using DiscUtils;
using DiscUtils.Fat;
using DiscUtils.Streams;
using ThixFlash.Core.Business;
using ThixFlash.Core.Imaging;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Infrastructure.Disks;
using ThixFlash.Core.Models;
using BlockCacheStream = ThixFlash.Core.Imaging.BlockCacheStream;

namespace ThixFlash.Tests;

/// <summary>
/// The business layer and the engine against image files standing in for drives: reading images (Windows installer, hybrid Linux ISO, packed
/// Raspberry Pi OS), writing byte for byte with the check, a Windows setup stick in FAT32 (long names, autounattend.xml, own files, GPT and MBR),
/// the Raspberry Pi setup in both styles, backups and restoring, formatting, the permission checks, the rules of the forms, profiles, the
/// catalog, the parts (SHA-512 crypt, WPA key, WIM header, partition tables, the block cache, the worker's JSON, diskutil's plists).
/// </summary>
public sealed class CoreTests : IDisposable
{
    private const long MiB = 1024 * 1024;

    private readonly TestData _data = new();

    public CoreTests() => SampleData.Create();

    public void Dispose() => _data.Dispose();

    // ---- Images -------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_windows_installer_is_recognised_with_its_editions_and_written_as_files()
    {
        var image = ImageService.Inspect(SampleData.PathOf(SampleData.WindowsIso));
        Assert.Equal(ImageKind.Iso, image.Kind);
        Assert.Equal(ImageFlavor.WindowsInstaller, image.Flavor);
        Assert.True(image.IsWindows11);
        Assert.Equal("Windows 11 – Installation", image.Title);
        Assert.Equal(["Windows 11 Home", "Windows 11 Pro", "Windows 11 Education"], image.Editions.Select(edition => edition.Name));
        Assert.Equal(WriteMode.Files, image.DefaultMode);
        Assert.Equal(OperatingSystem.IsWindows(), image.Modes.Contains(WriteMode.WindowsToGo));
        Assert.DoesNotContain(WriteMode.Raw, image.Modes);
        Assert.True(image.HasEfiBoot);
        Assert.True(image.HasBiosBoot);
    }

    [Fact]
    public void A_hybrid_linux_iso_is_written_byte_for_byte_or_as_files()
    {
        var image = ImageService.Inspect(SampleData.PathOf(SampleData.LinuxIso));
        Assert.Equal(ImageFlavor.Linux, image.Flavor);
        Assert.True(image.IsHybrid);
        Assert.Equal("Ubuntu 24.04.1 LTS", image.Title);
        Assert.Equal([WriteMode.Raw, WriteMode.Files], image.Modes);
        Assert.Equal(image.FileSize, image.RequiredSize);
    }

    [Fact]
    public void A_packed_raspberry_pi_image_is_recognised_by_its_boot_partition()
    {
        var image = ImageService.Inspect(SampleData.PathOf(SampleData.PiImage));
        Assert.Equal(ImageKind.RawDisk, image.Kind);
        Assert.Equal(ImageCompression.Gzip, image.Compression);
        Assert.Equal(ImageFlavor.RaspberryPi, image.Flavor);
        Assert.Equal("Raspberry Pi OS", image.Title);
        Assert.True(image.HasFatPartition);
        Assert.Null(image.ContentSize);
        Assert.Equal(96 * MiB, image.RequiredSize);
        Assert.Equal([WriteMode.Raw], image.Modes);
    }

    [Fact]
    public void A_file_that_is_no_image_is_refused_at_its_field()
    {
        var path = Path.Combine(_data.Folder, "notes.txt");
        File.WriteAllText(path, "keine Partitionstabelle, kein ISO");
        Assert.Equal("Image", Assert.Throws<BusinessException>(() => ImageService.Inspect(path)).Field);
        Assert.Equal("Image", Assert.Throws<BusinessException>(() => ImageService.Inspect(Path.Combine(_data.Folder, "fehlt.iso"))).Field);
    }

    [Fact]
    public void Packed_images_are_unpacked_on_the_fly()
    {
        var content = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("ThixFlash ", 50_000)));
        var gz = Path.Combine(_data.Folder, "a.img.gz");
        using (var output = File.Create(gz))
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest))
        {
            gzip.Write(content);
        }

        var zip = Path.Combine(_data.Folder, "a.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            archive.CreateEntry("readme.txt").Open().Dispose();
            using var entry = archive.CreateEntry("disk.img").Open();
            entry.Write(content);
        }

        var zst = Path.Combine(_data.Folder, "a.img.zst");
        using (var output = File.Create(zst))
        using (var zstd = new SharpCompress.Compressors.ZStandard.CompressionStream(output, 3, 1 << 16, false))
        {
            zstd.Write(content);
        }

        foreach (var (path, compression) in new[] { (gz, ImageCompression.Gzip), (zip, ImageCompression.Zip), (zst, ImageCompression.Zstd) })
        {
            using var source = ImageSource.Open(path);
            using var copy = new MemoryStream();
            source.Content.CopyTo(copy);
            Assert.Equal(compression, source.Compression);
            Assert.Equal(content, copy.ToArray());
            Assert.True(compression == ImageCompression.Zip || source.FileRead == source.FileLength); // a zip is read back and forth
        }

        using var zipped = ImageSource.Open(zip);
        Assert.Equal("disk.img", zipped.InnerName);
        Assert.Equal(content.Length, zipped.ContentLength);
    }

    // ---- Writing --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_raw_image_is_written_checked_and_carries_the_raspberry_pi_setup()
    {
        var card = _data.AddDrive("card", 128 * MiB);
        var job = FlashService.PrepareWrite(new WriteRequest
        {
            DriveId = card.Id,
            ImagePath = SampleData.PathOf(SampleData.PiImage),
            Mode = WriteMode.Raw,
            Verify = true,
            RaspberryPi = new RaspberryPiOptions
            {
                IsEnabled = true, HostName = "wohnzimmer", UserName = "anna", Password = "geheim123", EnableSsh = true, WifiName = "Zuhause", WifiPassword = "wlanpasswort",
                WifiCountry = "DE", TimeZone = "Europe/Berlin", KeyboardLayout = "de",
            },
            Files = [new InjectedFile { TargetPath = "thixflash/hello.txt", ContentBase64 = Convert.ToBase64String("hallo"u8.ToArray()) }],
        });

        // the job carries hashes, never the passwords
        Assert.StartsWith("$6$", job.RaspberryPi!.PasswordHash);
        Assert.Equal(ShaCrypt.WifiKey("Zuhause", "wlanpasswort"), job.RaspberryPi.WifiKey);
        Assert.DoesNotContain("geheim123", JsonSerializer.Serialize(job, WorkerMessage.Json));
        Assert.DoesNotContain("wlanpasswort", JsonSerializer.Serialize(job, WorkerMessage.Json));

        var result = await FlashService.RunAsync(job);
        Assert.True(result.Success, result.Message);
        Assert.Matches("^[0-9a-f]{64}$", result.Sha256);
        Assert.Contains("geprüft", result.Message);
        Assert.Contains("firstrun.sh", result.Message);

        using var disk = File.OpenRead(card.Id);
        var boot = PartitionReader.Read(disk).First(partition => partition.IsFatLike);
        using var fat = new FatFileSystem(new SubStream(disk, boot.Start, boot.Length));
        var script = Read(fat, "firstrun.sh");
        Assert.Contains("set_hostname 'wohnzimmer'", script);
        Assert.Contains($"'{job.RaspberryPi.PasswordHash}'", script);
        Assert.Contains("set_wlan 'Zuhause'", script);
        Assert.Contains("rm -f /boot/firmware/firstrun.sh", script);
        Assert.DoesNotContain("geheim123", script);
        var cmdline = Read(fat, "cmdline.txt");
        Assert.EndsWith(" systemd.run=/boot/firmware/firstrun.sh systemd.run_success_action=reboot systemd.unit=kernel-command-line.target\n", cmdline);
        Assert.Single(cmdline.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal("hallo", Read(fat, @"thixflash\hello.txt"));
        Assert.Single(HistoryService.List(), entry => entry.Kind == JobKind.Write && entry.Success && entry.Sha256 == result.Sha256);
    }

    [Fact]
    public async Task A_newer_raspberry_pi_os_gets_its_setup_through_cloud_init()
    {
        var image = Path.Combine(_data.Folder, "2025-12-04-raspios-trixie-arm64.img.gz");
        SampleData.CreatePiImage(image);
        RewriteIssue(image, "Raspberry Pi reference 2025-12-04\n");
        var card = _data.AddDrive("card", 128 * MiB);
        var result = await FlashService.RunAsync(FlashService.PrepareWrite(new WriteRequest
        {
            DriveId = card.Id,
            ImagePath = image,
            Mode = WriteMode.Raw,
            RaspberryPi = new RaspberryPiOptions { IsEnabled = true, HostName = "kueche", UserName = "anna", Password = "geheim123", EnableSsh = true, WifiName = "Zuhause", WifiPassword = "wlanpasswort", WifiCountry = "DE" },
        }));
        Assert.True(result.Success, result.Message);
        using var disk = File.OpenRead(card.Id);
        var boot = PartitionReader.Read(disk).First(partition => partition.IsFatLike);
        using var fat = new FatFileSystem(new SubStream(disk, boot.Start, boot.Length));
        var userData = Read(fat, "user-data");
        Assert.StartsWith("#cloud-config", userData);
        Assert.Contains("hostname: \"kueche\"", userData);
        Assert.Contains("passwd: \"$6$", userData);
        Assert.Contains("enable_ssh: true", userData);
        var network = Read(fat, "network-config");
        Assert.Contains("\"Zuhause\":", network);
        Assert.Contains($"password: \"{ShaCrypt.WifiKey("Zuhause", "wlanpasswort")}\"", network);
        Assert.False(fat.FileExists("firstrun.sh"));
        Assert.DoesNotContain("systemd.run", Read(fat, "cmdline.txt"));
    }

    [Fact]
    public async Task A_windows_setup_stick_gets_the_files_long_names_the_answers_and_own_files_on_gpt_and_mbr()
    {
        var extra = Path.Combine(_data.Folder, "drivers");
        Directory.CreateDirectory(Path.Combine(extra, "net"));
        File.WriteAllText(Path.Combine(extra, "net", "e1000.inf"), "[Version]");
        foreach (var scheme in new[] { PartitionScheme.Gpt, PartitionScheme.Mbr })
        {
            var stick = _data.AddDrive($"stick-{scheme}", 600 * MiB);
            var job = FlashService.PrepareWrite(new WriteRequest
            {
                DriveId = stick.Id,
                ImagePath = SampleData.PathOf(SampleData.WindowsIso),
                Mode = WriteMode.Files,
                Scheme = scheme,
                VolumeLabel = "Win11 Setup!",
                Verify = true,
                Windows = new WindowsSetupOptions { RemoveHardwareChecks = true, AllowLocalAccount = true, LocalAccountName = "Anna", DisableBitLocker = true },
                Files = [new InjectedFile { TargetPath = "$WinPEDriver$", SourcePath = extra }],
            });
            Assert.Equal("WIN11 SETUP", job.VolumeLabel);
            var result = await FlashService.RunAsync(job);
            Assert.True(result.Success, result.Message);
            Assert.Contains("autounattend.xml", result.Message);

            using var disk = File.OpenRead(stick.Id);
            var partition = Assert.Single(PartitionReader.Read(disk), candidate => candidate.Content != PartitionContent.Protective);
            Assert.Equal(1 * MiB, partition.Start);
            if (scheme == PartitionScheme.Gpt)
            {
                Assert.Equal(PartitionReader.BasicDataType.ToString(), partition.TypeText);
            }
            else
            {
                Assert.Equal("0x0C", partition.TypeText);
            }

            using var fat = new FatFileSystem(new SubStream(disk, partition.Start, partition.Length));
            Assert.Equal("WIN11 SETUP", fat.VolumeLabel.Trim());
            Assert.True(fat.FileExists(@"sources\install.wim"));
            Assert.True(fat.FileExists(@"sources\api-ms-win-downlevel-shlwapi-l1-1-0.dll"));
            Assert.True(fat.FileExists(@"efi\boot\bootx64.efi"));
            Assert.True(fat.FileExists("bootmgr"));
            Assert.Equal("[Version]", Read(fat, @"$WinPEDriver$\net\e1000.inf"));
            var answers = Read(fat, "autounattend.xml");
            Assert.Contains("BypassTPMCheck", answers);
            Assert.Contains("BypassNRO", answers);
            Assert.Contains("PreventDeviceEncryption", answers);
            Assert.Contains("<Name>Anna</Name>", answers);
        }
    }

    [Fact]
    public async Task A_broken_stick_fails_the_check()
    {
        var card = _data.AddDrive("fake-card", 128 * MiB);
        var job = FlashService.PrepareWrite(new WriteRequest { DriveId = card.Id, ImagePath = SampleData.PathOf(SampleData.LinuxIso), Mode = WriteMode.Raw, Verify = true });
        var result = FlashEngine.Run(job with { ExpectedSha256 = new string('0', 64) }, new InlineProgress<JobProgress>(_ => { }), _ => { }, CancellationToken.None);
        Assert.False(result.Success);
        Assert.Contains("Prüfsumme", result.Message);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_backup_reads_up_to_the_last_partition_and_restores_byte_for_byte()
    {
        var card = _data.AddDrive("card", 128 * MiB);
        Assert.True((await FlashService.RunAsync(FlashService.PrepareWrite(new WriteRequest { DriveId = card.Id, ImagePath = SampleData.PathOf(SampleData.PiImage), Mode = WriteMode.Raw }))).Success);
        var written = File.ReadAllBytes(card.Id)[..(int)(96 * MiB)];

        foreach (var format in Enum.GetValues<BackupFormat>())
        {
            var backup = Path.Combine(_data.Folder, $"backup{Texts.BackupExtension(format)}");
            var result = await FlashService.RunAsync(FlashService.PrepareBackup(new BackupRequest(card.Id, backup, format, UsedOnly: true)));
            Assert.True(result.Success, result.Message);
            Assert.Equal(96 * MiB, result.Bytes);
            Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(written)), result.Sha256);

            var copy = _data.AddDrive($"copy-{format}", 128 * MiB);
            var restore = await FlashService.RunAsync(FlashService.PrepareWrite(new WriteRequest { DriveId = copy.Id, ImagePath = backup, Mode = WriteMode.Raw, Verify = true }));
            Assert.True(restore.Success, restore.Message);
            Assert.Equal(result.Sha256, restore.Sha256);
        }

        Assert.Equal(3, HistoryService.Backups().Count(entry => entry.DriveName == "card"));
        Assert.Equal("File", Assert.Throws<BusinessException>(() => FlashService.PrepareBackup(new BackupRequest(card.Id, card.Id, BackupFormat.Img))).Field);
        var whole = await FlashService.RunAsync(FlashService.PrepareBackup(new BackupRequest(card.Id, Path.Combine(_data.Folder, "whole.img"), BackupFormat.Img, UsedOnly: false)));
        Assert.Equal(128 * MiB, whole.Bytes);
    }

    [Fact]
    public async Task Formatting_makes_one_fat32_volume_and_exfat_goes_to_the_system()
    {
        var stick = _data.AddDrive("stick", 600 * MiB);
        var result = await FlashService.RunAsync(FlashService.PrepareFormat(new FormatRequest(stick.Id, FormatFileSystem.Fat32, PartitionScheme.Mbr, "Daten")));
        Assert.True(result.Success, result.Message);
        using (var disk = File.OpenRead(stick.Id))
        {
            var partition = Assert.Single(PartitionReader.Read(disk));
            using var fat = new FatFileSystem(new SubStream(disk, partition.Start, partition.Length));
            Assert.Equal("DATEN", fat.VolumeLabel.Trim());
            Assert.Empty(fat.GetFiles(""));
        }

        Assert.Equal("Label", Assert.Throws<BusinessException>(() => FlashService.PrepareFormat(new FormatRequest(stick.Id, FormatFileSystem.Fat32, PartitionScheme.Mbr, "VIEL ZU LANGER NAME"))).Field);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal("FileSystem", Assert.Throws<BusinessException>(() => FlashService.PrepareFormat(new FormatRequest(stick.Id, FormatFileSystem.Ntfs, PartitionScheme.Mbr, "X"))).Field);
        }
    }

    [Fact]
    public void Fat32_reaches_far_beyond_the_32_gb_of_windows_format()
    {
        // ThixFlash builds FAT32 itself: a 256 GB stick gets one volume (Windows' own format stops at 32 GB)
        var size = 256L * 1024 * MiB;
        var disk = new SparseMemoryStream();
        disk.SetLength(size);
        using (var fat = FlashEngine.CreateFatVolume(disk, size, 512, PartitionScheme.Gpt, "GROSS", _ => { }))
        {
            Assert.Equal(FatType.Fat32, fat.FatVariant);
            Assert.True(fat.Size > 250L * 1024 * MiB);
        }

        disk.Position = 0;
        Assert.Single(PartitionReader.Read(disk));
    }

    // ---- Checks ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_system_and_internal_disks_are_never_written()
    {
        var system = new TargetDrive { Id = @"\\.\PhysicalDrive0", Model = "Samsung SSD 990 PRO", Size = 2_000_398_934_016, Bus = DriveBus.Nvme, IsSystem = true };
        var internalDisk = new TargetDrive { Id = @"\\.\PhysicalDrive1", Model = "WD Blue", Size = 1_000_204_886_016, Bus = DriveBus.Sata };
        var external = new TargetDrive { Id = @"\\.\PhysicalDrive4", Model = "Samsung PSSD T7", Size = 1_000_204_886_016, Bus = DriveBus.Usb, IsExternalDisk = true };
        var locked = new TargetDrive { Id = @"\\.\PhysicalDrive5", Model = "SD", Size = 31_000_000_000, Bus = DriveBus.SdCard, IsRemovable = true, IsReadOnly = true };
        Assert.Contains("laufende System", AccessGuard.WhyNotWritable(system));
        Assert.Contains("interne Festplatte", AccessGuard.WhyNotWritable(internalDisk));
        Assert.Contains("interne Festplatte", AccessGuard.WhyNotReadable(internalDisk));
        Assert.Null(AccessGuard.WhyNotWritable(external));
        Assert.Contains("schreibgeschützt", AccessGuard.WhyNotWritable(locked));

        // the list never offers system or internal disks, external ones only when wanted
        Assert.Empty(DriveService.Filter([system, internalDisk, external], showExternalDisks: false));
        Assert.Equal([external], DriveService.Filter([system, internalDisk, external], showExternalDisks: true));

        // policies
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableExternalDisks");
        Assert.Contains("DisableExternalDisks", AccessGuard.WhyNotWritable(external));
        Assert.Empty(DriveService.Filter([external], showExternalDisks: true));
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableWriting");
        Assert.Contains("DisableWriting", AccessGuard.WhyNotWritable(external));
        Assert.Throws<BusinessException>(() => FlashService.PrepareFormat(new FormatRequest(external.Id, FormatFileSystem.Fat32, PartitionScheme.Mbr, "X")));
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableBackups");
        Assert.Contains("DisableBackups", AccessGuard.WhyNotReadable(external));
    }

    [Fact]
    public void The_worker_checks_the_drive_again_before_it_starts()
    {
        var stick = new TargetDrive { Id = @"\\.\PhysicalDrive7", Model = "SanDisk", Size = 30_752_636_928, Bus = DriveBus.Usb, IsRemovable = true };
        var job = new FlashJob { Kind = JobKind.Write, DriveId = stick.Id, DriveSize = stick.Size };
        AccessGuard.EnsureJobAllowed(job, [stick]);
        Assert.Contains("nicht mehr da", Assert.Throws<BusinessException>(() => AccessGuard.EnsureJobAllowed(job, [])).Message);
        Assert.Contains("geändert", Assert.Throws<BusinessException>(() => AccessGuard.EnsureJobAllowed(job, [stick with { Size = 64_000_000_000 }])).Message);
        Assert.Throws<BusinessException>(() => AccessGuard.EnsureJobAllowed(job, [stick with { IsSystem = true }]));
    }

    [Fact]
    public void The_options_are_checked_at_their_field()
    {
        var stick = _data.AddDrive("stick", 600 * MiB);
        var tiny = _data.AddDrive("tiny", 8 * MiB);
        var windows = SampleData.PathOf(SampleData.WindowsIso);
        var linux = SampleData.PathOf(SampleData.LinuxIso);
        var pi = SampleData.PathOf(SampleData.PiImage);
        BusinessException Refused(WriteRequest request) => Assert.Throws<BusinessException>(() => FlashService.PrepareWrite(request));

        Assert.Equal("Drive", Refused(new WriteRequest { ImagePath = linux }).Field);
        Assert.Equal("Drive", Refused(new WriteRequest { DriveId = tiny.Id, ImagePath = pi, Mode = WriteMode.Raw }).Field);
        Assert.Equal("Mode", Refused(new WriteRequest { DriveId = stick.Id, ImagePath = windows, Mode = WriteMode.Raw }).Field);
        Assert.Equal("Windows", Refused(new WriteRequest { DriveId = stick.Id, ImagePath = linux, Mode = WriteMode.Raw, Windows = new WindowsSetupOptions { DisableBitLocker = true } }).Field);
        Assert.Equal("LocalAccountName", Refused(new WriteRequest { DriveId = stick.Id, ImagePath = windows, Mode = WriteMode.Files, Windows = new WindowsSetupOptions { LocalAccountName = "Anna/Admin" } }).Field);
        Assert.Equal("RaspberryPi", Refused(new WriteRequest { DriveId = stick.Id, ImagePath = linux, Mode = WriteMode.Raw, RaspberryPi = new RaspberryPiOptions { IsEnabled = true } }).Field);
        Assert.Equal("HostName", Refused(new WriteRequest { DriveId = stick.Id, ImagePath = pi, RaspberryPi = new RaspberryPiOptions { IsEnabled = true, HostName = "mein pi" } }).Field);
        Assert.Equal("PiUserName", Refused(new WriteRequest { DriveId = stick.Id, ImagePath = pi, RaspberryPi = new RaspberryPiOptions { IsEnabled = true, UserName = "root", Password = "x" } }).Field);
        Assert.Equal("PiPassword", Refused(new WriteRequest { DriveId = stick.Id, ImagePath = pi, RaspberryPi = new RaspberryPiOptions { IsEnabled = true, UserName = "anna" } }).Field);
        Assert.Equal("WifiPassword", Refused(new WriteRequest { DriveId = stick.Id, ImagePath = pi, RaspberryPi = new RaspberryPiOptions { IsEnabled = true, WifiName = "Zuhause", WifiPassword = "kurz" } }).Field);
        Assert.Equal("SshPublicKeys", Refused(new WriteRequest { DriveId = stick.Id, ImagePath = pi, RaspberryPi = new RaspberryPiOptions { IsEnabled = true, EnableSsh = true, SshPublicKeys = "kein schlüssel" } }).Field);
        Assert.Equal("Files", Refused(new WriteRequest { DriveId = stick.Id, ImagePath = linux, Mode = WriteMode.Raw, Files = [new InjectedFile { TargetPath = "a.txt", ContentBase64 = "YQ==" }] }).Field);
        Assert.Equal("Files", Refused(new WriteRequest { DriveId = stick.Id, ImagePath = linux, Mode = WriteMode.Files, Files = [new InjectedFile { TargetPath = "../a.txt", ContentBase64 = "YQ==" }] }).Field);

        // the same Linux ISO takes own files in the ISO mode
        Assert.Single(FlashService.PrepareWrite(new WriteRequest { DriveId = stick.Id, ImagePath = linux, Mode = WriteMode.Files, Files = [new InjectedFile { TargetPath = "a.txt", ContentBase64 = "YQ==" }] }).Files);
    }

    // ---- Profiles and history ------------------------------------------------------------------------------------------

    [Fact]
    public void Profiles_keep_passwords_and_paths_of_this_computer_apart_from_their_record()
    {
        var input = new ProfileInput
        {
            Name = "Pi im Büro",
            ImagePath = SampleData.PathOf(SampleData.PiImage),
            RaspberryPi = new RaspberryPiOptions { IsEnabled = true, UserName = "anna", Password = "geheim", WifiName = "Büro", WifiPassword = "wlanpasswort", WifiCountry = "DE" },
        };
        var profile = ProfileService.Create(input);
        Assert.Equal("geheim", profile.RaspberryPi.Password);
        Assert.Equal(SampleData.PathOf(SampleData.PiImage), profile.ImagePath);
        Assert.Equal(SampleData.PiImage, profile.ImageName);
        Assert.Equal(ImageFlavor.RaspberryPi, profile.Flavor);
        var stored = FlashStore.ReadData(EntityKind.Profile, profile.Id)!;
        Assert.DoesNotContain("geheim", stored);
        Assert.DoesNotContain("wlanpasswort", stored);
        Assert.DoesNotContain(_data.Folder.Replace("\\", "\\\\", StringComparison.Ordinal), stored);

        Assert.Equal("ProfileName", Assert.Throws<BusinessException>(() => ProfileService.Create(input with { Name = " pi im büro " })).Field);
        Assert.Equal("ProfileName", Assert.Throws<BusinessException>(() => ProfileService.Create(input with { Name = "" })).Field);
        Assert.Equal("ImageUrl", Assert.Throws<BusinessException>(() => ProfileService.Create(input with { Name = "x", ImageUrl = "ftp://x" })).Field);
        var big = new InjectedFile { TargetPath = "big.bin", ContentBase64 = Convert.ToBase64String(new byte[ProfileService.MaxEmbeddedTotal + 10]) };
        Assert.Equal("Files", Assert.Throws<BusinessException>(() => ProfileService.Create(input with { Name = "y", EmbeddedFiles = [big] })).Field);

        var copy = ProfileService.Duplicate(profile.Id);
        Assert.Equal("Pi im Büro (Kopie)", copy.Name);
        Assert.Equal("geheim", copy.RaspberryPi.Password);
        ProfileService.Delete(profile.Id);
        Assert.Null(ProfileService.Get(profile.Id));
        Assert.Null(SecretService.Read(ProfileService.SecretKey(profile.Id, "pi-password")));
        Assert.NotNull(ProfileService.Get(copy.Id));
    }

    [Fact]
    public void A_small_file_is_carried_in_the_profile_a_large_one_stays_a_path()
    {
        var small = Path.Combine(_data.Folder, "wpa.conf");
        File.WriteAllText(small, "network={}");
        var large = Path.Combine(_data.Folder, "driver.cab");
        File.WriteAllBytes(large, new byte[ProfileService.MaxEmbeddedFileSize + 1]);
        var carried = ProfileService.FileFor(small, "config");
        Assert.Equal("config/wpa.conf", carried.TargetPath);
        Assert.True(carried.IsEmbedded);
        var local = ProfileService.FileFor(large, "");
        Assert.Equal("driver.cab", local.TargetPath);
        Assert.False(local.IsEmbedded);
        Assert.Equal(large, local.SourcePath);
    }

    [Fact]
    public void A_backup_made_elsewhere_can_be_added_and_removed_with_its_file()
    {
        var path = Path.Combine(_data.Folder, "alt.img.gz");
        File.Copy(SampleData.PathOf(SampleData.PiImage), path);
        var entry = HistoryService.AddExistingBackup(path);
        Assert.True(entry.IsRestorableBackup);
        Assert.Contains(HistoryService.Backups(), backup => backup.Id == entry.Id);
        HistoryService.Delete(entry.Id, deleteFile: true);
        Assert.False(File.Exists(path));
        Assert.DoesNotContain(HistoryService.List(), backup => backup.Id == entry.Id);
    }

    // ---- The catalog ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_catalog_lists_systems_and_folders_but_not_the_imagers_own_actions()
    {
        CatalogService.FetchForTests = url => url == CatalogService.CatalogUrl
            ? """
              {"imager":{},"os_list":[
                {"name":"Raspberry Pi OS (64-bit)","description":"Port von Debian Bookworm","url":"https://downloads.raspberrypi.com/raspios_arm64/images/2024-11-19-raspios-bookworm-arm64.img.xz",
                 "extract_size":6006243328,"extract_sha256":"abc","image_download_size":1210000000,"release_date":"2024-11-19","devices":["pi5-64bit","pi4-64bit"],"init_format":"systemd"},
                {"name":"Raspberry Pi OS (other)","subitems_url":"https://downloads.raspberrypi.com/os_list_other.json"},
                {"name":"Misc utility images","subitems":[{"name":"Bootloader","url":"https://downloads.raspberrypi.com/boot.zip"}]},
                {"name":"Erase","url":"internal://format"},
                {"name":"Use custom","url":""}
              ]}
              """
            : """[{"name":"Raspberry Pi OS Lite (32-bit)","url":"https://downloads.raspberrypi.com/lite.img.xz","init_format":"systemd"}]""";
        var entries = await CatalogService.LoadAsync(CatalogSection.RaspberryPi);
        Assert.Equal(["Raspberry Pi OS (64-bit)", "Raspberry Pi OS (other)", "Misc utility images"], entries.Select(entry => entry.Name));
        var os = entries[0];
        Assert.Equal("2024-11-19-raspios-bookworm-arm64.img.xz", os.FileName);
        Assert.True(os.SupportsSetup);
        Assert.Equal(6006243328, os.ImageSize);
        Assert.True(entries[1].IsFolder);
        Assert.Equal("Raspberry Pi OS Lite (32-bit)", Assert.Single(await CatalogService.LoadFolderAsync(entries[1])).Name);
        Assert.Equal("Bootloader", Assert.Single(entries[2].Children).Name);

        // without network: the list of the last time
        CatalogService.FetchForTests = _ => throw new HttpRequestException("offline");
        Assert.Equal(3, (await CatalogService.LoadAsync(CatalogSection.RaspberryPi)).Count);
        await Assert.ThrowsAsync<BusinessException>(() => CatalogService.LoadFolderAsync(new CatalogEntry { Name = "Neu", ChildrenUrl = "https://downloads.raspberrypi.com/os_list_new.json" }));

        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableDownloads");
        foreach (var section in Enum.GetValues<CatalogSection>())
        {
            await Assert.ThrowsAsync<BusinessException>(() => CatalogService.LoadAsync(section));
        }
    }

    [Fact]
    public async Task Linux_comes_in_its_newest_releases_from_the_distributions_with_their_checksums()
    {
        CatalogService.FetchForTests = SampleCatalog.Fetch;
        var distributions = await CatalogService.LoadAsync(CatalogSection.Linux);
        Assert.Equal(["Ubuntu", "Debian", "Fedora", "Linux Mint"], distributions.Select(entry => entry.Name));
        Assert.All(distributions, distribution => Assert.True(distribution.IsFolder));
        async Task<IReadOnlyList<CatalogEntry>> Open(string name) => await CatalogService.LoadFolderAsync(distributions.Single(entry => entry.Name == name));

        // Ubuntu: the two newest releases still supported (25.10 is not), each in its newest point release
        var ubuntu = await Open("Ubuntu");
        Assert.Equal(
            ["Ubuntu 26.04.1 LTS Desktop", "Ubuntu 26.04.1 LTS Server", "Ubuntu 24.04.3 LTS Desktop", "Ubuntu 24.04.3 LTS Server"],
            ubuntu.Select(entry => entry.Name));
        Assert.Equal("https://releases.ubuntu.com/resolute/ubuntu-26.04.1-desktop-amd64.iso", ubuntu[0].Url);
        Assert.Equal("601e30fbf5d97759367c632e2c33630665039b7e2158fd068403da3ccf1bda1f", ubuntu[0].DownloadSha256);
        Assert.Equal(ubuntu[0].DownloadSha256, ubuntu[0].ImageSha256);
        Assert.Equal("x64", ubuntu[0].Architecture);
        Assert.StartsWith("Resolute Raccoon", ubuntu[0].Description);

        // Debian: netinst for PCs and Arm, the live systems with their desktops (not Edu, Mac, Junior or the lists beside the images)
        var debian = await Open("Debian");
        Assert.Equal(
            ["Debian 13.8 Netinstall", "Debian 13.8 Netinstall", "Debian 13.8 Live mit GNOME", "Debian 13.8 Live mit KDE Plasma", "Debian 13.8 Live mit Xfce", "Debian 13.8 Live mit Cinnamon"],
            debian.Select(entry => entry.Name));
        Assert.Equal(["x64", "Arm64"], debian.Take(2).Select(entry => entry.Architecture));
        Assert.Equal("https://cdimage.debian.org/debian-cd/current/arm64/iso-cd/debian-13.8.0-arm64-netinst.iso", debian[1].Url);
        Assert.Equal("https://cdimage.debian.org/debian-cd/current-live/amd64/iso-hybrid/debian-live-13.8.0-amd64-gnome.iso", debian[2].Url);

        // Fedora: the newest release (not the beta), with its sizes
        var fedora = await Open("Fedora");
        Assert.Equal(
            ["Fedora 45 Workstation", "Fedora 45 Workstation", "Fedora 45 KDE Plasma Desktop", "Fedora 45 KDE Plasma Desktop", "Fedora 45 Server", "Fedora 45 Server"],
            fedora.Select(entry => entry.Name));
        Assert.Equal(["x64", "Arm64", "x64", "Arm64", "x64", "Arm64"], fedora.Select(entry => entry.Architecture));
        Assert.Equal(2925092864, fedora[0].DownloadSize);
        Assert.EndsWith("Fedora-Server-dvd-x86_64-45-1.4.iso", fedora[4].Url);

        // Linux Mint: the newest release folder of the mirror (22.3 after 22.2 and 22), without the edge image
        Assert.Equal("22.3", LinuxCatalog.NewestLinuxMint(SampleCatalog.LinuxMintListing));
        var mint = await Open("Linux Mint");
        Assert.Equal(["Linux Mint 22.3 Cinnamon", "Linux Mint 22.3 MATE", "Linux Mint 22.3 Xfce"], mint.Select(entry => entry.Name));
        Assert.Equal("https://mirrors.edge.kernel.org/linuxmint/stable/22.3/linuxmint-22.3-cinnamon-64bit.iso", mint[0].Url);

        Assert.All([.. ubuntu, .. debian, .. fedora, .. mint], entry =>
        {
            Assert.False(entry.IsFolder);
            Assert.Matches("^[0-9a-f]{64}$", entry.DownloadSha256);
            Assert.EndsWith(".iso", entry.FileName);
        });

        // without network: the copy of the last time – and a source never reached says so
        CatalogService.FetchForTests = _ => throw new HttpRequestException("offline");
        Assert.Equal(4, (await Open("Ubuntu")).Count);
        Directory.Delete(Path.Combine(AppPaths.DataDirectory, "catalog"), recursive: true);
        var error = await Assert.ThrowsAsync<BusinessException>(() => Open("Fedora"));
        Assert.Equal("Fedora ist nicht erreichbar – ist der Computer online?", error.Message);
    }

    [Fact]
    public void Versions_are_ordered_by_their_numbers()
    {
        var order = LinuxCatalog.VersionOrder.Instance;
        Assert.True(order.Compare("26.04.1", "26.04") > 0);
        Assert.True(order.Compare("22.10", "22.3") > 0);
        Assert.True(order.Compare("22", "21.3") > 0);
        Assert.Equal(0, order.Compare("22", "22.0"));
    }

    [Fact]
    public async Task Windows_comes_from_the_pages_of_Microsoft_and_is_taken_from_the_download_folder_of_the_browser()
    {
        var entries = CatalogService.WindowsEntries(new System.Globalization.CultureInfo("de-DE"));
        Assert.Equal(["Windows 11", "Windows 11 für Arm", "Windows 10"], entries.Select(entry => entry.Name));
        Assert.All(entries, entry => Assert.True(entry.IsBrowserDownload));
        Assert.Equal("https://www.microsoft.com/de-de/software-download/windows11", entries[0].PageUrl);
        Assert.Equal("https://www.microsoft.com/de-de/software-download/windows11arm64", entries[1].PageUrl);
        Assert.Equal("https://www.microsoft.com/en-us/software-download/windows11", CatalogService.WindowsEntries(System.Globalization.CultureInfo.InvariantCulture)[0].PageUrl);
        var windows11 = entries[0];

        var downloads = Path.Combine(_data.Folder, "Downloads");
        Directory.CreateDirectory(downloads);
        CatalogService.BrowserFoldersForTests = [downloads];
        CatalogService.BrowserPollInterval = TimeSpan.FromMilliseconds(40);

        // an ISO from before, the Arm one and a download Firefox has not finished (the empty file beside its .part) do not count
        var old = Path.Combine(downloads, "Win11_24H2_German_x64.iso");
        File.WriteAllBytes(old, new byte[100]);
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-3));
        File.WriteAllBytes(Path.Combine(downloads, "Win11_26H2_German_Arm64.iso"), new byte[100]);
        var target = Path.Combine(downloads, "Win11_26H2_German_x64.iso");
        File.WriteAllBytes(target, []);
        File.WriteAllBytes(target + ".part", new byte[50]);

        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var waiting = CatalogService.WaitForBrowserDownloadAsync(windows11, DateTime.UtcNow, cancel.Token);
        await Task.Delay(300);
        Assert.False(waiting.IsCompleted);

        // Firefox has finished: the file is there, its .part gone
        File.WriteAllBytes(target, new byte[4096]);
        File.Delete(target + ".part");
        Assert.Equal(target, await waiting);

        // Chrome / Edge: the name beside a .crdownload is not taken, nor a second "(1)" before it is done
        var second = Path.Combine(downloads, "Win11_26H2_German_x64 (1).iso");
        File.WriteAllBytes(second, new byte[10]);
        File.WriteAllBytes(second + ".crdownload", new byte[10]);
        File.SetLastWriteTimeUtc(target, DateTime.UtcNow.AddDays(-1));
        var again = CatalogService.WaitForBrowserDownloadAsync(windows11, DateTime.UtcNow, cancel.Token);
        await Task.Delay(300);
        Assert.False(again.IsCompleted);
        File.Delete(second + ".crdownload");
        Assert.Equal(second, await again);

        await Assert.ThrowsAsync<BusinessException>(() => CatalogService.WaitForBrowserDownloadAsync(new CatalogEntry { Name = "x", Url = "https://example.com/x.iso" }, DateTime.UtcNow, cancel.Token));
    }

    [Fact]
    public async Task A_download_is_checked_against_its_checksum_and_an_intact_one_is_taken_again()
    {
        var content = Encoding.ASCII.GetBytes(new string('u', 300_000));
        var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content));
        var downloads = 0;
        CatalogService.DownloadForTests = _ =>
        {
            downloads++;
            return (new MemoryStream(content), content.Length);
        };
        SettingsService.Update(settings => settings with { DownloadFolder = Path.Combine(_data.Folder, "Downloads") });
        var progress = new Progress<(long Done, long Total)>(_ => { });

        var entry = new CatalogEntry { Name = "Ubuntu", Url = "https://releases.ubuntu.com/resolute/ubuntu-26.04.1-desktop-amd64.iso", DownloadSha256 = sha };
        var path = await CatalogService.DownloadAsync(entry, progress, CancellationToken.None);
        Assert.Equal(content, File.ReadAllBytes(path));
        Assert.Equal("ubuntu-26.04.1-desktop-amd64.iso", Path.GetFileName(path));

        // the same file again: its length and checksum are right, it stays
        Assert.Equal(path, await CatalogService.DownloadAsync(entry, progress, CancellationToken.None));
        Assert.Equal(2, downloads); // the second only asked for the length

        // a broken download: no file is left
        var broken = entry with { Url = "https://releases.ubuntu.com/resolute/ubuntu-26.04.1-live-server-amd64.iso", DownloadSha256 = new string('0', 64) };
        var error = await Assert.ThrowsAsync<BusinessException>(() => CatalogService.DownloadAsync(broken, progress, CancellationToken.None));
        Assert.Contains("Prüfsumme", error.Message);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*live-server*"));

        // only https
        await Assert.ThrowsAsync<BusinessException>(() => CatalogService.DownloadAsync(entry with { Url = "http://example.com/a.iso" }, progress, CancellationToken.None));
    }

    // ---- Parts ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_password_hash_and_the_wifi_key_follow_their_specifications()
    {
        // the test vector of Ulrich Drepper's SHA-crypt specification and the one of IEEE 802.11i
        Assert.Equal("$6$saltstring$svn8UoSVapNtMuq1ukKS4tPQd8iKwSMHWjl/O817G3uBnIFNjnQJuesI68u4OTLiBFdcbYEdFCoEOfaS35inz1", ShaCrypt.Hash("Hello world!", "saltstring"));
        Assert.Equal("f42c6fc52df0ebef9ebb4b90b38a5f902e83fe1b135a70e23aed762e9710a12e", ShaCrypt.WifiKey("IEEE", "password"));
        Assert.Matches(@"^\$6\$[./0-9A-Za-z]{16}\$[./0-9A-Za-z]{86}$", ShaCrypt.Hash("geheim"));
        Assert.NotEqual(ShaCrypt.Hash("geheim"), ShaCrypt.Hash("geheim"));
    }

    [Fact]
    public void The_answers_file_holds_only_what_was_chosen()
    {
        Assert.True(new WindowsSetupOptions().IsEmpty);
        var bypass = WindowsUnattend.Build(new WindowsSetupOptions { RemoveHardwareChecks = true });
        Assert.Contains("BypassTPMCheck", bypass);
        Assert.Contains("BypassSecureBootCheck", bypass);
        Assert.Contains("BypassRAMCheck", bypass);
        Assert.Contains("processorArchitecture=\"amd64\"", bypass);
        Assert.Contains("processorArchitecture=\"arm64\"", bypass);
        Assert.DoesNotContain("oobeSystem", bypass);
        Assert.DoesNotContain("BypassNRO", bypass);
        System.Xml.Linq.XDocument.Parse(bypass);

        var regional = WindowsUnattend.Build(WindowsUnattend.WithRegionalSettingsOfThisComputer(new WindowsSetupOptions { UseRegionalSettings = true, DisableDataCollection = true }));
        Assert.Contains("<ProtectYourPC>3</ProtectYourPC>", regional);
        Assert.Contains("<UILanguage>", regional);
        Assert.Contains("<TimeZone>", regional);

        // Windows To Go: the answers of an installed Windows have no windowsPE pass
        Assert.DoesNotContain("windowsPE", WindowsUnattend.Build(new WindowsSetupOptions { RemoveHardwareChecks = true, LocalAccountName = "Anna" }, forInstalledWindows: true));
    }

    [Fact]
    public void The_setup_style_follows_the_system_on_the_card()
    {
        Assert.Equal(PiSetupStyle.FirstRunScript, PiSystem.FromOsRelease("ID=debian\nVERSION_ID=\"12\"\nVERSION_CODENAME=bookworm\n").Style);
        Assert.Equal("/boot/firmware", PiSystem.FromOsRelease("ID=debian\nVERSION_ID=\"12\"\n").BootFolder);
        Assert.Equal("/boot", PiSystem.FromOsRelease("ID=raspbian\nVERSION_ID=\"11\"\nVERSION_CODENAME=bullseye\n").BootFolder);
        Assert.Equal(PiSetupStyle.CloudInit, PiSystem.FromOsRelease("ID=debian\nVERSION_ID=\"13\"\nVERSION_CODENAME=trixie\n").Style);
        Assert.Equal(PiSetupStyle.CloudInit, PiSystem.FromOsRelease("ID=ubuntu\nVERSION_ID=\"24.04\"\n").Style);
        Assert.Equal("console=tty1 root=x quiet systemd.run=/boot/firstrun.sh\n", RaspberryPiSetup.ExtendCmdline("console=tty1 root=x quiet systemd.run=/old.sh\r\n", " systemd.run=/boot/firstrun.sh"));
        Assert.Equal("'it'\"'\"'s'", RaspberryPiSetup.Quote("it's"));
    }

    [Fact]
    public void The_header_of_a_windows_image_names_its_editions()
    {
        var (editions, build) = WimInfo.Read(new MemoryStream(SampleData.Wim(["Windows 10 Pro"], 19045, 0)));
        Assert.Equal(19045, build);
        Assert.Equal("Windows 10 Pro", Assert.Single(editions).Name);
        Assert.Empty(WimInfo.Read(new MemoryStream(new byte[300])).Editions);
    }

    [Fact]
    public void The_block_cache_writes_whole_blocks_and_reads_back_what_it_wrote()
    {
        var buffer = new byte[16 * MiB];
        new Random(1).NextBytes(buffer);
        var device = new MemoryStream(buffer, 0, buffer.Length, writable: true, publiclyVisible: true);
        var original = device.ToArray();
        using (var cache = new BlockCacheStream(device, device.Length, isBlank: false, maxBlocks: 4))
        {
            // scattered small writes over more blocks than the cache holds
            for (var block = 0; block < 12; block++)
            {
                cache.Position = block * MiB + 100;
                cache.Write([1, 2, 3], 0, 3);
            }

            cache.Position = 5 * MiB + 99;
            var read = new byte[5];
            Assert.Equal(5, cache.Read(read, 0, 5));
            Assert.Equal([original[5 * MiB + 99], 1, 2, 3, original[5 * MiB + 103]], read);
        }

        var after = device.ToArray();
        Assert.Equal([1, 2, 3], after[(int)(11 * MiB + 100)..(int)(11 * MiB + 103)]);
        Assert.Equal(original[(int)(11 * MiB)..(int)(11 * MiB + 100)], after[(int)(11 * MiB)..(int)(11 * MiB + 100)]);

        // a blank disk: what was never written reads as zeros (the old content is not read first)
        using var blank = new BlockCacheStream(new MemoryStream(original.ToArray()), original.Length, isBlank: true);
        var zeros = new byte[16];
        Assert.Equal(16, blank.Read(zeros, 0, 16));
        Assert.All(zeros, value => Assert.Equal(0, value));
    }

    [Fact]
    public void A_job_goes_to_the_worker_and_its_reports_come_back_as_json()
    {
        var job = new FlashJob
        {
            Kind = JobKind.Write, DriveId = @"\\.\PhysicalDrive3", Mode = WriteMode.Files, Scheme = PartitionScheme.Mbr, Windows = new WindowsSetupOptions { RemoveHardwareChecks = true },
            RaspberryPi = new RaspberryPiJobSetup { HostName = "pi", PasswordHash = "$6$x$y" }, Files = [new InjectedFile { TargetPath = "a", SourcePath = "b" }],
        };
        var back = JsonSerializer.Deserialize<WorkerMessage>(JsonSerializer.Serialize(new WorkerMessage(WorkerMessage.StartJob, job), WorkerMessage.Json), WorkerMessage.Json)!;
        Assert.Equal(job.Id, back.Job!.Id);
        Assert.Equal(WriteMode.Files, back.Job.Mode);
        Assert.Equal("$6$x$y", back.Job.RaspberryPi!.PasswordHash);
        Assert.True(back.Job.Windows.RemoveHardwareChecks);
        var progress = JsonSerializer.Deserialize<WorkerMessage>(JsonSerializer.Serialize(new WorkerMessage(WorkerMessage.ProgressReport, Progress: new JobProgress(JobPhase.Writing, 50, 100, 10, "x")), WorkerMessage.Json), WorkerMessage.Json)!;
        Assert.Equal(0.5, progress.Progress!.Fraction);
        var result = JsonSerializer.Deserialize<WorkerMessage>(JsonSerializer.Serialize(new WorkerMessage(WorkerMessage.Done, Result: new JobResult { Success = true, Duration = TimeSpan.FromSeconds(3) }), WorkerMessage.Json), WorkerMessage.Json)!;
        Assert.Equal(TimeSpan.FromSeconds(3), result.Result!.Duration);
    }

    [Fact]
    public void A_mac_lists_its_sticks_and_cards_from_diskutil_and_marks_its_internal_disk()
    {
        MacDisks.DiskutilForTests = arguments => arguments switch
        {
            ["list", "-plist", "physical"] => Plist("""
                <key>AllDisksAndPartitions</key><array>
                  <dict><key>DeviceIdentifier</key><string>disk0</string><key>Size</key><integer>500277790720</integer><key>Content</key><string>GUID_partition_scheme</string>
                    <key>Partitions</key><array><dict><key>DeviceIdentifier</key><string>disk0s1</string><key>Content</key><string>EFI</string><key>Size</key><integer>524288000</integer></dict></array></dict>
                  <dict><key>DeviceIdentifier</key><string>disk4</string><key>Size</key><integer>31914983424</integer><key>Content</key><string>FDisk_partition_scheme</string>
                    <key>Partitions</key><array><dict><key>DeviceIdentifier</key><string>disk4s1</string><key>Content</key><string>Windows_FAT_32</string><key>VolumeName</key><string>SANDISK</string>
                    <key>MountPoint</key><string>/Volumes/SANDISK</string><key>Size</key><integer>31913934848</integer></dict></array></dict>
                </array>
                """),
            ["info", "-plist", "disk0"] => Plist("<key>Internal</key><true/><key>BusProtocol</key><string>Apple Fabric</string><key>MediaName</key><string>APPLE SSD</string><key>DeviceBlockSize</key><integer>4096</integer>"),
            ["info", "-plist", "disk4"] => Plist("<key>Internal</key><false/><key>RemovableMedia</key><true/><key>BusProtocol</key><string>USB</string><key>MediaName</key><string>SanDisk Ultra</string><key>DeviceBlockSize</key><integer>512</integer><key>TotalSize</key><integer>31914983424</integer><key>WritableMedia</key><true/>"),
            _ => null,
        };
        try
        {
            var drives = MacDisks.List();
            Assert.True(drives.Single(drive => drive.Id == "/dev/disk0").IsSystem);
            var stick = drives.Single(drive => drive.Id == "/dev/disk4");
            Assert.Equal(("SanDisk Ultra", DriveBus.Usb, true, PartitionStyle.Mbr), (stick.Model, stick.Bus, stick.IsRemovable, stick.Style));
            Assert.Equal("/Volumes/SANDISK", stick.MountPoints);
            Assert.Equal("SANDISK", stick.Labels);
            Assert.Equal([stick], DriveService.Filter(drives, showExternalDisks: true));
            Assert.Equal("/dev/rdisk4", MacDisks.RawDeviceOf(stick.Id));
        }
        finally
        {
            MacDisks.DiskutilForTests = null;
        }
    }

    [Fact]
    public void Only_devices_of_the_system_count_as_devices()
    {
        Assert.True(DiskTarget.IsDeviceId(@"\\.\PhysicalDrive3"));
        Assert.True(DiskTarget.IsDeviceId("/dev/disk4"));
        Assert.False(DiskTarget.IsDeviceId("/dev/disk4s1"));
        Assert.False(DiskTarget.IsDeviceId(@"C:\images\stick.img"));
        Assert.Equal("EFI/BOOT/BOOTX64.EFI", ImageInspector.CleanPath(@"\EFI\BOOT\BOOTX64.EFI;1"));
        Assert.Equal("BOOTMGR", ImageInspector.CleanPath("BOOTMGR."));
    }

    private static string Plist(string body) => $"""<?xml version="1.0" encoding="UTF-8"?><plist version="1.0"><dict>{body}</dict></plist>""";

    private static string Read(FatFileSystem fat, string path)
    {
        using var reader = new StreamReader(fat.OpenFile(path, FileMode.Open, FileAccess.Read));
        return reader.ReadToEnd();
    }

    /// <summary>Changes issue.txt in the boot partition of a packed Raspberry Pi image (another release date).</summary>
    private static void RewriteIssue(string gzImage, string issue)
    {
        var raw = new MemoryStream();
        using (var input = new GZipStream(File.OpenRead(gzImage), CompressionMode.Decompress))
        {
            input.CopyTo(raw);
        }

        var boot = PartitionReader.Read(raw).First(partition => partition.IsFatLike);
        using (var fat = new FatFileSystem(new SubStream(raw, boot.Start, boot.Length)))
        {
            using var stream = fat.OpenFile("issue.txt", FileMode.Create, FileAccess.ReadWrite);
            stream.Write(Encoding.ASCII.GetBytes(issue));
        }

        raw.Position = 0;
        using var output = new GZipStream(File.Create(gzImage), CompressionLevel.Fastest);
        raw.CopyTo(output);
    }
}
