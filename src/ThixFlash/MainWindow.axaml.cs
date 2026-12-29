using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using ThixFlash.Core.Business;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;
using ThixFlash.Core.Platform;
using ThixFlash.Pages;

namespace ThixFlash;

/// <summary>
/// The main window: Stick erstellen, Sicherungen, Profile, Laufwerke, Verlauf, the settings and About in one window (DESK-03/04). The middle of
/// the title bar shows the running job with its progress, or the drives plugged in. With "Anwendung ins Tray minimieren" (TrayBehavior) closing
/// the window only hides it: ThixFlash keeps running in the tray / menu bar (a job goes on, the notification comes); without it closing ends
/// ThixFlash like "Beenden" (it asks while a job runs). Keys: Ctrl/Cmd+1 … 5 the sections, +, settings, +B fold the menu, F5 refresh.
/// </summary>
public partial class MainWindow : MatWindow
{
    private readonly Lazy<WritePage> _write = new(() => new WritePage());
    private readonly Lazy<BackupsPage> _backups = new(() => new BackupsPage());
    private readonly Lazy<ProfilesPage> _profiles = new(() => new ProfilesPage());
    private readonly Lazy<DrivesPage> _drives = new(() => new DrivesPage());
    private readonly Lazy<HistoryPage> _history = new(() => new HistoryPage());
    private readonly Lazy<SettingsPage> _settings = new(() => new SettingsPage());
    private readonly Lazy<AboutPage> _about = new(() => new AboutPage());
    private readonly MatNavItem _navWrite;
    private readonly MatNavItem _navBackups;
    private readonly MatNavItem _navProfiles;
    private readonly MatNavItem _navDrives;
    private readonly MatNavItem _navHistory;
    private readonly MatNavItem _navSettings;

