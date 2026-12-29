using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using MatCloud.Contract;
using MatDesktop;
using ThixFlash.Core.Business;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;
using ThixFlash.Core.Platform;

namespace ThixFlash;

/// <summary>
/// "ThixFlash --snapshot &lt;folder&gt;": draws the windows of ThixFlash into PNG files without a screen (Avalonia headless
/// with Skia, the real windows, themes and fonts of the machine), in light and dark, at 1x and their natural size – the
/// pictures of the design system and of docs/images, in MatDesktop's look. It works in a temporary data folder (Program sets it) with the sample
/// images (a Windows installer, a Linux ISO, a Raspberry Pi OS image), sample drives (a stick, a card, an external SSD), profiles and a history,
/// a pinned clock, version 1.0.0 on the release channel and a fixed computer name: no real drive, tray icon, registry value, network or update
/// check is touched.
/// </summary>
internal static class Snapshot
{
    public const string Argument = "--snapshot";

    /// <summary>"--language en": the English pictures (German without it).</summary>
    public const string LanguageArgument = "--language";

    /// <summary>What every picture shows as version, channel and computer.</summary>
    public const string Version = "1.0.0";

    public const string Channel = "release";

    public const string MachineName = "ANNA-PC";

    /// <summary>"Now" in every picture (local time): Monday, 30 November 2026, 14:32.</summary>
    public static readonly DateTimeOffset Moment = new(new DateTime(2026, 11, 30, 14, 32, 0, DateTimeKind.Local));

    private const string ProgramFolder = @"C:\Users\Anna\AppData\Local\Programs\ThixFlash";
    private const string DataFolder = @"C:\Users\Anna\AppData\Local\ThixFlash";
    private const string CloudAddress = "https://cloud.example.com";

    private static readonly string[] Themes = ["light", "dark"];

    private static readonly string[] ThemedPictures =
    [
        "setup-welcome", "setup-options", "setup-progress", "setup-finish", "setup-update", "setup-uninstall",
        "main-write", "main-write-windows", "main-write-windows-options", "main-write-pi", "main-write-pi-options", "main-write-unraid", "main-backups", "main-backup", "main-profiles", "main-profile",
        "main-drives", "main-format", "main-history", "main-settings", "main-writing-settings", "main-cloud", "main-cloud-code", "main-about", "main-folded",
        "download-windows", "download-linux", "download-server", "download-tools", "download-pi", "toast",
    ];

    /// <summary>Every file a snapshot writes (the tray icons are the same in both themes).</summary>
    public static IReadOnlyList<string> FileNames { get; } =
    [
        .. ThemedPictures.SelectMany(name => Themes.Select(theme => $"{name}-{theme}.png")),
        "tray-icon-windows.png", "tray-icon-macos.png",
    ];

