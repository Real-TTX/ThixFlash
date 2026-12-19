using System.IO.Compression;
using System.Text;
using System.Text.Json;
using DiscUtils;
using DiscUtils.Fat;
using DiscUtils.Iso9660;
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

    [Theory]
    [InlineData(".cd-info", ".pve-cd-id.txt")]
    [InlineData("_CD_INFO", "_PVE_CD_.TXT")]
    public void A_proxmox_installer_is_only_written_byte_for_byte(string cdInfo, string cdId)
    {
        // Proxmox' initrd looks for the ISO as ISO 9660 on every whole disk: with the files on FAT32 it stops at "searching for block device"
        var path = Path.Combine(_data.Folder, $"proxmox-ve_9.3-1{cdInfo}.iso");
        var builder = new CDBuilder { UseJoliet = true, VolumeIdentifier = "PVE" };
        builder.AddFile(cdInfo, Encoding.ASCII.GetBytes("RELEASE='9.3'\nISORELEASE='1'\nISONAME='proxmox-ve'\nARCH='amd64'\nPRODUCT='pve'\nPRODUCTLONG='Proxmox VE'\n"));
        builder.AddFile(cdId, Encoding.ASCII.GetBytes("01a212ae-abac-7db3-9d92-09149ac34b46\n"));
        builder.AddFile(@"proxmox\packages\pve-manager.deb", new byte[4096]);
        builder.AddFile(@"boot\grub\grub.cfg", Encoding.ASCII.GetBytes("menuentry \"Install Proxmox VE (Graphical)\" {}"));
        builder.AddFile(@"EFI\BOOT\BOOTX64.EFI", new byte[8192]);
        builder.Build(path);

        var image = ImageService.Inspect(path);
        Assert.True(image.NeedsWholeIso);
        Assert.Equal(ImageFlavor.Linux, image.Flavor);
        Assert.Equal("Proxmox VE 9.3", image.Title);
        Assert.Equal([WriteMode.Raw], image.Modes);
        Assert.Contains("ganzen Laufwerk", ImageService.ModeHint(WriteMode.Raw, image));
        Assert.Throws<BusinessException>(() => FlashService.PrepareWrite(new WriteRequest { ImagePath = path, DriveId = _data.AddDrive("Stick", 64 * MiB).Id, Mode = WriteMode.Files }));
    }

    [Fact]
    public void A_packed_raspberry_pi_image_is_recognised_by_its_boot_partition()
    {
        var image = ImageService.Inspect(SampleData.PathOf(SampleData.PiImage));
        Assert.Equal(ImageKind.RawDisk, image.Kind);
        Assert.Equal(ImageCompression.Gzip, image.Compression);
        Assert.Equal(ImageFlavor.RaspberryPi, image.Flavor);
        Assert.Equal("Raspberry Pi OS (Bookworm, 64-bit)", image.Title);
        Assert.Equal(PiSetupFormat.Script, image.PiSetup);
        Assert.True(image.HasFatPartition);
        Assert.Null(image.ContentSize);
        Assert.Equal(96 * MiB, image.RequiredSize);
        Assert.Equal([WriteMode.Raw], image.Modes);
    }

    [Theory]
    [InlineData("2026-12-18-raspios-trixie-arm64-lite.img.gz", true, "Raspberry Pi OS Lite (Trixie, 64-bit)", PiSetupFormat.CloudInitPi)]
    [InlineData("2026-12-18-raspios-bookworm-armhf.img.gz", false, "Raspberry Pi OS (Bookworm, 32-bit)", PiSetupFormat.Script)]
    public void The_boot_partition_of_a_real_raspberry_pi_os_is_larger_than_what_is_unpacked_to_look_at_it(string name, bool hasCloudInit, string title, PiSetupFormat setup)
    {
        // 512 MB as in the images of raspberrypi.com: ThixFlash unpacks 72 MB, took the image for some Linux and kept the setup out of sight
        var path = Path.Combine(_data.Folder, name);
        SampleData.CreatePiImage(path, 600 * MiB, 512 * MiB, hasCloudInit);
        var image = ImageService.Inspect(path);
        Assert.Equal(ImageFlavor.RaspberryPi, image.Flavor);
        Assert.Equal(title, image.Title);
        Assert.Equal(setup, image.PiSetup);
        Assert.Equal(600 * MiB, image.RequiredSize);

        // the catalog knows better than the files; a word ThixFlash does not know changes nothing
        Assert.Equal(PiSetupFormat.None, ImageService.WithCatalogFormat(image, "none").PiSetup);
        Assert.Equal(setup, ImageService.WithCatalogFormat(image, "").PiSetup);
        Assert.Equal(setup, ImageService.WithCatalogFormat(image, "something-new").PiSetup);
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
    public void After_a_test_the_settings_never_go_to_the_persons_data_folder()
    {
        // the write page remembers an image once its inspection ends – that may be after its test
        new TestData().Dispose();
        var persons = OperatingSystem.IsMacOS()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "ThixFlash")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ThixFlash");
        Assert.Equal(TestSandbox.Outside, AppPaths.DataDirectory);
        Assert.NotEqual(Path.GetFullPath(persons), Path.GetFullPath(AppPaths.SettingsFile[..^"settings.json".Length].TrimEnd('\\', '/')));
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
        Assert.Contains("NEW_HOSTNAME='wohnzimmer'", script);
        Assert.Contains($"'{job.RaspberryPi.PasswordHash}'", script);
        Assert.Contains("set_wlan 'Zuhause'", script);
        Assert.Contains("\nrm -f /boot/firstrun.sh\nsed -i 's| systemd.run.*||g' /boot/cmdline.txt\nexit 0\n", script); // the words imager_fixup looks for
        Assert.DoesNotContain("geheim123", script);
        var cmdline = Read(fat, "cmdline.txt");
        Assert.EndsWith(" cfg80211.ieee80211_regdom=DE systemd.run=/boot/firstrun.sh systemd.run_success_action=reboot systemd.unit=kernel-command-line.target\n", cmdline);
        Assert.Single(cmdline.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal("hallo", Read(fat, @"thixflash\hello.txt"));
        Assert.Single(HistoryService.List(), entry => entry.Kind == JobKind.Write && entry.Success && entry.Sha256 == result.Sha256);
    }

    [Fact]
    public async Task A_newer_raspberry_pi_os_gets_its_setup_through_cloud_init()
    {
        var image = Path.Combine(_data.Folder, "2025-12-04-raspios-trixie-arm64.img.gz");
        SampleData.CreatePiImage(image, hasCloudInit: true);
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
        Assert.Contains("user:\n  name: \"anna\"", userData);
        Assert.Contains("  sudo: null\n", userData);
        Assert.Contains("systemctl enable --now ssh", userData);
        Assert.DoesNotContain("rpi:", userData);
        var network = Read(fat, "network-config");
        Assert.Contains("\"Zuhause\":", network);
        Assert.Contains($"password: \"{ShaCrypt.WifiKey("Zuhause", "wlanpasswort")}\"", network);
        Assert.False(fat.FileExists("firstrun.sh"));
        Assert.DoesNotContain("renderer", network);
        Assert.Contains("eth0:", network);

        // cloud-init knows the card by its instance: the same in meta-data and on the command line of the kernel
        var cmdline = Read(fat, "cmdline.txt");
        Assert.DoesNotContain("systemd.run", cmdline);
        var instance = Read(fat, "meta-data").Replace("instance-id: ", "").Trim();
        Assert.StartsWith("thixflash-", instance);
        Assert.EndsWith($" cfg80211.ieee80211_regdom=DE ds=nocloud;i={instance}\n", cmdline);
    }

    [Fact]
    public void The_raspberry_pi_setup_writes_every_choice_of_the_imager_in_the_format_of_the_system()
    {
        const string Key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIA anna@pc";
        var options = new RaspberryPiOptions
        {
            IsEnabled = true, HostName = "werkstatt", UserName = "anna", Password = "geheim123", PasswordlessSudo = true, EnableSsh = true, SshKeysOnly = true, SshPublicKeys = Key + "\r\n",
            WifiName = "Zu\"Hause", WifiPassword = "wlan\"pass\\wort", WifiSecurity = PiWifiSecurity.Wpa3Only, WifiHidden = true, WifiCountry = "at", ConnectToken = "rpuak_23456789ABCDEFGHJKLMNPQR",
            EnableI2c = true, EnableSpi = true, EnableOneWire = true, Serial = PiSerial.Hardware, EnableUsbGadget = true,
        };
        var trixie = RaspberryPiSetup.Build(RaspberryPiService.Prepare(options, PiSetupFormat.CloudInitPi)).Files;
        var userData = trixie["user-data"];
        Assert.Contains("rpi:\n  enable_usb_gadget: true\n  interfaces:\n    i2c: true\n    spi: true\n    onewire: true\n    serial:\n      console: false\n      hardware: true\n", userData);
        Assert.Contains($"  ssh_authorized_keys:\n    - \"{Key}\"\n  sudo: ALL=(ALL) NOPASSWD:ALL\nssh_pwauth: false\n", userData);
        Assert.Contains("rpuak_23456789ABCDEFGHJKLMNPQR", userData);
        Assert.DoesNotContain("avahi", userData);
        Assert.DoesNotContain("geheim123", userData);
        Assert.Contains("        \"Zu\\\"Hause\":\n          hidden: true\n          auth:\n            key-management: sae\n            password: \"wlan\\\"pass\\\\wort\"\n", trixie["network-config"]);

        // Ubuntu Server: no part of the Raspberry Pi's own, but avahi for name.local
        var ubuntu = RaspberryPiSetup.Build(RaspberryPiService.Prepare(options with { WifiSecurity = PiWifiSecurity.Open, WifiPassword = "" }, PiSetupFormat.CloudInit)).Files;
        Assert.DoesNotContain("rpi:", ubuntu["user-data"]);
        Assert.DoesNotContain("rpuak_", ubuntu["user-data"]);
        Assert.Contains("avahi-daemon", ubuntu["user-data"]);
        Assert.Contains("key-management: none", ubuntu["network-config"]);

        // Bookworm: the keys before the user (its home moves along), the interfaces with raspi-config, no gadget and no Connect
        var script = RaspberryPiSetup.Build(RaspberryPiService.Prepare(options, PiSetupFormat.Script)).Files["firstrun.sh"];
        Assert.True(script.IndexOf($"enable_ssh -k '{Key}'", StringComparison.Ordinal) is > 0 and var ssh && ssh < script.IndexOf("userconf", StringComparison.Ordinal));
        Assert.Contains("set_wlan -h -p 'Zu\"Hause' 'wlan\"pass\\wort' 'AT'", script);
        Assert.Contains("key-mgmt=sae", script);
        Assert.Contains("raspi-config nonint do_i2c 0\nraspi-config nonint do_spi 0\nraspi-config nonint do_onewire 0\nraspi-config nonint do_serial_cons 1\nraspi-config nonint do_serial_hw 0\n", script);
        Assert.DoesNotContain("rpuak_", script);
        Assert.DoesNotContain('\r', script);
    }

    [Fact]
    public void The_setup_of_the_last_card_is_offered_again_without_its_connect_key()
    {
        Assert.True(RaspberryPiService.Suggested().IsEnabled);
        Assert.Equal("", RaspberryPiService.Suggested().UserName);
        var options = RaspberryPiService.Suggested() with { HostName = "pi1", UserName = "anna", Password = "geheim123", WifiName = "Zuhause", WifiPassword = "wlanpasswort", ConnectToken = "rpuak_23456789ABCDEFGHJKLMNPQR" };
        RaspberryPiService.Remember(options);
        Assert.Equal(options with { ConnectToken = "" }, RaspberryPiService.Suggested());
        var settings = File.ReadAllText(AppPaths.SettingsFile);
        Assert.DoesNotContain("geheim123", settings);
        Assert.DoesNotContain("wlanpasswort", settings);
        Assert.DoesNotContain("rpuak_", settings);

        // another setting changed: the setup stays
        SettingsService.Update(current => current with { NotifyWhenDone = false });
        Assert.Equal("pi1", RaspberryPiService.Suggested().HostName);
        Assert.Contains("Europe/Berlin", RaspberryPiService.TimeZones);
        Assert.All(RaspberryPiService.KeyboardLayouts, layout => RaspberryPiService.Check(options with { KeyboardLayout = layout }, requirePasswords: true));
        Assert.All(RaspberryPiService.TimeZones, zone => RaspberryPiService.Check(options with { TimeZone = zone }, requirePasswords: true));
    }

    [Fact]
    public void Public_ssh_keys_come_from_a_file_and_a_private_one_is_refused()
    {
        const string Key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIA anna@pc";
        var folder = Directory.CreateDirectory(Path.Combine(_data.Folder, "ssh")).FullName;
        RaspberryPiService.KeyFolderForTests = folder;
        Assert.Equal("", RaspberryPiService.PublicKeysOfThisComputer());
        File.WriteAllText(Path.Combine(folder, "id_ed25519.pub"), Key + "\r\n");
        File.WriteAllText(Path.Combine(folder, "id_ed25519"), "-----BEGIN OPENSSH PRIVATE KEY-----\nabc\n");
        Assert.Equal(Key, RaspberryPiService.PublicKeysOfThisComputer());
        Assert.Equal(Key, RaspberryPiService.ReadPublicKeys(Path.Combine(folder, "id_ed25519.pub")));
        Assert.Contains("private", Assert.Throws<BusinessException>(() => RaspberryPiService.ReadPublicKeys(Path.Combine(folder, "id_ed25519"))).Message);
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
    public async Task An_unraid_stick_gets_the_files_on_fat32_named_unraid_with_server_name_and_address()
    {
        var image = ImageService.Inspect(SampleData.PathOf(SampleData.UnraidArchive));
        Assert.Equal(ImageFlavor.Unraid, image.Flavor);
        Assert.Equal(ImageKind.Archive, image.Kind);
        Assert.Equal("Unraid OS 7.4.1", image.Title);
        Assert.Equal([WriteMode.Files], image.Modes);

        var key = Path.Combine(_data.Folder, "Pro.key");
        File.WriteAllText(key, "licence");
        var stick = _data.AddDrive("unraid-stick", 300 * MiB);
        var job = FlashService.PrepareWrite(new WriteRequest
        {
            DriveId = stick.Id,
            ImagePath = SampleData.PathOf(SampleData.UnraidArchive),
            Mode = WriteMode.Files,
            Scheme = PartitionScheme.Gpt,
            VolumeLabel = "Mein Stick",
            BiosBoot = true,
            Verify = true,
            Unraid = new UnraidOptions { ServerName = " Speicher ", UseStaticAddress = true, IpAddress = "192.168.178.20", Netmask = "255.255.255.0", Gateway = "192.168.178.1", DnsServer = "192.168.178.1" },
            Files = [new InjectedFile { TargetPath = "config/Pro.key", SourcePath = key }],
        });

        // Unraid finds its stick by the name UNRAID; MBR as its USB Creator makes it; no boot sector of ThixFlash
        Assert.Equal(PartitionScheme.Mbr, job.Scheme);
        Assert.Equal("UNRAID", job.VolumeLabel);
        Assert.False(job.BiosBoot);
        Assert.Equal("Speicher", job.Unraid?.ServerName);
        var result = await FlashService.RunAsync(job);
        Assert.True(result.Success, result.Message);
        Assert.Contains("make_bootable", result.Message);

        using var disk = File.OpenRead(stick.Id);
        var partition = Assert.Single(PartitionReader.Read(disk));
        Assert.Equal("0x0C", partition.TypeText);
        Assert.Equal(1 * MiB, partition.Start);
        using var fat = new FatFileSystem(new SubStream(disk, partition.Start, partition.Length));
        Assert.Equal("UNRAID", fat.VolumeLabel.Trim());
        foreach (var file in new[] { "bzimage", "bzroot", "bzroot.sha256", "changes.txt", @"EFI\boot\bootx64.efi", @"syslinux\syslinux.cfg", "make_bootable.bat", @"config\go", @"config\plugins\dynamix\dynamix.cfg" })
        {
            Assert.True(fat.FileExists(file), file);
        }

        // the setup in the files of the release: changed lines in place, the rest as it was (CRLF stays CRLF)
        Assert.Equal("# Generated names\r\nNAME=\"Speicher\"\r\nCOMMENT=\"Media server\"\r\nWORKGROUP=\"WORKGROUP\"\r\n", Read(fat, @"config\ident.cfg"));
        var network = Read(fat, @"config\network.cfg");
        Assert.Contains("USE_DHCP=\"no\"\r\nIPADDR=\"192.168.178.20\"\r\nNETMASK=\"255.255.255.0\"\r\nGATEWAY=\"192.168.178.1\"\r\nBONDING=\"yes\"\r\n", network);
        Assert.EndsWith("BRIDGING=\"yes\"\r\nDNS_SERVER1=\"192.168.178.1\"\r\n", network);
        Assert.Equal("licence", Read(fat, @"config\Pro.key"));
    }

    [Fact]
    public async Task An_older_unraid_release_starts_on_uefi_and_a_broken_one_is_refused()
    {
        // "EFI-" (UEFI off in older releases) becomes "EFI"; without a setup the configuration stays as Unraid ships it
        var older = Path.Combine(_data.Folder, "unRAIDServer-6.12.15-x86_64.zip");
        SampleData.CreateUnraidArchive(older, olderEfiFolder: true);
        var stick = _data.AddDrive("older", 300 * MiB);
        var result = await FlashService.RunAsync(FlashService.PrepareWrite(new WriteRequest { DriveId = stick.Id, ImagePath = older, Mode = WriteMode.Files, Verify = true }));
        Assert.True(result.Success, result.Message);
        using (var disk = File.OpenRead(stick.Id))
        {
            var partition = Assert.Single(PartitionReader.Read(disk));
            using var fat = new FatFileSystem(new SubStream(disk, partition.Start, partition.Length));
            Assert.True(fat.FileExists(@"EFI\boot\bootx64.efi"));
            Assert.False(fat.DirectoryExists("EFI-"));
            Assert.Contains("NAME=\"Tower\"", Read(fat, @"config\ident.cfg"));
        }

        // bzroot does not match bzroot.sha256 of the release
        var broken = Path.Combine(_data.Folder, "unRAIDServer-7.4.1-broken.zip");
        SampleData.CreateUnraidArchive(broken, broken: true);
        var failed = await FlashService.RunAsync(FlashService.PrepareWrite(new WriteRequest { DriveId = stick.Id, ImagePath = broken, Mode = WriteMode.Files, Verify = true }));
        Assert.False(failed.Success);
        Assert.Contains("„bzroot“ stimmt nicht mit seiner Prüfsumme überein", failed.Message);

        // a configuration line Unraid has not yet is added at the end, with the line end of the file
        Assert.Equal("A=\"1\"\nB=\"2\"\n", UnraidSetup.SetKey("A=\"1\"", "B", "2"));
        Assert.Equal("A=\"x$1\"\r\n", UnraidSetup.SetKey("A=\"1\"\r\n", "A", "x$1"));
    }

    [Fact]
    public void The_unraid_setup_is_checked_at_its_field()
    {
        var stick = _data.AddDrive("stick", 300 * MiB);
        string? Field(UnraidOptions options, string? image = null) => Assert.Throws<BusinessException>(() => FlashService.PrepareWrite(new WriteRequest
        {
            DriveId = stick.Id, ImagePath = SampleData.PathOf(image ?? SampleData.UnraidArchive), Mode = image is null ? WriteMode.Files : WriteMode.Raw, Unraid = options,
        })).Field;
        var address = new UnraidOptions { UseStaticAddress = true, IpAddress = "192.168.1.10", Netmask = "255.255.255.0", Gateway = "192.168.1.1", DnsServer = "192.168.1.1" };

        Assert.Equal("ServerName", Field(new UnraidOptions { ServerName = "mein server" }));
        Assert.Equal("ServerName", Field(new UnraidOptions { ServerName = "ein-viel-zu-langer-name" }));
        Assert.Equal("ServerName", Field(new UnraidOptions { ServerName = "-tower" }));
        Assert.Equal("IpAddress", Field(address with { IpAddress = "192.168.1" }));
        Assert.Equal("Netmask", Field(address with { Netmask = "255.0.255.0" }));
        Assert.Equal("Gateway", Field(address with { Gateway = "10.0.0.1" }));
        Assert.Equal("DnsServer", Field(address with { DnsServer = "" }));
        Assert.Equal("Unraid", Field(new UnraidOptions { ServerName = "tower" }, SampleData.LinuxIso));

        // DHCP: the address fields do not count; a profile keeps the setup (nothing in it is secret)
        Assert.NotNull(FlashService.PrepareWrite(new WriteRequest { DriveId = stick.Id, ImagePath = SampleData.PathOf(SampleData.UnraidArchive), Mode = WriteMode.Files, Unraid = address with { UseStaticAddress = false, ServerName = "nas.01" } }));
        var profile = ProfileService.Create(new ProfileInput { Name = "Unraid", ImagePath = SampleData.PathOf(SampleData.UnraidArchive), Unraid = address with { ServerName = "Speicher" } });
        Assert.Equal("192.168.1.10", profile.Unraid.IpAddress);
        Assert.Equal(ImageFlavor.Unraid, profile.Flavor);
        Assert.Equal("ServerName", Assert.Throws<BusinessException>(() => ProfileService.Create(new ProfileInput { Name = "Falsch", Unraid = new UnraidOptions { ServerName = "a b" } })).Field);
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
        Assert.Equal("PiUserName", Refused(new WriteRequest { DriveId = stick.Id, ImagePath = pi, RaspberryPi = new RaspberryPiOptions { IsEnabled = true, EnableSsh = true } }).Field);
        Assert.Equal("ConnectToken", Refused(new WriteRequest { DriveId = stick.Id, ImagePath = pi, RaspberryPi = new RaspberryPiOptions { IsEnabled = true, ConnectToken = "abc" } }).Field);
        Assert.Equal("RaspberryPi", Refused(new WriteRequest { DriveId = stick.Id, ImagePath = pi, CatalogInitFormat = "none", RaspberryPi = new RaspberryPiOptions { IsEnabled = true } }).Field);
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

    // ---- Settings -----------------------------------------------------------------------------------------------------

    [Fact]
    public void The_window_place_and_mode_are_remembered_and_a_strange_mode_is_normal()
    {
        Assert.Equal((null, null, "Normal"), (SettingsService.Get().WindowX, SettingsService.Get().WindowY, SettingsService.Get().WindowMode));

        SettingsService.Remember(settings => settings with { WindowX = -1800, WindowY = 120, WindowMode = "Maximized" });
        Assert.Equal((-1800, 120, "Maximized"), (SettingsService.Get().WindowX, SettingsService.Get().WindowY, SettingsService.Get().WindowMode));

        SettingsService.Remember(settings => settings with { WindowMode = "Minimized" });
        Assert.Equal("Normal", SettingsService.Get().WindowMode);
    }

    // ---- The catalog ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_catalog_of_the_repository_has_its_tabs_folders_and_products_and_the_built_in_copy_stands_in()
    {
        CatalogService.FetchForTests = SampleCatalog.Fetch;
        var sections = await CatalogService.LoadSectionsAsync();
        Assert.Equal(["Windows", "Linux", "Server & NAS", "Werkzeuge", "Raspberry Pi"], sections.Select(section => section.Name));
        Assert.Equal(CatalogService.CatalogUrl, sections[^1].ImagerUrl);
        var linux = sections.Single(section => section.Id == "linux");
        Assert.Equal(["Ubuntu", "Debian", "Fedora", "Linux Mint", "Kali Linux", "Arch Linux", "Tails"], linux.Entries.Select(entry => entry.Name));
        Assert.Equal(["Ubuntu Desktop", "Ubuntu Server"], linux.Entries[0].Children.Select(entry => entry.Name));
        Assert.True(linux.Entries[0].IsFolder);
        Assert.True(linux.Entries[0].Children[0].IsProduct);
        Assert.Equal(2, linux.Entries[0].Children[0].VersionCount);

        // every product of the catalog has an id of its own and a source this ThixFlash reads
        IEnumerable<CatalogEntry> Products(IEnumerable<CatalogEntry> entries) => entries.SelectMany(entry => entry.IsFolder ? Products(entry.Children) : [entry]);
        var products = sections.SelectMany(section => Products(section.Entries)).ToList();
        Assert.Equal(products.Count, products.Select(product => product.Id).Distinct().Count());
        Assert.All(products, product => Assert.True(product.IsProduct || product.IsBrowserDownload, product.Name));
        Assert.Contains(products, product => product.Id == "proxmox-ve");
        Assert.Contains(products, product => product.Id == "truenas");
        Assert.Contains(products, product => product.Id == "shredos");

        // the built-in copy: without network and without a copy of the last time, with a catalog of a newer format, with a broken one
        var cache = Path.Combine(AppPaths.DataDirectory, "catalog");
        foreach (Func<string, string> fetch in new Func<string, string>[]
                 {
                     _ => throw new HttpRequestException("offline"),
                     _ => """{"format":2,"sections":[]}""",
                     _ => "{ not json",
                 })
        {
            if (Directory.Exists(cache))
            {
                Directory.Delete(cache, recursive: true);
            }

            CatalogService.FetchForTests = fetch;
            Assert.Equal(5, (await CatalogService.LoadSectionsAsync()).Count);
        }

        // a kind of source this ThixFlash does not know is left out, the rest stays
        var newer = CatalogFile.Parse("""
            {"format":1,"sections":[{"id":"x","name":"X","entries":[
              {"id":"a","name":"A","source":{"kind":"torrent","url":"https://example.com/a"}},
              {"id":"b","name":"B","source":{"kind":"text","url":"https://example.com/SHA256SUMS","pattern":"(?<file>b-(?<version>\\d+)\\.iso)"}}]}]}
            """, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal("B", Assert.Single(Assert.Single(newer).Entries).Name);

        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableDownloads");
        await Assert.ThrowsAsync<BusinessException>(() => CatalogService.LoadSectionsAsync());
        await Assert.ThrowsAsync<BusinessException>(() => CatalogService.VersionsAsync(products[3]));
    }

    [Fact]
    public async Task The_list_of_the_raspberry_pi_imager_has_systems_and_folders_but_not_its_own_actions()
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
        var pi = new CatalogSection { Id = "raspberrypi", Name = "Raspberry Pi", ImagerUrl = CatalogService.CatalogUrl };
        var entries = await CatalogService.LoadAsync(pi);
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
        Assert.Equal(3, (await CatalogService.LoadAsync(pi)).Count);
        await Assert.ThrowsAsync<BusinessException>(() => CatalogService.LoadFolderAsync(new CatalogEntry { Name = "Neu", ChildrenUrl = "https://downloads.raspberrypi.com/os_list_new.json" }));

        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableDownloads");
        await Assert.ThrowsAsync<BusinessException>(() => CatalogService.LoadAsync(pi));
    }

    [Fact]
    public async Task Text_sources_find_the_newest_versions_in_checksum_files_and_listings()
    {
        CatalogService.FetchForTests = SampleCatalog.Fetch;
        var products = await ProductsAsync();
        async Task<IReadOnlyList<CatalogEntry>> Versions(string id) => await CatalogService.VersionsAsync(products[id]);

        // Ubuntu: the releases still supported first (25.10 is not), the newest point release of each; named with LTS and the code name
        var ubuntu = await Versions("ubuntu-desktop");
        Assert.Equal(["26.04.1 LTS (Resolute Raccoon)", "24.04.3 LTS (Noble Numbat)"], ubuntu.Select(version => version.Version));
        Assert.Equal("https://releases.ubuntu.com/resolute/ubuntu-26.04.1-desktop-amd64.iso", ubuntu[0].Url);
        Assert.Equal(SampleCatalog.Sha(4), ubuntu[0].DownloadSha256);
        Assert.Equal(ubuntu[0].DownloadSha256, ubuntu[0].ImageSha256);
        Assert.Equal([true, false], ubuntu.Select(version => version.IsNewest));
        Assert.Equal("Ubuntu Desktop", ubuntu[0].Name);
        Assert.Equal("ubuntu-desktop", ubuntu[0].Id);
        Assert.Equal("https://releases.ubuntu.com/noble/ubuntu-24.04.3-live-server-amd64.iso", (await Versions("ubuntu-server"))[1].Url);

        // Linux Mint: the two newest release folders of the mirror (22.3 after 22.2 and 22), each with its checksums; no edge image
        var mint = await Versions("linuxmint-cinnamon");
        Assert.Equal(["22.3", "22.2"], mint.Select(version => version.Version));
        Assert.Equal("https://mirrors.edge.kernel.org/linuxmint/stable/22.2/linuxmint-22.2-cinnamon-64bit.iso", mint[1].Url);
        Assert.Equal(SampleCatalog.Sha(10), mint[0].DownloadSha256);

        // Proxmox: one SHA256SUMS for every product and version – PCs only (not arm64), the three newest
        var proxmox = await Versions("proxmox-ve");
        Assert.Equal(["9.3-1", "9.2-1", "9.1-1"], proxmox.Select(version => version.Version));
        Assert.Equal("https://enterprise.proxmox.com/iso/proxmox-ve_9.3-1.iso", proxmox[0].Url);
        Assert.Equal(["4.1-1", "4.0-1"], (await Versions("proxmox-backup-server")).Select(version => version.Version));

        // TrueNAS: the listing (no beta), the newest of each train, the checksum beside the file – read only before the download
        var truenas = await Versions("truenas");
        Assert.Equal(["25.10.8", "25.04.2.6", "24.10.2.4"], truenas.Select(version => version.Version));
        Assert.Equal("https://download.sys.truenas.net/TrueNAS-SCALE-Goldeye/25.10.8/TrueNAS-SCALE-25.10.8.iso", truenas[0].Url);
        Assert.Equal("", truenas[0].DownloadSha256);
        Assert.Equal(truenas[0].Url + ".sha256", truenas[0].ChecksumUrl);
        Assert.True(truenas[0].HasChecksum);

        // OPNsense: the releases, then the folder of each (26.1 holds 26.1.6) with its checksums in BSD style beside the image
        var opnsense = await Versions("opnsense");
        Assert.Equal(["26.7", "26.1.6"], opnsense.Select(version => version.Version));
        Assert.Equal("https://pkg.opnsense.org/releases/26.7/OPNsense-26.7-vga-amd64.img.bz2", opnsense[0].Url);
        Assert.Equal("https://pkg.opnsense.org/releases/26.1/OPNsense-26.1.6-checksums-amd64.sha256", opnsense[1].ChecksumUrl);
        Assert.Equal(SampleCatalog.Sha(42), ImageResolver.ChecksumFor(SampleCatalog.Fetch(opnsense[0].ChecksumUrl), opnsense[0].FileName));
        Assert.Equal("", opnsense[0].ImageSha256); // packed: the checksum is the one of the download only

        // a source that is not reachable says so; the one of the last time stands in
        CatalogService.FetchForTests = _ => throw new HttpRequestException("offline");
        Assert.Equal(3, (await Versions("proxmox-ve")).Count);
        var error = await Assert.ThrowsAsync<BusinessException>(() => Versions("kali-live"));
        Assert.Equal("Kali Linux Live ist nicht erreichbar – ist der Computer online?", error.Message);
    }

    [Fact]
    public async Task GitHub_and_json_sources_name_their_versions_with_checksum_and_size()
    {
        CatalogService.FetchForTests = SampleCatalog.Fetch;
        var products = await ProductsAsync();

        // ShredOS: the releases (no pre-release), the image for PCs (not i686, not the lite one), GitHub's SHA-256 and size
        var shredos = await CatalogService.VersionsAsync(products["shredos"]);
        Assert.Equal(["0.43.1", "0.42"], shredos.Select(version => version.Version));
        Assert.Equal("shredos-2025.11_32_x86-64_v0.43.1_20261010.img", shredos[0].FileName);
        Assert.Equal(SampleCatalog.Sha(52), shredos[0].DownloadSha256);
        Assert.Equal(SampleCatalog.Sha(52), shredos[0].ImageSha256);
        Assert.Equal(372612864, shredos[0].DownloadSize);

        // Fedora: releases.json – the live ISO (not the raw image, not the beta), the two newest releases
        var fedora = await CatalogService.VersionsAsync(products["fedora-workstation"]);
        Assert.Equal(["45", "44"], fedora.Select(version => version.Version));
        Assert.EndsWith("Fedora-Workstation-Live-45-1.4.x86_64.iso", fedora[0].Url);
        Assert.Equal(2925092864, fedora[0].DownloadSize);
        Assert.Equal("45", Assert.Single(await CatalogService.VersionsAsync(products["fedora-server"])).Version);

        // Tails: the items deep in latest.json, the version from the address of the image (not the ISO)
        var tails = Assert.Single(await CatalogService.VersionsAsync(products["tails"]));
        Assert.Equal("7.18", tails.Version);
        Assert.EndsWith("tails-amd64-7.18.img", tails.Url);
        Assert.Equal(SampleCatalog.Sha(70), tails.DownloadSha256);
        Assert.Equal(1904214016, tails.DownloadSize);

        // Unraid: the list of its USB Creator (the hash in the address is none of the zip); the SHA-256 comes from Unraid's update service,
        // read right before the download and only for the version it names – so only the newest is offered
        var unraid = Assert.Single(await CatalogService.VersionsAsync(products["unraid"]));
        Assert.Equal("7.4.1", unraid.Version);
        Assert.Equal("unRAIDServer-7.4.1-x86_64.zip", unraid.FileName);
        Assert.Equal(1261159679, unraid.DownloadSize);
        Assert.Equal("", unraid.DownloadSha256);
        Assert.True(unraid.HasChecksum);
        Assert.Equal("https://releases.unraid.net/os", unraid.ChecksumUrl);
        var service = SampleCatalog.Fetch(unraid.ChecksumUrl);
        Assert.Equal(SampleCatalog.Sha(83), ImageResolver.ChecksumFor(service, unraid.FileName, unraid.ChecksumPattern));
        Assert.Equal("", ImageResolver.ChecksumFor(service, unraid.FileName, unraid.ChecksumPattern.Replace(@"7\.4\.1", @"7\.4\.0", StringComparison.Ordinal)));
        Assert.Equal("", ImageResolver.ChecksumFor(service, unraid.FileName, "(?<sha256>[unclosed"));
    }

    [Fact]
    public void Checksum_files_of_every_style_are_read_and_versions_ordered_by_their_numbers()
    {
        var sha = SampleCatalog.Sha(1);
        var other = SampleCatalog.Sha(2);
        // GParted's CHECKSUMS.TXT: MD5, SHA1, SHA256 and SHA512 of the same files one after the other
        var gparted = $"""
            ### MD5SUMS:
            0123456789abcdef0123456789abcdef  gparted-live-1.8.1-6-amd64.iso
            ### SHA256SUMS:
            {other}  gparted-live-1.8.1-6-amd64.zip
            {sha}  gparted-live-1.8.1-6-amd64.iso
            ### SHA512SUMS:
            {sha}{other}  gparted-live-1.8.1-6-amd64.iso
            """;
        Assert.Equal(sha, ImageResolver.ChecksumFor(gparted, "gparted-live-1.8.1-6-amd64.iso"));
        // memtest.org: the folder before the name, the GRUB image beside it
        Assert.Equal(sha, ImageResolver.ChecksumFor($"{other}  v9.00/mt86plus_9.00_x86_64.grub.iso.zip\n{sha}  v9.00/mt86plus_9.00_x86_64.iso.zip", "mt86plus_9.00_x86_64.iso.zip"));
        // BSD style, binary mark, a file of one hash
        Assert.Equal(sha, ImageResolver.ChecksumFor($"SHA256 (OPNsense-26.7-vga-amd64.img.bz2) = {sha.ToUpperInvariant()}", "OPNsense-26.7-vga-amd64.img.bz2"));
        Assert.Equal(sha, ImageResolver.ChecksumFor($"{sha} *ubuntu.iso", "ubuntu.iso"));
        Assert.Equal(sha, ImageResolver.ChecksumFor(sha + "\n", "TrueNAS-SCALE-25.10.8.iso"));
        Assert.Equal("", ImageResolver.ChecksumFor($"{sha}  a.iso\n{other}  b.iso", "c.iso"));

        var order = ImageResolver.VersionOrder.Instance;
        Assert.True(order.Compare("26.04.1", "26.04") > 0);
        Assert.True(order.Compare("22.10", "22.3") > 0);
        Assert.True(order.Compare("22", "21.3") > 0);
        Assert.True(order.Compare("9.3-1", "9.2-1") > 0);
        Assert.True(order.Compare("25.10.0.1", "25.10.0") > 0);
        Assert.True(order.Compare("2026.12.01", "2026.11.01") > 0);
        Assert.Equal(0, order.Compare("22", "22.0"));
        Assert.Equal("https://x/noble/SHA256SUMS", ImageResolver.Fill("https://x/{dist}/SHA256SUMS", new Dictionary<string, string> { ["dist"] = "noble" }));
    }

    [Fact]
    public async Task Windows_comes_from_the_pages_of_Microsoft_and_is_taken_from_the_download_folder_of_the_browser()
    {
        var sections = CatalogFile.Parse(CatalogFile.Embedded(), new System.Globalization.CultureInfo("de-DE"));
        var entries = sections.Single(section => section.Id == "windows").Entries;
        Assert.Equal(
            ["Windows 11", "Windows 11 für Arm", "Windows 10", "Windows 11 Enterprise (Testversion)", "Windows Server 2025 (Testversion)", "Windows Server 2022 (Testversion)"],
            entries.Select(entry => entry.Name));
        Assert.All(entries, entry => Assert.True(entry.IsBrowserDownload));
        Assert.Equal("https://www.microsoft.com/de-de/software-download/windows11", entries[0].PageUrl);
        Assert.Equal("https://www.microsoft.com/de-de/software-download/windows11arm64", entries[1].PageUrl);
        Assert.Equal("https://www.microsoft.com/de-de/evalcenter/download-windows-server-2025", entries[4].PageUrl);
        Assert.Equal("https://www.microsoft.com/en-us/software-download/windows11",
            CatalogFile.Parse(CatalogFile.Embedded(), System.Globalization.CultureInfo.InvariantCulture)[0].Entries[0].PageUrl);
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

        // the Evaluation Center names its ISOs by build: Server 2025 is 26100, Server 2022 20348 – each entry takes only its own
        var server2025 = Path.Combine(downloads, "26100.32230.250703-1631.ge_release_svc_refresh_SERVER_EVAL_x64FRE_de-de.iso");
        File.WriteAllBytes(server2025, new byte[64]);
        Assert.Equal(server2025, await CatalogService.WaitForBrowserDownloadAsync(entries[4], DateTime.UtcNow, cancel.Token));
        var server2022 = CatalogService.WaitForBrowserDownloadAsync(entries[5], DateTime.UtcNow, cancel.Token);
        var enterprise = CatalogService.WaitForBrowserDownloadAsync(entries[3], DateTime.UtcNow, cancel.Token);
        await Task.Delay(300);
        Assert.False(server2022.IsCompleted);
        Assert.False(enterprise.IsCompleted);
        var client = Path.Combine(downloads, "26100.4349.250607-1500.ge_release_svc_refresh_CLIENTENTERPRISEEVAL_OEMRET_x64FRE_de-de.iso");
        File.WriteAllBytes(client, new byte[64]);
        Assert.Equal(client, await enterprise);
        Assert.False(server2022.IsCompleted);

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

        // the checksum apart from the version (TrueNAS): read before the download – right, wrong, or none to be read
        var truenas = new CatalogEntry
        {
            Name = "TrueNAS",
            Url = "https://download.sys.truenas.net/TrueNAS-SCALE-Goldeye/25.10.8/TrueNAS-SCALE-25.10.8.iso",
            ChecksumUrl = "https://download.sys.truenas.net/TrueNAS-SCALE-Goldeye/25.10.8/TrueNAS-SCALE-25.10.8.iso.sha256",
        };
        CatalogService.FetchForTests = _ => sha;
        Assert.EndsWith("TrueNAS-SCALE-25.10.8.iso", await CatalogService.DownloadAsync(truenas, progress, CancellationToken.None));
        CatalogService.FetchForTests = _ => SampleCatalog.Sha(9);
        var other = truenas with { Url = truenas.Url.Replace("25.10.8.iso", "25.10.8b.iso") };
        Assert.Contains("Prüfsumme", (await Assert.ThrowsAsync<BusinessException>(() => CatalogService.DownloadAsync(other, progress, CancellationToken.None))).Message);
        CatalogService.FetchForTests = _ => "no checksum here";
        var unread = await Assert.ThrowsAsync<BusinessException>(() => CatalogService.DownloadAsync(truenas with { Url = truenas.Url.Replace("25.10.8.iso", "25.10.8c.iso") }, progress, CancellationToken.None));
        Assert.Contains("ungeprüft", unread.Message);

        // only https
        await Assert.ThrowsAsync<BusinessException>(() => CatalogService.DownloadAsync(entry with { Url = "http://example.com/a.iso" }, progress, CancellationToken.None));
    }

    /// <summary>
    /// THIXFLASH_LIVE_CATALOG=1: every product of catalog/images.json against its real source – at least one version, https, a checksum (the one
    /// kept apart read too). Downloads no image. Without the variable the test passes at once.
    /// </summary>
    [Fact]
    public async Task Live_every_product_of_the_catalog_finds_its_versions_at_its_source()
    {
        if (Environment.GetEnvironmentVariable("THIXFLASH_LIVE_CATALOG") != "1")
        {
            return;
        }

        var sections = CatalogFile.Parse(CatalogFile.Embedded(), System.Globalization.CultureInfo.InvariantCulture);
        IEnumerable<CatalogEntry> Products(IEnumerable<CatalogEntry> entries) => entries.SelectMany(entry => entry.IsFolder ? Products(entry.Children) : [entry]);
        var failures = new List<string>();
        foreach (var product in sections.SelectMany(section => Products(section.Entries)).Where(product => product.IsProduct))
        {
            try
            {
                var versions = await CatalogService.VersionsAsync(product);
                var newest = versions[0];
                var checksum = newest.DownloadSha256;
                if (checksum.Length == 0 && newest.ChecksumUrl.Length > 0)
                {
                    using var http = new HttpClient();
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("ThixFlash-live-test");
                    checksum = ImageResolver.ChecksumFor(await http.GetStringAsync(newest.ChecksumUrl), newest.FileName);
                }

                Console.WriteLine($"{product.Id,-26} {string.Join(", ", versions.Select(version => version.Version))} | {newest.FileName} {newest.DownloadSize} {checksum[..Math.Min(12, checksum.Length)]}");
                if (checksum.Length != 64)
                {
                    failures.Add($"{product.Id}: no checksum for {newest.FileName}");
                }
            }
            catch (Exception exception) when (exception is BusinessException or HttpRequestException)
            {
                failures.Add($"{product.Id}: {exception.Message}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static async Task<Dictionary<string, CatalogEntry>> ProductsAsync()
    {
        var sections = await CatalogService.LoadSectionsAsync();
        IEnumerable<CatalogEntry> Products(IEnumerable<CatalogEntry> entries) => entries.SelectMany(entry => entry.IsFolder ? Products(entry.Children) : [entry]);
        return sections.SelectMany(section => Products(section.Entries)).Where(product => product.Id.Length > 0).ToDictionary(product => product.Id);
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
        Assert.Equal("console=tty1 root=x quiet systemd.run=/boot/firstrun.sh\n", RaspberryPiSetup.ExtendCmdline("console=tty1 root=x quiet systemd.run=/old.sh ds=nocloud;i=rpi-imager-1 cfg80211.ieee80211_regdom=GB\r\n", " systemd.run=/boot/firstrun.sh"));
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
}