    public MainWindow()
    {
        InitializeComponent();
        UseOwnTitleBar();
        var settings = SettingsService.Get();
        var defaults = new AppSettings();
        RestorePlacement(
            new MatWindowPlacement(settings.WindowX, settings.WindowY, settings.WindowWidth, settings.WindowHeight, MatWindowPlacement.ParseMode(settings.WindowMode)),
            new Size(defaults.WindowWidth, defaults.WindowHeight));

        TitleBar.Logo = Ui.Logo;
        TitleBar.CloseRequested += (_, e) =>
        {
            e.Handled = true;
            CloseToTrayOrExit();
        };

        var command = Ui.CommandKey.Name;
        _navWrite = new MatNavItem("rocket", T("Stick erstellen", "Create stick"), $"{command}+1");
        _navBackups = new MatNavItem("archive", T("Sicherungen", "Backups"), $"{command}+2");
        _navProfiles = new MatNavItem("sliders", T("Profile", "Profiles"), $"{command}+3");
        _navDrives = new MatNavItem("hard-drive", T("Laufwerke", "Drives"), $"{command}+4");
        _navHistory = new MatNavItem("clock", T("Verlauf", "History"), $"{command}+5");
        _navSettings = new MatNavItem("settings", T("Einstellungen", "Settings"), $"{command}+,");
        Sidebar.Items.AddRange([_navWrite, _navBackups, _navProfiles, _navDrives, _navHistory]);
        Sidebar.Settings = _navSettings;
        Sidebar.Version = AppInfo.Version;
        Sidebar.Channel = AppInfo.Channel;
        Sidebar.TitleBar = TitleBar;
        Sidebar.IsFolded = settings.IsSidebarCollapsed;
        Sidebar.FoldShortcut = $"{command}+B";
        Sidebar.ItemInvoked += (_, item) => OnNavInvoked(item);
        Sidebar.AboutRequested += (_, _) => ShowAbout();
        Sidebar.UpdateRequested += (_, _) => ShowAbout();
        Sidebar.FoldChanged += (_, folded) =>
        {
            SettingsService.Remember(current => current with { IsSidebarCollapsed = folded });
            ApplySidebar();
        };
        AddToMenuFoot();

        StatusButton.Click += (_, _) =>
        {
            if (FlashService.Current is { } job)
            {
                ShowJob(job);
            }
            else
            {
                ShowDrives();
            }
        };
        PlacementChanged += (_, placement) => SettingsService.Remember(current => current with
        {
            WindowX = placement.X,
            WindowY = placement.Y,
            WindowWidth = placement.Width,
            WindowHeight = placement.Height,
            WindowMode = placement.Mode.ToString(),
        });

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, _) => LastActivity = DateTime.UtcNow, RoutingStrategies.Tunnel, handledEventsToo: true);
        UpdateCoordinator.Checked += (_, _) => Ui.Post(ApplySidebar);
        SyncService.StatusChanged += (_, _) => Ui.Post(RefreshCloudStatus);
        SettingsService.Changed += (_, _) => Ui.Post(RefreshCloudStatus);
        DriveService.Changed += (_, _) => Ui.Post(RefreshStatus);
        FlashService.Started += (_, _) => Ui.Post(RefreshStatus);
        FlashService.ProgressChanged += (_, _) => Ui.Post(RefreshStatus);
        FlashService.Finished += (_, _) => Ui.Post(RefreshStatus);
        ApplySidebar();
        RefreshStatus();
        ShowWrite();
    }

    /// <summary>Set by App when the application ends: then the window really closes.</summary>
    public bool IsExiting { get; set; }

    /// <summary>When the window was last typed or clicked in (a full auto update waits while it is in use).</summary>
    public DateTime LastActivity { get; private set; } = DateTime.MinValue;

    public bool IsSidebarCollapsed => Sidebar.IsFolded;

    public Button SidebarToggle => Sidebar.FoldButton;

    /// <summary>The version at the foot of the menu (<c>Version 1.0.0 · release</c>, SETUP-07): it opens About.</summary>
    public Button VersionButton => Sidebar.VersionButton;

    public TextBlock CloudText { get; private set; } = null!;

    /// <summary>The words in the middle of the title bar (tests).</summary>
    public string StatusLine => StatusText.Text ?? "";

    public WritePage WritePage => _write.Value;

    public BackupsPage BackupsPage => _backups.Value;

    public ProfilesPage ProfilesPage => _profiles.Value;

    public DrivesPage DrivesPage => _drives.Value;

    public HistoryPage HistoryPage => _history.Value;

    public SettingsPage SettingsPage => _settings.Value;

    public object? CurrentPage => PageHost.Content;

    private Button CloudStatus { get; set; } = null!;

    private Ellipse CloudDot { get; set; } = null!;

    public void ToggleSidebar() => Sidebar.IsFolded = !Sidebar.IsFolded;

    /// <summary>Tray, second start, Dock: show the window in front.</summary>
    public void ShowFromTray()
    {
        var wasHidden = !IsVisible;
        TrayBehavior.ApplyDock(windowShown: true);
        Show();
        if (wasHidden && PageHost.Content is IFlashPage page)
        {
            page.Refresh();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        WindowActivation.BringToFront(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
    }

    /// <summary>"Stick erstellen", with an image (a backup to restore) or a drive chosen when given.</summary>
    public void ShowWrite(string? imagePath = null, string? driveId = null)
    {
        Select(_navWrite, _write.Value);
        if (driveId is not null)
        {
            _write.Value.SelectDrive(driveId);
        }

        if (imagePath is not null)
        {
            _ = _write.Value.SetImageAsync(imagePath);
        }
    }

    /// <summary>"Stick erstellen" filled from a profile.</summary>
    public void ShowWrite(Profile profile)
    {
        Select(_navWrite, _write.Value);
        _ = _write.Value.ApplyProfileAsync(profile);
    }

    /// <summary>The backups; the form of a new backup (for a drive) when asked.</summary>
    public void ShowBackups(bool newBackup = false, string? driveId = null)
    {
        Select(_navBackups, _backups.Value);
        if (newBackup)
        {
            _backups.Value.ShowNew(driveId);
        }
    }

    public void ShowProfiles() => Select(_navProfiles, _profiles.Value);

    /// <summary>The form of a new profile, filled (from "Als Profil speichern").</summary>
    public void ShowNewProfile(ProfileInput input)
    {
        Select(_navProfiles, _profiles.Value);
        _profiles.Value.ShowNew(input);
    }

    public void ShowDrives() => Select(_navDrives, _drives.Value);

    public void ShowHistory() => Select(_navHistory, _history.Value);

    /// <summary>The page of a job (its progress shows there).</summary>
    public void ShowJob(FlashJob job)
    {
        switch (job.Kind)
        {
            case JobKind.Backup:
                ShowBackups();
                break;
            case JobKind.Format:
                ShowDrives();
                break;
            default:
                Select(_navWrite, _write.Value);
                break;
        }
    }

    public void ShowSettings(string? tab = null)
    {
        Select(_navSettings, _settings.Value);
        if (tab is not null)
        {
            _settings.Value.SelectTab(tab);
        }
    }

    public void ShowAbout()
    {
        Sidebar.Select(null);
        PageHost.Content = _about.Value;
    }

    /// <summary>The person closes the window. Not so when ThixFlash ends, and when the system logs off or restarts: a window that stays open would refuse that for the whole computer.</summary>
    internal static bool HidesInsteadOfClosing(WindowCloseReason reason, bool isExiting) =>
        !isExiting && reason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown);

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // The X (and Alt+F4) only hides: ThixFlash keeps running in the tray / menu bar – unless "Anwendung ins Tray minimieren" is off: then
        // it ends.
        if (HidesInsteadOfClosing(e.CloseReason, IsExiting))
        {
            e.Cancel = true;
            CloseToTrayOrExit();
        }

        base.OnClosing(e);
    }

    /// <summary>
    /// Raised when closing the window should end ThixFlash ("Anwendung ins Tray minimieren" is off); App ends it like "Beenden" (asking while a
    /// job runs). Tests listen here instead of ending the test host.
    /// </summary>
    public event EventHandler? ExitRequested;

    /// <summary>The X, Alt+F4 and Cmd+W: into the tray when "Anwendung ins Tray minimieren" is on (macOS: out of the Dock as well), else ThixFlash ends.</summary>
    public void CloseToTrayOrExit()
    {
        if (!TrayBehavior.MinimizeToTray)
        {
            ExitRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        Hide();
        TrayBehavior.ApplyDock(windowShown: false);
    }

    private void Select(MatNavItem item, Control page)
    {
        Sidebar.Select(item);
        PageHost.Content = page;
        if (page is IFlashPage flashPage)
        {
            flashPage.Refresh();
        }
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        LastActivity = DateTime.UtcNow;
        if (e.Key == Key.F5 && PageHost.Content is IFlashPage page)
        {
            e.Handled = true;
            page.Refresh();
            return;
        }

        if (!e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier))
        {
            return;
        }

        Action? show = e.Key switch
        {
            Key.D1 => () => ShowWrite(),
            Key.D2 => () => ShowBackups(),
            Key.D3 => ShowProfiles,
            Key.D4 => ShowDrives,
            Key.D5 => ShowHistory,
            Key.OemComma => () => ShowSettings(),
            Key.B when !e.KeyModifiers.HasFlag(KeyModifiers.Shift) => ToggleSidebar,
            _ => null,
        };
        if (show is not null)
        {
            e.Handled = true;
            show();
        }
    }

    private void OnNavInvoked(MatNavItem item)
    {
        if (item == _navSettings)
        {
            ShowSettings();
        }
        else if (item == _navBackups)
        {
            ShowBackups();
        }
        else if (item == _navProfiles)
        {
            ShowProfiles();
        }
        else if (item == _navDrives)
        {
            ShowDrives();
        }
        else if (item == _navHistory)
        {
            ShowHistory();
        }
        else
        {
            ShowWrite();
        }
    }

    // ---- The middle of the title bar ------------------------------------------------------------------------------------

    /// <summary>The running job with its progress, else the drives plugged in.</summary>
    private void RefreshStatus()
    {
        if (FlashService.Current is { } job)
        {
            var progress = FlashService.LastProgress;
            StatusIcon.Icon = job.Kind switch
            {
                JobKind.Backup => "archive",
                JobKind.Format => "broom",
                _ => "rocket",
            };
            StatusText.Text = progress is { Total: > 0 }
                ? $"{Texts.PhaseName(progress.Phase)} · {progress.Fraction.ToString("P0", Culture)}"
                : progress is not null ? Texts.PhaseName(progress.Phase) : T("Bereite vor …", "Preparing …");
            StatusProgress.IsVisible = true;
            StatusProgress.IsIndeterminate = progress is not { Total: > 0 };
            StatusProgress.Value = progress?.Fraction ?? 0;
            ToolTip.SetTip(StatusButton, Texts.JobTitle(job));
            AutomationProperties.SetName(StatusButton, $"{Texts.JobTitle(job)}: {StatusText.Text}");
            Title = $"{StatusText.Text} – ThixFlash";
            return;
        }

        var drives = DriveService.Offered;
        StatusIcon.Icon = "hard-drive";
        StatusText.Text = drives.Count switch
        {
            0 => T("Kein Laufwerk eingesteckt", "No drive plugged in"),
            1 => $"{drives[0].Name} · {Ui.FormatSize(drives[0].Size)}",
            _ => F("{0} Laufwerke eingesteckt", "{0} drives plugged in", drives.Count),
        };
        StatusProgress.IsVisible = false;
        ToolTip.SetTip(StatusButton, drives.Count == 0 ? Texts.DriveHint(DriveService.HiddenExternalDisks) : string.Join("\n", drives.Select(Texts.DriveLine)));
        AutomationProperties.SetName(StatusButton, StatusText.Text);
        Title = "ThixFlash";
    }

    // ---- The foot of the menu ---------------------------------------------------------------------------------------------

    /// <summary>The cloud state at the foot of the menu (above the version); a waiting update is MatNav's own link.</summary>
    private void AddToMenuFoot()
    {
        CloudDot = new Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -1) };
        CloudText = new TextBlock { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
        CloudStatus = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 9,
                Children = { new Panel { Children = { new MatIcon { Icon = "cloud", Size = 18 }, CloudDot } }, CloudText },
            },
        }.Themed("MatButton.Ghost");
        CloudStatus.Click += (_, _) => ShowSettings(SettingsPage.CloudTab);
        Sidebar.Foot = new StackPanel { Spacing = 10, Margin = new Thickness(0, 12, 0, 10), Children = { CloudStatus } };
    }

    private void ApplySidebar()
    {
        var folded = IsSidebarCollapsed;
        CloudText.IsVisible = !folded;
        CloudStatus.HorizontalContentAlignment = folded ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        Sidebar.UpdateVersion = UpdateService.LastResult is { IsUpdateAvailable: true, Manifest: { } manifest } ? manifest.Version : null;
        RefreshCloudStatus();
    }

    private void RefreshCloudStatus()
    {
        var cloud = SettingsService.Get().Cloud;
        var status = SyncService.Status;
        (CloudText.Text, var dot) = status.State switch
        {
            CloudState.Online => (F("Synchronisiert · {0}", "Synced · {0}", cloud.UserName), "Mat.Success"),
            CloudState.Syncing => (T("Synchronisiere …", "Syncing …"), "Mat.Accent"),
            CloudState.Connecting => (T("Verbinde …", "Connecting …"), "Mat.Accent"),
            CloudState.Offline => (T("Cloud nicht erreichbar", "Cloud not reachable"), "Mat.Warning"),
            CloudState.SignedOut => (T("Abgemeldet – neu anmelden", "Signed out – sign in again"), "Mat.Danger"),
            _ => cloud.IsConnected ? (T("Cloud verbunden", "Cloud connected"), "Mat.Success") : (T("Mit MatCloud verbinden", "Connect to MatCloud"), (string?)null),
        };
        CloudDot.IsVisible = dot is not null;
        if (dot is not null)
        {
            CloudDot.Use(Shape.FillProperty, dot);
        }

        var tip = status.LastSync is { } last ? F("{0} (zuletzt {1:HH:mm:ss})", "{0} (last {1:T})", status.Message, last) : status.Message;
        ToolTip.SetTip(CloudStatus, IsSidebarCollapsed ? $"{CloudText.Text}\n{tip}" : tip);
        AutomationProperties.SetName(CloudStatus, CloudText.Text);
    }
}

/// <summary>A page of the window: shown again (switching to it, F5, back from the tray) it reads what it shows anew.</summary>
public interface IFlashPage
{
    void Refresh();
}
