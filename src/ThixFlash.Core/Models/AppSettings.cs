namespace ThixFlash.Core.Models;

public enum ThemeChoice
{
    System = 0,
    Light = 1,
    Dark = 2,
}

/// <summary>The settings of this computer (settings.json). Only <see cref="Business.SettingsService"/> writes them.</summary>
public sealed record AppSettings
{
    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    /// <summary>The setting "Sprache": null = like the system, "de" or "en" (MatDesktop's MatLanguage; takes effect at the next start).</summary>
    public string? Language { get; init; }

    // ---- Writing ----------------------------------------------------------------------------------------------------

    /// <summary>Read everything back after writing and compare (slower, but a broken stick shows at once).</summary>
    public bool VerifyAfterWriting { get; init; } = true;

    /// <summary>Eject the drive when a job is done.</summary>
    public bool EjectWhenDone { get; init; }

    /// <summary>Also list fixed disks on an external bus (USB hard disks and SSDs) – like Rufus' "USB-Festplatten auflisten".</summary>
    public bool ShowExternalDisks { get; init; }

    /// <summary>The partition scheme of new setup sticks.</summary>
    public PartitionScheme DefaultScheme { get; init; } = PartitionScheme.Gpt;

    /// <summary>Where downloaded images go (empty: the Downloads folder).</summary>
    public string DownloadFolder { get; init; } = "";

    /// <summary>Where backups go (empty: Documents/ThixFlash).</summary>
    public string BackupFolder { get; init; } = "";

    /// <summary>The file a new backup becomes.</summary>
    public BackupFormat DefaultBackupFormat { get; init; } = BackupFormat.ImgGz;

    /// <summary>A notification when a job is done (also when the window is closed, TRAY-04).</summary>
    public bool NotifyWhenDone { get; init; } = true;

    // ---- Updates --------------------------------------------------------------------------------------------------

    public bool CheckForUpdates { get; init; } = true;

    /// <summary>Full auto update: install new versions without asking (on by default, the setup offers it). Never while a job runs.</summary>
    public bool InstallUpdatesAutomatically { get; init; } = true;

    /// <summary>
    /// "Anwendung ins Tray minimieren" (installer.json, Einstellungen › Allgemein): on, the icon in the tray (macOS: the menu bar, in the Dock
    /// only while the window is open) and closing the window only hides it; off, no tray icon, closing the window ends ThixFlash and a start
    /// in the background shows the window. Off by default: ThixFlash is an ordinary program, opened for a stick and closed again.
    /// </summary>
    public bool MinimizeToTray { get; init; }

    // ---- Remembered -----------------------------------------------------------------------------------------------

    /// <summary>The normal size of the main window (device-independent pixels; also while it is maximised: the size it goes back to).</summary>
    public double WindowWidth { get; init; } = 1180;

    public double WindowHeight { get; init; } = 820;

    /// <summary>
    /// Where the main window was: its top left corner in the units of the desktop (MatDesktop's MatWindowPlacement), null when it was never
    /// placed (it starts centred). At the start MatDesktop checks it against the screens connected now.
    /// </summary>
    public int? WindowX { get; init; }

    public int? WindowY { get; init; }

    /// <summary>How the main window was shown: Normal, Maximized or FullScreen (MatWindowMode; it starts so again).</summary>
    public string WindowMode { get; init; } = "Normal";

    /// <summary>The menu at the left of the main window is folded to its icons.</summary>
    public bool IsSidebarCollapsed { get; init; }

    /// <summary>The images chosen last (newest first): the write page offers them again.</summary>
    public IReadOnlyList<string> RecentImages { get; init; } = [];

    /// <summary>The Raspberry Pi setup of the last card: the write page offers it again (its passwords are in <see cref="ProtectedSecrets"/>).</summary>
    public RaspberryPiOptions? RaspberryPi { get; init; }

    /// <summary>The secrets of this device (the passwords of Raspberry Pi setups), protected for this user (Windows DPAPI; macOS: the Keychain, here empty).</summary>
    public IReadOnlyDictionary<string, string> ProtectedSecrets { get; init; } = new Dictionary<string, string>();

    /// <summary>The image file of each profile on this device (key: the profile's id). Paths of this device: never part of the synced record.</summary>
    public IReadOnlyDictionary<string, string> ProfileImages { get; init; } = new Dictionary<string, string>();

    /// <summary>The files and folders of this computer each profile takes along (key: the profile's id).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<InjectedFile>> ProfileFiles { get; init; } = new Dictionary<string, IReadOnlyList<InjectedFile>>();

    public CloudSettings Cloud { get; init; } = new();
}

/// <summary>The connection to MatCloud. The device token is stored protected (DPAPI / Keychain), not in here.</summary>
public sealed record CloudSettings
{
    /// <summary>The address of the cloud, e.g. https://cloud.example.com. Empty = not connected.</summary>
    public string ServerUrl { get; init; } = "";

    public string UserName { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string DeviceName { get; init; } = "";

    public long DeviceId { get; init; }

    /// <summary>The highest revision of the account this computer has applied.</summary>
    public long LastRevision { get; init; }

    /// <summary>The device token, protected for this user (Windows DPAPI); on macOS it lives in the Keychain.</summary>
    public string ProtectedToken { get; init; } = "";

    public bool IsConnected => ServerUrl.Length > 0 && DeviceId > 0;
}
