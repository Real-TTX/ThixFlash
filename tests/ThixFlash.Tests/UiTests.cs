using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using DiscUtils.Fat;
using DiscUtils.Streams;
using MatDesktop;
using ThixFlash.Core.Business;
using ThixFlash.Core.Imaging;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;
using ThixFlash.Controls;
using ThixFlash.Pages;

[assembly: AvaloniaTestApplication(typeof(ThixFlash.Tests.UiTestApp))]

namespace ThixFlash.Tests;

/// <summary>The real app (App.axaml, themes, pages) rendered headless with Skia: real pixels, no screen needed.</summary>
public static class UiTestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// The main window driven like a user would (an image chosen, the options that apply, writing onto an image file standing in for a stick, the
/// profiles, backups, drives, the sections and their keys) and screenshots of every page in light and dark (set THIXFLASH_SCREENSHOTS to a folder to
/// keep them; docs/images has the ones of the README, from the snapshot command).
/// </summary>
public sealed class UiTests
{
    private const long MiB = 1024 * 1024;

    private static readonly string? ShotFolder = Environment.GetEnvironmentVariable("THIXFLASH_SCREENSHOTS");

    [AvaloniaFact]
    public void The_write_page_shows_only_the_options_that_apply_to_the_image()
    {
        using var data = new TestData();
        SampleData.Create();
        data.AddDrive("SanDisk", 600 * MiB);
        var window = Open();
        var page = window.WritePage;
        Assert.False(page.OptionsCard.IsVisible);
        Assert.False(page.WriteButton.IsEnabled);
        Assert.Equal("SanDisk", Assert.IsType<TargetDrive>(page.DriveBox.SelectedItem).Model);
        Assert.Contains("gelöscht", page.DriveWarning);

        Wait(window, page.SetImageAsync(SampleData.PathOf(SampleData.WindowsIso)));
        Assert.True(page.OptionsCard.IsVisible);
        Assert.True(page.WindowsTab.IsVisible);
        Assert.False(page.RaspberryPiTab.IsVisible);
        Assert.True(page.FilesTab.IsVisible);
        Assert.True(page.WriteButton.IsEnabled);
        Save(window, "write-windows");

        Wait(window, page.SetImageAsync(SampleData.PathOf(SampleData.PiImage)));
        Assert.False(page.WindowsTab.IsVisible);
        Assert.True(page.RaspberryPiTab.IsVisible);

        // the setup is in front and turned on; what this system (firstrun.sh) cannot do is not offered
        Assert.Same(page.RaspberryPiTab, page.Tabs.SelectedItem);
        Settle(window);
        Assert.True(page.RaspberryPiEditor.EnabledCheck.IsChecked);
        Assert.True(IsShown(page.RaspberryPiEditor.HostBox));
        Assert.True(IsShown(page.SetUpPiButton));
        Assert.True(IsShown(page.RaspberryPiEditor.I2cCheck));
        Assert.False(IsShown(page.RaspberryPiEditor.ConnectBox));
        Assert.False(IsShown(page.RaspberryPiEditor.WifiPasswordBox));
        page.RaspberryPiEditor.WifiBox.Text = "Zuhause";
        Settle(window);
        Assert.True(IsShown(page.RaspberryPiEditor.WifiPasswordBox));
        page.RaspberryPiEditor.SecurityBox.SelectedIndex = 2;
        Settle(window);
        Assert.False(IsShown(page.RaspberryPiEditor.WifiPasswordBox));
        Assert.Equal(PiWifiSecurity.Open, page.ReadRequest().RaspberryPi.WifiSecurity);
        Wait(window, page.SetImageAsync(SampleData.PathOf(SampleData.PiImage), catalogInitFormat: "cloudinit-rpi"));
        Settle(window);
        Assert.True(IsShown(page.RaspberryPiEditor.ConnectBox));
        Wait(window, page.SetImageAsync(SampleData.PathOf(SampleData.PiImage), catalogInitFormat: "none"));
        Assert.True(page.RaspberryPiTab.IsVisible);
        Assert.False(page.ReadRequest().RaspberryPi.IsEnabled);
        Wait(window, page.SetImageAsync(SampleData.PathOf(SampleData.PiImage)));
        Assert.True(page.FilesTab.IsVisible);
        Assert.False(page.UnraidTab.IsVisible);
        Save(window, "write-pi");

        // Unraid: a tab of its own; MBR and the name UNRAID are fixed, so neither is asked
        Wait(window, page.SetImageAsync(SampleData.PathOf(SampleData.UnraidArchive)));
        Assert.True(page.UnraidTab.IsVisible);
        Assert.False(page.RaspberryPiTab.IsVisible);
        Assert.False(page.WindowsTab.IsVisible);
        Assert.True(page.FilesTab.IsVisible);
        Assert.False(IsShown(page.ModeBox));
        Assert.False(IsShown(page.SchemeBox));
        Assert.False(IsShown(page.LabelBox));
        Assert.True(IsShown(page.UnraidEditor.NameBox));
        page.UnraidEditor.NameBox.Text = "Speicher";
        page.UnraidEditor.StaticCheck.IsChecked = true;
        page.UnraidEditor.AddressBox.Text = "192.168.178.20";
        Assert.Equal(new UnraidOptions { ServerName = "Speicher", UseStaticAddress = true, IpAddress = "192.168.178.20" }, page.ReadRequest().Unraid);
        page.Tabs.SelectedItem = page.UnraidTab;
        Save(window, "write-unraid");
        page.Tabs.SelectedItem = page.GeneralTab;

        // a hybrid Linux ISO: byte for byte first (no own files), the ISO mode takes them
        Wait(window, page.SetImageAsync(SampleData.PathOf(SampleData.LinuxIso)));
        Assert.Equal(WriteMode.Raw, page.ReadRequest().Mode);
        Assert.False(page.FilesTab.IsVisible);
        Assert.False(page.UnraidTab.IsVisible);
        Assert.True(page.ReadRequest().Unraid.IsEmpty);
        page.ModeBox.SelectedIndex = 1;
        Settle(window);
        Assert.Equal(WriteMode.Files, page.ReadRequest().Mode);
        Assert.True(page.FilesTab.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Images_herunterladen_offers_the_tabs_of_the_catalog_with_versions_and_takes_windows_from_the_browser()
    {
        using var data = new TestData();
        SampleData.Create();
        data.AddDrive("SanDisk", 600 * MiB);
        CatalogService.FetchForTests = SampleCatalog.Fetch;
        string ChooseText(Dialogs.CatalogDialog dialog) => ((IconLabel)dialog.ChooseButton.Content!).Text;
        string[] VersionTexts(Dialogs.CatalogDialog dialog) => [.. dialog.VersionBox.Items.OfType<ComboBoxItem>().Select(item => (string)item.Content!)];

        var dialog = new Dialogs.CatalogDialog();
        dialog.Show();
        Wait(dialog, dialog.LoadAsync());
        Assert.Equal(["windows", "linux", "server", "tools", "raspberrypi"], dialog.SectionIds);
        Assert.Equal(["Windows 11", "Windows 11 für Arm", "Windows 10", "Windows 11 Enterprise (Testversion)", "Windows Server 2025 (Testversion)", "Windows Server 2022 (Testversion)"], dialog.ListOf("windows").Entries.Select(entry => entry.Name));
        Assert.Equal("Im Browser herunterladen", ChooseText(dialog));
        Assert.False(dialog.VersionRow.IsVisible);
        Save(dialog, "download-windows");

        // Linux: folders with products; a product shows its versions, the newest preselected
        Wait(dialog, dialog.LoadAsync("linux"));
        var linux = dialog.ListOf("linux");
        Assert.Same(linux, Assert.IsType<TabItem>(dialog.Tabs.SelectedItem).Content);
        Assert.Equal("Öffnen", ChooseText(dialog));
        Wait(dialog, dialog.OpenAsync(linux.Entries[0]));
        Assert.Equal("Ubuntu Desktop", linux.Entries[0].Name);
        Wait(dialog, dialog.Resolving);
        Assert.True(dialog.VersionRow.IsVisible);
        Assert.Equal(["Neueste: 26.04.1 LTS (Resolute Raccoon)", "24.04.3 LTS (Noble Numbat)"], VersionTexts(dialog));
        Assert.Equal("Herunterladen und wählen", ChooseText(dialog));
        Assert.True(dialog.ChooseButton.IsEnabled);
        Assert.EndsWith("ubuntu-26.04.1-desktop-amd64.iso", dialog.SelectedVersion?.Url);
        dialog.VersionBox.SelectedIndex = 1;
        Assert.EndsWith("ubuntu-24.04.3-desktop-amd64.iso", dialog.SelectedVersion?.Url);
        Save(dialog, "download-linux");
        linux.GoUp();
        Assert.Equal("Ubuntu", linux.Entries[0].Name);
        Assert.False(dialog.VersionRow.IsVisible);

        // Server & NAS: Proxmox VE with its three newest versions; a source that does not answer says so and nothing can be chosen
        Wait(dialog, dialog.LoadAsync("server"));
        Wait(dialog, dialog.Resolving);
        Assert.Equal(["Neueste: 9.3-1", "9.2-1", "9.1-1"], VersionTexts(dialog));
        dialog.ListOf("server").Select("OPNsense");
        Wait(dialog, dialog.Resolving);
        Assert.Equal(["Neueste: 26.7", "26.1.6"], VersionTexts(dialog));
        dialog.ListOf("server").Select("Home Assistant OS");
        Wait(dialog, dialog.Resolving);
        Assert.Empty(VersionTexts(dialog));
        Assert.False(dialog.ChooseButton.IsEnabled);

        Wait(dialog, dialog.LoadAsync("raspberrypi"));
        Assert.Equal(["Raspberry Pi OS (64-bit)", "Raspberry Pi OS (other)", "Other general-purpose OS"], dialog.ListOf("raspberrypi").Entries.Select(entry => entry.Name));
        dialog.Close();

        // Windows 11: Microsoft's page opens, the ISO the browser saves becomes the image
        var opened = new List<string>();
        Ui.OpenExternalForTests = opened.Add;
        var downloads = Path.Combine(data.Folder, "Downloads");
        Directory.CreateDirectory(downloads);
        CatalogService.BrowserFoldersForTests = [downloads];
        CatalogService.BrowserPollInterval = TimeSpan.FromMilliseconds(40);
        var window = Open();
        var page = window.WritePage;
        var windows11 = CatalogFile.Parse(CatalogFile.Embedded(), new System.Globalization.CultureInfo("de-DE"))[0].Entries[0];
        var taking = page.TakeFromCatalogAsync(windows11);
        Settle(window);
        Assert.Equal([windows11.PageUrl], opened);
        Assert.False(taking.IsCompleted);
        Assert.False(page.WriteButton.IsEnabled);
        Save(window, "write-waiting-for-browser");
        var iso = Path.Combine(downloads, "Win11_26H2_German_x64.iso");
        File.Copy(SampleData.PathOf(SampleData.WindowsIso), iso);
        File.SetLastWriteTimeUtc(iso, DateTime.UtcNow);
        Wait(window, taking);
        Assert.Equal(iso, page.Image?.Path);
        Assert.True(page.WindowsTab.IsVisible);
        Assert.True(page.WriteButton.IsEnabled);

        // an image chosen while waiting ends the waiting
        var again = page.TakeFromCatalogAsync(windows11);
        Settle(window);
        Wait(window, page.SetImageAsync(SampleData.PathOf(SampleData.LinuxIso)));
        Wait(window, again);
        Assert.Equal(SampleData.PathOf(SampleData.LinuxIso), page.Image?.Path);
        Assert.True(page.WriteButton.IsEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public void Writing_from_the_page_puts_the_raspberry_pi_image_and_its_setup_onto_the_stick()
    {
        using var data = new TestData();
        SampleData.Create();
        var card = data.AddDrive("Karte", 128 * MiB);
        var window = Open();
        var page = window.WritePage;
        Wait(window, page.SetImageAsync(SampleData.PathOf(SampleData.PiImage)));
        page.RaspberryPiEditor.Load(new RaspberryPiOptions { IsEnabled = true, HostName = "kueche", UserName = "anna", Password = "geheim123", EnableSsh = true });

        // an error shows at its field, on its tab
        page.RaspberryPiEditor.HostBox.Text = "mein pi";
        page.Tabs.SelectedIndex = 0;
        Wait(window, page.WriteAsync(confirmed: true));
        Assert.Same(page.RaspberryPiTab, page.Tabs.SelectedItem);
        Assert.Contains("Rechnername", FieldError(page, "HostName"));

        page.RaspberryPiEditor.HostBox.Text = "kueche";
        Wait(window, page.WriteAsync(confirmed: true));
        WaitUntil(window, () => page.Result.IsVisible);
        Assert.StartsWith("Fertig:", page.Result.Text);
        Assert.False(page.Job.IsVisible);
        using var disk = File.OpenRead(card.Id);
        var boot = PartitionReader.Read(disk).First(partition => partition.IsFatLike);
        using var fat = new FatFileSystem(new SubStream(disk, boot.Start, boot.Length));
        Assert.True(fat.FileExists("firstrun.sh"));
        window.Close();

        // the next card starts with the setup of this one
        var next = Open();
        Assert.Equal("kueche", next.WritePage.RaspberryPiEditor.HostBox.Text);
        Assert.Equal("geheim123", next.WritePage.RaspberryPiEditor.PasswordBox.Text);
        next.Close();
    }

    [AvaloniaFact]
    public void A_profile_is_made_from_the_page_and_fills_the_page_again()
    {
        using var data = new TestData();
        SampleData.Create();
        data.AddDrive("SanDisk", 600 * MiB);
        var window = Open();
        Wait(window, window.WritePage.SetImageAsync(SampleData.PathOf(SampleData.WindowsIso)));
        window.WritePage.WindowsEditor.HardwareCheck.IsChecked = true;
        window.WritePage.SaveProfileButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.IsType<ProfilesPage>(window.CurrentPage);
        var form = window.ProfilesPage.Form;
        Assert.Equal("Windows 11 – Installation", form.NameBox.Text);
        form.NameBox.Text = "";
        form.SaveButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.Contains("Namen", FieldError(form, "ProfileName"));
        form.NameBox.Text = "Mein Windows";
        form.SaveButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        var profile = Assert.Single(ProfileService.List(), candidate => candidate.Name == "Mein Windows");
        Assert.True(profile.Windows.RemoveHardwareChecks);
        Assert.Equal(WriteMode.Files, profile.Mode);
        Save(window, "profiles");

        // "Stick erstellen" of the list fills the write page
        window.ProfilesPage.Table.SelectedItem = window.ProfilesPage.Profiles.First(candidate => candidate.Id == profile.Id);
        window.ProfilesPage.UseButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        WaitUntil(window, () => window.WritePage.Image is { IsWindows: true });
        Assert.IsType<WritePage>(window.CurrentPage);
        Assert.True(window.WritePage.ReadRequest().Windows.RemoveHardwareChecks);
        Assert.Equal("Mein Windows", window.WritePage.ReadRequest().ProfileName);
        window.Close();
    }

    [AvaloniaFact]
    public void Every_page_renders_in_light_and_dark_and_the_keys_switch_the_sections()
    {
        using var data = new TestData();
        SampleData.Create();
        data.AddDrive("SanDisk", 600 * MiB);
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            var window = Open();
            Assert.IsType<WritePage>(window.CurrentPage);
            Assert.Equal("SanDisk · 600 MB", window.StatusLine);
            Save(window, $"write-{theme}");
            var pages = new (PhysicalKey Key, Type Page, string Name)[]
            {
                (PhysicalKey.Digit2, typeof(BackupsPage), "backups"),
                (PhysicalKey.Digit3, typeof(ProfilesPage), "profiles"),
                (PhysicalKey.Digit4, typeof(DrivesPage), "drives"),
                (PhysicalKey.Digit5, typeof(HistoryPage), "history"),
                (PhysicalKey.Comma, typeof(SettingsPage), "settings"),
                (PhysicalKey.Digit1, typeof(WritePage), "write-again"),
            };
            foreach (var (key, page, name) in pages)
            {
                window.KeyPressQwerty(key, CommandModifier);
                Settle(window, waitLonger: true);
                Assert.IsType(page, window.CurrentPage);
                Save(window, $"{name}-{theme}");
            }

            Assert.Equal(3, window.ProfilesPage.Table.Items.Count);
            Assert.Equal(3, window.HistoryPage.Table.Items.Count);
            Assert.Single(window.DrivesPage.Table.Items);
            window.KeyPressQwerty(PhysicalKey.B, CommandModifier);
            Settle(window);
            Assert.True(window.IsSidebarCollapsed);
            window.KeyPressQwerty(PhysicalKey.B, CommandModifier);
            window.Close();
        }

        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
    }

    [AvaloniaFact]
    public void The_drives_page_formats_a_stick_and_hides_external_disks_until_asked()
    {
        using var data = new TestData();
        var stick = data.AddDrive("Stick", 600 * MiB);
        data.Drives.Add(new TargetDrive { Id = @"\\.\PhysicalDrive9", Model = "Samsung T7", Size = 1_000_204_886_016, Bus = DriveBus.Usb, IsExternalDisk = true });
        DriveService.Refresh();
        var window = Open();
        window.ShowDrives();
        Settle(window);
        var page = window.DrivesPage;
        Assert.Single(page.Table.Items);
        page.ExternalCheck.IsChecked = true;
        Settle(window);
        Assert.Equal(2, page.Table.Items.Count);
        Assert.True(SettingsService.Get().ShowExternalDisks);

        page.ShowFormat(stick);
        Settle(window);
        page.Form.LabelBox.Text = "Daten";
        Wait(window, page.Form.StartAsync(confirmed: true));
        WaitUntil(window, () => page.Message.IsVisible);
        Assert.StartsWith("Formatiert: FAT32", page.Message.Text);
        Assert.Single(HistoryService.List(), entry => entry.Kind == JobKind.Format && entry.Success);
        window.Close();
    }

    [AvaloniaFact]
    public void A_backup_is_made_on_its_page_and_restored_through_the_write_page()
    {
        using var data = new TestData();
        SampleData.Create();
        var card = data.AddDrive("Karte", 128 * MiB);
        File.WriteAllBytes(card.Id, new byte[128 * MiB]);
        var window = Open();
        window.ShowBackups(newBackup: true, driveId: card.Id);
        Settle(window);
        var form = window.BackupsPage.Form;
        Assert.Equal(card.Id, Assert.IsType<TargetDrive>(form.DriveBox.SelectedItem).Id);
        form.FileBox.Text = Path.Combine(data.Folder, "karte.img.gz");
        Wait(window, form.StartAsync());
        WaitUntil(window, () => window.BackupsPage.Content is not BackupForm);
        Assert.Contains("Gesichert", window.BackupsPage.Message.Text);
        var backup = window.BackupsPage.Backups.First(entry => entry.ImagePath.EndsWith("karte.img.gz", StringComparison.Ordinal));
        window.BackupsPage.Table.SelectedItem = backup;
        window.BackupsPage.RestoreButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        WaitUntil(window, () => window.WritePage.Image is not null);
        Assert.IsType<WritePage>(window.CurrentPage);
        Assert.Equal(backup.ImagePath, window.WritePage.Image!.Path);
        window.Close();
    }

    [AvaloniaFact]
    public void The_snapshot_draws_every_window_in_light_and_dark_at_its_natural_size()
    {
        using var data = new TestData();
        var folder = Path.Combine(data.Folder, "snapshot");
        var report = Snapshot.Render(folder);

        // Every picture is written – only the setup assistant is left out where it does not exist (macOS).
        Assert.Equal(Snapshot.FileNames.Order(), report.Written.Concat(report.Skipped.Select(skipped => skipped.File)).Order());
        Assert.All(report.Skipped, skipped => Assert.StartsWith("setup-", skipped.File));
        if (OperatingSystem.IsWindows())
        {
            Assert.Empty(report.Skipped);
        }

        foreach (var name in report.Written)
        {
            Assert.True(new FileInfo(Path.Combine(folder, name)).Length > 0, name);
        }

        // 1x, the size the windows have on screen
        Assert.Equal((1180, 820), PictureSize(folder, "main-write-dark.png"));
        Assert.Contains("main-write-pi-light.png", report.Written);
        Assert.Equal((64, 64), PictureSize(folder, "tray-icon-windows.png"));

        // Clock, version and computer name run and read as before.
        Assert.Null(AppClock.Pinned);
        Assert.NotEqual(Snapshot.Version, AppInfo.Version);
    }

    [AvaloniaFact]
    public void The_word_mark_reads_ThixFlash_in_the_title_bar_on_About_and_in_the_setup()
    {
        // "Thix" and the name in the accent: one word mark everywhere (no name of another app left over from a template)
        using var data = new TestData();
        var window = Open();
        Assert.Equal(["ThixFlash"], WordMarks(window));
        window.ShowAbout();
        Settle(window);
        Assert.Equal(["ThixFlash", "ThixFlash"], WordMarks(window));
        window.Close();

        if (OperatingSystem.IsWindows())
        {
            var setup = Setup.ThixFlashSetup.Create(false, false, AppInfo.Version, @"C:\Users\Anna\AppData\Local\Programs\ThixFlash", _ => Task.CompletedTask);
            setup.Show();
            Settle(setup);
            Assert.Equal(["ThixFlash"], WordMarks(setup));
            setup.Close();
        }
    }

    /// <summary>The texts of the word marks of a window: text blocks whose first run is "Thix".</summary>
    private static List<string> WordMarks(Window window) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<TextBlock>()
            .Where(text => text.Inlines?.OfType<Avalonia.Controls.Documents.Run>().FirstOrDefault()?.Text == "Thix")
            .Select(text => string.Concat(text.Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text)))
            .ToList();

    [AvaloniaFact]
    public void The_version_reads_the_same_everywhere()
    {
        using var data = new TestData();
        var expected = MatVersion.Format(AppInfo.Version, AppInfo.Channel);
        Assert.Matches(@"^Version \S+ · (release|nightly|local)$", expected);

        // SETUP-07: at the foot of the menu (it opens About), in About and in the footer of the setup.
        var window = Open();
        Assert.Equal(expected, window.Sidebar.VersionText);
        window.VersionButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.Equal(expected, Assert.IsType<AboutPage>(window.CurrentPage).VersionText.Text);
        window.Close();

        if (OperatingSystem.IsWindows())
        {
            foreach (var (uninstall, update) in new[] { (false, false), (false, true), (true, false) })
            {
                var setup = Setup.ThixFlashSetup.Create(uninstall, update, AppInfo.Version, @"C:\Users\Anna\AppData\Local\Programs\ThixFlash", _ => Task.CompletedTask);
                Assert.Equal(expected, setup.VersionText.Text);
            }
        }
    }

    [AvaloniaFact]
    public void Anwendung_ins_Tray_minimieren_turned_off_takes_the_tray_icon_away_and_closing_ends_ThixFlash()
    {
        using var data = new TestData();
        var icon = new Avalonia.Controls.TrayIcon();
        Avalonia.Controls.TrayIcon.SetIcons(Application.Current!, [icon]);
        var window = Open();
        var exits = 0;
        window.ExitRequested += (_, _) => exits++;
        try
        {
            // off by default (an ordinary program): no icon, the X ends ThixFlash instead of hiding into a tray that is not there
            Assert.False(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.False(icon.IsVisible);
            window.Close();
            Settle(window);
            Assert.Equal(1, exits);
            Assert.True(window.IsVisible);

            // turned on in Einstellungen › Allgemein: the icon is there, the X only hides
            window.ShowSettings();
            Settle(window);
            var page = window.SettingsPage;
            Assert.False(page.TraySwitch.IsChecked);
            Assert.Contains("Schließen beendet ThixFlash", page.TrayRow.Description);
            page.TraySwitch.IsChecked = true;
            Settle(window);
            Assert.True(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.True(icon.IsVisible);
            window.CloseToTrayOrExit();
            Settle(window);
            Assert.False(window.IsVisible);
            Assert.Equal(1, exits);

            // off again: the icon goes, the X ends ThixFlash
            window.ShowFromTray();
            Settle(window);
            page.TraySwitch.IsChecked = false;
            Settle(window);
            Assert.False(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.False(icon.IsVisible);
            window.Close();
            Settle(window);
            Assert.Equal(2, exits);
            Assert.True(window.IsVisible);
        }
        finally
        {
            Avalonia.Controls.TrayIcon.SetIcons(Application.Current!, []);
            icon.Dispose();
            window.IsExiting = true;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void The_tray_menu_has_the_order_of_every_tray()
    {
        using var data = new TestData();
        data.AddDrive("SanDisk", 600 * MiB);
        using var tray = new Tray.TrayIcon(App.Instance);
        var roles = tray.Menu.Build().Select(entry => entry.Role).ToList();

        // TRAY-01: name and version, the state, Open, ThixFlash's own items, Settings and the log folder, Quit last; no Uninstall.
        Assert.Equal(
            [MatTrayRole.Title, MatTrayRole.State, MatTrayRole.Separator, MatTrayRole.Open, MatTrayRole.Separator],
            roles.Take(5));
        Assert.Equal([MatTrayRole.Settings, MatTrayRole.LogFolder, MatTrayRole.Separator, MatTrayRole.Quit], roles.TakeLast(4));
        var entries = tray.Menu.Build();
        Assert.Equal($"ThixFlash {AppInfo.Version}", entries[0].Text);
        Assert.Equal("ThixFlash öffnen", entries[3].Text);
        Assert.Contains(entries, entry => entry.Role == MatTrayRole.Own && entry.Text.StartsWith("SanDisk · 600 MB", StringComparison.Ordinal));
        Assert.Contains(entries, entry => entry.Role == MatTrayRole.Own && entry.Text == "Stick erstellen …");
        Assert.Contains(entries, entry => entry.Role == MatTrayRole.Own && entry.Text == "Laufwerk sichern …");
        Assert.Equal(MatState.Running, Tray.TrayIcon.State);
        Assert.Equal("Beenden", entries[^1].Text);

        // An update waiting adds "Update installieren …" before the separator above Quit.
        tray.SetUpdateAvailable(true);
        Assert.Equal(MatTrayRole.InstallUpdate, tray.Menu.Build()[^3].Role);
    }

    [Fact]
    public void No_window_writes_a_colour_of_its_own()
    {
        // DESK-02: every colour of the chrome comes from MatDesktop's theme; the one value ThixFlash gives is its accent (App.Accent).
        var source = Path.Combine(Repository.Root, "src", "ThixFlash");
        var files = Directory.EnumerateFiles(source, "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".axaml", StringComparison.Ordinal))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}MatDesktop{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        var literal = new System.Text.RegularExpressions.Regex(@"#[0-9A-Fa-f]{6}\b|#[0-9A-Fa-f]{8}\b|\bColor\.(Parse|FromRgb|FromArgb)|\bColors\.\w+|\bBrushes\.\w+");
        var findings = files
            .SelectMany(file => File.ReadAllLines(file).Select((line, index) => (file, line, index)))
            .Where(item => literal.IsMatch(item.line) && !item.line.Contains("public const string Accent", StringComparison.Ordinal))
            .Select(item => $"{Path.GetRelativePath(source, item.file)}:{item.index + 1}: {item.line.Trim()}")
            .ToList();
        Assert.Empty(findings);
    }

    [Fact]
    public void The_copy_of_MatDesktop_is_unchanged()
    {
        // MatDesktop is copied from MatDesign (node tools/matdesktop-copy.js src/ThixFlash there) and never edited here: every
        // file matches the hash its manifest names.
        var folder = Path.Combine(Repository.Root, "src", "ThixFlash", "MatDesktop");
        var lines = File.ReadAllLines(Path.Combine(folder, "matdesktop.version"));
        Assert.StartsWith("MatDesktop ", lines[0]);
        foreach (var line in lines.Skip(1).Where(line => line.Length > 0))
        {
            var (hash, file) = (line[..64], line[66..]);
            var text = File.ReadAllText(Path.Combine(folder, file)).Replace("\r\n", "\n", StringComparison.Ordinal);
            var actual = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
            Assert.True(hash == actual, $"MatDesktop/{file} was changed: copy it again from MatDesign instead of editing it");
        }
    }

    [Fact]
    public void The_copy_of_the_MatCloud_contract_is_unchanged()
    {
        // The contract of MatCloud is copied from there (node ../MatCloud/tools/contract-copy.js src/ThixFlash.Core) and never edited here:
        // every file matches the hash its manifest names (SHA-256 of the text with LF line ends, the header line included), and the folder
        // has no file the manifest does not name.
        var folder = Path.Combine(Repository.Root, "src", "ThixFlash.Core", "MatCloud");
        var lines = File.ReadAllLines(Path.Combine(folder, "matcloud.version"));
        Assert.StartsWith("MatCloud.Contract ", lines[0]);
        var listed = new List<string>();
        foreach (var line in lines.Skip(1).Where(line => line.Length > 0))
        {
            var (hash, file) = (line[..64], line[66..]);
            listed.Add(file);
            var text = File.ReadAllText(Path.Combine(folder, file)).Replace("\r\n", "\n", StringComparison.Ordinal);
            Assert.StartsWith("// MatCloud.Contract ", text);
            var actual = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
            Assert.True(hash == actual, $"MatCloud/{file} was changed: copy the contract again from MatCloud instead of editing it");
        }

        var present = Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(folder, file).Replace('\\', '/'));
        Assert.Equal(listed.Order(), present.Order());
    }

    [AvaloniaFact]
    public void The_window_starts_where_it_was_and_centred_in_its_default_size_when_that_is_off_the_screens()
    {
        using var data = new TestData();
        var probe = new MainWindow();
        var screen = probe.ScreenAreas().Single(area => area.IsPrimary);
        probe.Close();

        // on the screen: where it was, and a move, a resize and maximising are remembered
        SettingsService.Remember(settings => settings with { WindowX = screen.X + 30, WindowY = screen.Y + 20, WindowWidth = 900, WindowHeight = 600 });
        var window = new MainWindow();
        window.ShowFromTray();
        Settle(window);
        Assert.Equal(new PixelPoint(screen.X + 30, screen.Y + 20), window.Position);
        Assert.Equal((900d, 600d), (window.Width, window.Height));

        window.Position = new PixelPoint(screen.X + 50, screen.Y + 40);
        window.Width = 1000;
        Settle(window);
        window.CapturePlacement();
        window.WindowState = WindowState.Maximized;
        Settle(window);
        window.CapturePlacement();
        var saved = SettingsService.Get();
        Assert.Equal((screen.X + 50, screen.Y + 40, 1000d, 600d, "Maximized"), (saved.WindowX, saved.WindowY, saved.WindowWidth, saved.WindowHeight, saved.WindowMode));
        window.Close();

        // on a screen that is gone: maximised again, its normal bounds the default size centred on the primary screen
        SettingsService.Remember(settings => settings with { WindowX = screen.Right + 4000, WindowY = screen.Y, WindowWidth = 2400, WindowHeight = 1500 });
        var again = new MainWindow();
        var defaults = new AppSettings();
        var height = Math.Min(defaults.WindowHeight, screen.Height / screen.Scaling);
        Assert.Equal(WindowState.Maximized, again.WindowState);
        Assert.Equal((defaults.WindowWidth, height), (again.Width, again.Height));
        Assert.True(MatWindowPlacement.IsVisible(again.Position.X, again.Position.Y, again.Width, again.Height, [screen]));

        // normal and off the screens: centred in the default size
        SettingsService.Remember(settings => settings with { WindowMode = "Normal" });
        var normal = new MainWindow();
        Assert.Equal(WindowState.Normal, normal.WindowState);
        Assert.Equal((defaults.WindowWidth, height), (normal.Width, normal.Height));
        Assert.Equal(screen.X + ((screen.Width - (int)Math.Round(defaults.WindowWidth * screen.Scaling)) / 2), normal.Position.X);
        again.Close();
        normal.Close();
    }

    private static string? FieldError(Control root, string field) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<MatFormField>()
            .First(candidate => FormErrors.GetField(candidate) == field).Error;

    private static (int Width, int Height) PictureSize(string folder, string name)
    {
        using var codec = SkiaSharp.SKCodec.Create(Path.Combine(folder, name));
        return (codec.Info.Width, codec.Info.Height);
    }

    private static RawInputModifiers CommandModifier => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static MainWindow Open(double width = 1180, double height = 820)
    {
        SettingsService.Remember(settings => settings with { WindowWidth = width, WindowHeight = height });
        var window = new MainWindow { Width = width, Height = height };
        window.ShowFromTray();
        window.Width = width;
        window.Height = height;
        Settle(window);
        return window;
    }

    /// <summary>Waits for a task of the UI thread while the dispatcher runs (its continuations come back here), at most a minute.</summary>
    private static void Wait(Window window, Task task)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!task.IsCompleted && watch.Elapsed < TimeSpan.FromMinutes(1))
        {
            Settle(window);
        }

        task.GetAwaiter().GetResult();
        Settle(window);
    }

    /// <summary>Runs the dispatcher until the condition holds (background work), at most half a minute.</summary>
    private static void WaitUntil(Window window, Func<bool> condition)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(30))
        {
            Settle(window);
        }
    }

    private static void Settle(Window window, bool waitLonger = false)
    {
        for (var round = 0; round < (waitLonger ? 30 : 8); round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(waitLonger ? 30 : 15);
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    /// <summary>The control and every logical parent are visible (IsEffectivelyVisible lags behind for a control that was never laid out).</summary>
    private static bool IsShown(Control control) =>
        control.IsVisible && control.GetLogicalAncestors().OfType<Control>().All(parent => parent.IsVisible);

    private static void Save(Window window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (ShotFolder is null)
        {
            return;
        }

        Directory.CreateDirectory(ShotFolder);
        frame.Save(Path.Combine(ShotFolder, $"{name}.png"));
    }
}