    /// <summary>The command: sets Avalonia up headless, draws every picture into the folder, ends with 0 (all written) or 1.</summary>
    public static int Run(string[] args)
    {
        var index = Array.IndexOf(args, Argument);
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"Usage: ThixFlash {Argument} <folder> [{LanguageArgument} de|en]");
            return 2;
        }

        var folder = Path.GetFullPath(args[index + 1]);
        // the pictures are German (docs/images) unless "--language en" asks for the English ones, whatever the language of the machine
        var language = Array.IndexOf(args, LanguageArgument) is var at and >= 0 && at + 1 < args.Length ? MatDesktop.MatLanguage.Normalize(args[at + 1]) ?? MatDesktop.MatLanguage.German : MatDesktop.MatLanguage.German;
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        AvaloniaSynchronizationContext.InstallIfNeeded();
        App.ApplyLanguage(language);

        int exitCode;
        try
        {
            var report = Render(folder);
            foreach (var file in report.Written)
            {
                Console.WriteLine($"written  {Path.Combine(folder, file)}");
            }

            foreach (var (file, reason) in report.Skipped)
            {
                Console.WriteLine($"skipped  {file}: {reason}");
            }

            exitCode = report.Written.Count + report.Skipped.Count == FileNames.Count ? 0 : 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Snapshot failed: {exception}");
            exitCode = 1;
        }

        // The temporary data folder goes again.
        FlashStore.Close();
        try
        {
            Directory.Delete(AppPaths.DataDirectory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        return exitCode;
    }

    /// <summary>
    /// Draws every picture into <paramref name="folder"/> (Avalonia must run headless, the data folder must be a fresh
    /// one: the command and the UI tests take care of both). Existing files of the same names are replaced.
    /// </summary>
    public static SnapshotReport Render(string folder)
    {
        Directory.CreateDirectory(folder);
        var report = new SnapshotReport();
        var previousTheme = Application.Current!.RequestedThemeVariant;
        using (Isolate())
        {
            // never the SSH keys of the person: whether a button is there must not depend on this computer
            RaspberryPiService.KeyFolderForTests = Path.Combine(AppPaths.DataDirectory, "keys");
            Directory.CreateDirectory(RaspberryPiService.KeyFolder);
            File.WriteAllText(Path.Combine(RaspberryPiService.KeyFolder, "id_ed25519.pub"), "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIA anna@ANNA-PC");
            SampleData.Create();
            DriveService.Refresh();

            // the folders of a typical installation, not of this machine
            SettingsService.Update(settings => settings with
            {
                BackupFolder = OperatingSystem.IsMacOS() ? "/Users/anna/Documents/ThixFlash" : OperatingSystem.IsLinux() ? "/home/anna/Documents/ThixFlash" : @"C:\Users\Anna\Documents\ThixFlash",
                DownloadFolder = OperatingSystem.IsMacOS() ? "/Users/anna/Downloads" : OperatingSystem.IsLinux() ? "/home/anna/Downloads" : @"C:\Users\Anna\Downloads",
                // the setting Language is the one the pictures are drawn in (the row shows it chosen, without "Restart now")
                Language = MatDesktop.MatLanguage.Setting,
            });
            foreach (var theme in Themes)
            {
                Application.Current.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                RenderSetup(folder, theme, report);
                RenderMainWindow(folder, theme, report);
                RenderDownloads(folder, theme, report);
                RenderToast(folder, theme, report);
            }

            RenderTrayIcons(folder, report);
        }

        Application.Current.RequestedThemeVariant = previousTheme;
        return report;
    }

    private static void RenderSetup(string folder, string theme, SnapshotReport report)
    {
        foreach (var page in Enum.GetValues<SetupSnapshotPage>())
        {
            var name = $"setup-{page.ToString().ToLowerInvariant()}";
            if (!OperatingSystem.IsWindows())
            {
                report.Skipped.Add(($"{name}-{theme}.png", "the setup assistant exists on Windows only (macOS: the app bundle and the dmg)"));
                continue;
            }

            RenderSetupPage(folder, $"{name}-{theme}.png", page, report);
        }
    }

    /// <summary>
    /// One page of the setup with fixed values (MatSetupWindow, ThixFlashSetup.Create): nothing is installed, removed or asked
    /// from the system. Progress shows the steps of an installation two thirds along (the running bar would show wherever its
    /// animation happens to be), Finish the end of one that worked.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RenderSetupPage(string folder, string file, SetupSnapshotPage page, SnapshotReport report)
    {
        // An update brings 1.0.0 over 0.9.0; the uninstall removes the installed 1.0.0.
        var installed = page == SetupSnapshotPage.Update ? "0.9.0" : Version;
        var hold = new TaskCompletionSource();
        var window = Setup.ThixFlashSetup.Create(page == SetupSnapshotPage.Uninstall, page == SetupSnapshotPage.Update, installed, ProgramFolder, async run =>
        {
            if (page != SetupSnapshotPage.Progress)
            {
                return;
            }

            run.Progress.Report(new MatSetupReport(F("Installiere ThixFlash nach {0}", "Installing ThixFlash to {0}", ProgramFolder), MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport(T("Programmdatei kopiert", "Program file copied"), MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport(T("Startmenü-Eintrag angelegt", "Start menu entry created"), MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport(T("Autostart bei der Windows-Anmeldung eingerichtet", "Autostart at Windows sign-in set up"), MatSetupStepState.Running, 65));
            await hold.Task;
        });
        window.Show();
        Settle(window);
        if (page == SetupSnapshotPage.Options)
        {
            window.GoTo(MatSetupStepKind.Options);
        }
        else if (page is SetupSnapshotPage.Progress or SetupSnapshotPage.Finish)
        {
            _ = window.RunAsync();
        }

        Settle(window);
        Save(window, folder, file, report);
        hold.TrySetResult();
        Settle(window);
        window.Close();
    }

    private static void RenderMainWindow(string folder, string theme, SnapshotReport report)
    {
        var settings = SettingsService.Get();
        var window = new MainWindow();
        window.ShowFromTray();
        window.Width = settings.WindowWidth;
        window.Height = settings.WindowHeight;
        Settle(window, waitLonger: true);

        window.ShowWrite();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-write-{theme}.png", report);

        // a Windows installer with its options, a Raspberry Pi system with its setup
        var write = window.WritePage;
        Wait(write.SetImageAsync(SampleData.PathOf(SampleData.WindowsIso)));
        write.SelectDrive(SampleData.Drives[0].Id);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-write-windows-{theme}.png", report);
        write.WindowsEditor.Load(new WindowsSetupOptions
        {
            RemoveHardwareChecks = true, AllowLocalAccount = true, LocalAccountName = "Anna", UseRegionalSettings = true, DisableDataCollection = true, DisableBitLocker = true,
        });
        write.Tabs.SelectedItem = write.WindowsTab;
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-write-windows-options-{theme}.png", report);

        Wait(write.SetImageAsync(SampleData.PathOf(SampleData.PiImage)));
        write.SelectDrive(SampleData.Drives[1].Id);
        write.RaspberryPiEditor.Load(new RaspberryPiOptions
        {
            IsEnabled = true, HostName = "wohnzimmer", UserName = "anna", Password = "geheim123", EnableSsh = true, WifiName = "Zuhause", WifiPassword = "geheimes-wlan",
            WifiCountry = "DE", TimeZone = "Europe/Berlin", KeyboardLayout = "de",
        });
        Settle(window, waitLonger: true);
        write.ShowPiSetup();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-write-pi-{theme}.png", report);

        // the whole setup of a new Raspberry Pi OS, higher than any window
        Wait(write.SetImageAsync(SampleData.PathOf(SampleData.PiImage), catalogInitFormat: "cloudinit-rpi"));
        var height = window.Height;
        window.Height = 2060;
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-write-pi-options-{theme}.png", report);
        window.Height = height;

        Wait(write.SetImageAsync(SampleData.PathOf(SampleData.UnraidArchive)));
        write.SelectDrive(SampleData.Drives[0].Id);
        write.UnraidEditor.Load(new UnraidOptions
        {
            ServerName = "Speicher", UseStaticAddress = true, IpAddress = "192.168.178.20", Netmask = "255.255.255.0", Gateway = "192.168.178.1", DnsServer = "192.168.178.1",
        });
        write.Tabs.SelectedItem = write.UnraidTab;
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-write-unraid-{theme}.png", report);

        var piProfile = ProfileService.List().First(profile => profile.RaspberryPi.IsEnabled);
        foreach (var (name, show) in new (string, Action)[]
                 {
                     ("backups", () => window.ShowBackups()),
                     ("backup", () => window.ShowBackups(newBackup: true, driveId: SampleData.Drives[1].Id)),
                     ("profiles", window.ShowProfiles),
                     ("profile", () =>
                     {
                         window.ShowProfiles();
                         window.ProfilesPage.ShowEdit(piProfile);
                     }),
                     ("drives", window.ShowDrives),
                     ("format", () =>
                     {
                         window.ShowDrives();
                         window.DrivesPage.ShowFormat(SampleData.Drives[0]);
                     }),
                     ("history", window.ShowHistory),
                 })
        {
            show();
            Settle(window, waitLonger: true);
            Save(window, folder, $"main-{name}-{theme}.png", report);
        }

        window.BackupsPage.ShowList();
        window.ProfilesPage.ShowList();
        window.DrivesPage.ShowList();

        window.ShowSettings(Pages.SettingsPage.GeneralTab);
        Settle(window);
        Save(window, folder, $"main-settings-{theme}.png", report);

        window.ShowSettings(Pages.SettingsPage.WritingTab);
        Settle(window);
        Save(window, folder, $"main-writing-settings-{theme}.png", report);

        // The cloud tab: the sign-in in the browser first, then the code it shows while the person confirms it there (no network: the code is
        // a fixed one).
        window.ShowSettings(Pages.SettingsPage.CloudTab);
        var settingsPage = window.SettingsPage;
        settingsPage.ServerUrlBox.Text = CloudAddress;
        Settle(window);
        Save(window, folder, $"main-cloud-{theme}.png", report);
        settingsPage.ShowBrowserCode(new DeviceLinkStart("KXQ4-7MPA", $"{CloudAddress}/Connect?code=KXQ4-7MPA", "", 600, 2));
        Settle(window);
        Save(window, folder, $"main-cloud-code-{theme}.png", report);
        settingsPage.ShowSignInWay(password: false);
        Settle(window);

        // The about page tells this machine's system and folder: the pictures show a typical installation instead.
        window.ShowAbout();
        var about = (Pages.AboutPage)window.CurrentPage!;
        about.SystemText.Text = OperatingSystem.IsMacOS()
            ? $"macOS 15.5 ({UpdateService.PlatformKey}), .NET 10.0.0"
            : $"Microsoft Windows 10.0.26100 ({UpdateService.PlatformKey}), .NET 10.0.0";
        about.DataText.Text = OperatingSystem.IsMacOS() ? "/Users/anna/Library/Application Support/ThixFlash" : DataFolder;
        Settle(window);
        Save(window, folder, $"main-about-{theme}.png", report);

        window.ShowWrite();
        window.ToggleSidebar();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-folded-{theme}.png", report);
        window.ToggleSidebar();
        Settle(window);

        window.IsExiting = true;
        window.Close();
    }

    /// <summary>
    /// "Images herunterladen" on its tabs from the sample catalog (no network): Linux with Ubuntu opened and the versions of Ubuntu Desktop,
    /// Server &amp; NAS with those of Proxmox VE, Werkzeuge with those of ShredOS.
    /// </summary>
    private static void RenderDownloads(string folder, string theme, SnapshotReport report)
    {
        var dialog = new Dialogs.CatalogDialog();
        dialog.Show();
        Wait(dialog.LoadAsync());
        foreach (var (section, name, open) in new (string, string, string?)[]
                 {
                     ("windows", "windows", null), ("linux", "linux", "Ubuntu"), ("server", "server", null), ("tools", "tools", null), ("raspberrypi", "pi", null),
                 })
        {
            Wait(dialog.LoadAsync(section));
            if (open is not null)
            {
                Wait(dialog.OpenAsync(dialog.ListOf(section).Entries.First(entry => entry.Name == open)));
            }

            Wait(dialog.Resolving);
            Settle(dialog, waitLonger: true);
            Save(dialog, folder, $"download-{name}-{theme}.png", report);
        }

        dialog.Close();
        Settle(dialog);
    }

    private static void RenderToast(string folder, string theme, SnapshotReport report)
    {
        var toast = MatNotification.Show(T("Stick fertig", "Stick done"), T("ubuntu-24.04.1-desktop-amd64.iso auf SanDisk Ultra: Geschrieben und geprüft.", "ubuntu-24.04.1-desktop-amd64.iso on SanDisk Ultra: Written and verified."));
        Settle(toast);
        Save(toast, folder, $"toast-{theme}.png", report);
        toast.Close();
        Settle(toast);
    }

    /// <summary>The tray / menu bar icons at 64 px, as MatDesktop draws them (TRAY-02): the mark with the green dot – and on macOS the template image.</summary>
    private static void RenderTrayIcons(string folder, SnapshotReport report)
    {
        foreach (var (template, platform) in new[] { (false, "windows"), (true, "macos") })
        {
            var name = $"tray-icon-{platform}.png";
            using var mark = Tray.TrayIcon.Mark(template);
            File.WriteAllBytes(Path.Combine(folder, name), MatTrayIcons.Png(mark, MatState.Running, template));
            report.Written.Add(name);
        }
    }

    /// <summary>Waits for a task of the UI thread while the dispatcher keeps running (its continuations come back to this thread).</summary>
    private static void Wait(Task task)
    {
        while (!task.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }

        task.GetAwaiter().GetResult();
    }

    /// <summary>Lets the dispatcher, the layout and the render timer run; longer for the background image decoding and animations.</summary>
    private static void Settle(TopLevel topLevel, bool waitLonger = false)
    {
        for (var round = 0; round < (waitLonger ? 40 : 8); round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(waitLonger ? 40 : 15);
        }

        Dispatcher.UIThread.RunJobs();
        topLevel.UpdateLayout();
    }

    private static void Save(TopLevel topLevel, string folder, string name, SnapshotReport report)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        // "using" keeps the bitmap alive until Skia has encoded it (otherwise the finalizer may free its pixels mid-encode) and frees it right after
        using var frame = topLevel.CaptureRenderedFrame() ?? throw new InvalidOperationException($"{name}: no frame was rendered");
        frame.Save(Path.Combine(folder, name));
        report.Written.Add(name);
    }

    /// <summary>Pins clock, version and computer name and keeps tokens, policies and autostart in memory.</summary>
    private static IDisposable Isolate()
    {
        AppClock.Pin(Moment);
        AppInfo.Pin(Version, Channel, buildNumber: 0, MachineName);
        AutostartService.UseInMemoryEntry(true);
        TokenStore.UseMemoryForTests(true);
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        DriveService.ListForTests = () => SampleData.Drives;
        ProcessRunner.ForTests = (_, _) => new ProcessResult(0, "", "");
        CatalogService.FetchForTests = SampleCatalog.Fetch;
        return new Restore(() =>
        {
            CatalogService.FetchForTests = null;
            ProcessRunner.ForTests = null;
            DriveService.ListForTests = null;
            AccessPolicy.UsePolicyReaderForTests(null);
            TokenStore.UseMemoryForTests(false);
            AutostartService.UseInMemoryEntry(null);
            AppInfo.Pin(null);
            AppClock.Pin(null);
        });
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}

/// <summary>What a snapshot wrote (file names) and what it left out, with the reason.</summary>
internal sealed class SnapshotReport
{
    public List<string> Written { get; } = [];

    public List<(string File, string Reason)> Skipped { get; } = [];
}

/// <summary>The pages of the setup that "ThixFlash --snapshot" draws (setup-welcome ... setup-uninstall).</summary>
internal enum SetupSnapshotPage
{
    Welcome,
    Options,
    Progress,
    Finish,
    Update,
    Uninstall,
}
