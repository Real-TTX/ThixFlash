using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MatDesktop;
using ThixFlash.Core.Business;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;

namespace ThixFlash.Tray;

/// <summary>
/// The icon in the notification area (Windows) or the menu bar (macOS), with MatDesktop's tray (TRAY-01 … TRAY-04): the menu in the order of
/// every Mat tray – "ThixFlash 1.0.0", the state in words, "ThixFlash öffnen", ThixFlash's own items (a running job with "Abbrechen", the drives
/// plugged in, "Stick erstellen …", "Laufwerk sichern …"), "Einstellungen …", "Log-Ordner öffnen", "Update installieren …" while one waits,
/// "Beenden". The state is the dot of the icon: ready green, a job running amber.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const int DrivesInMenu = 6;

    private readonly App _app;
    private readonly MatTrayMenu _menu;
    private readonly MatTray _tray;
    private bool _updateAvailable;
    private int _refreshPosted;
    private int _lastPercent = -1;

    public TrayIcon(App app)
    {
        _app = app;
        _menu = new MatTrayMenu(AppInfo.ProductName, AppInfo.Version, () => _ = _app.RequestExitAsync())
        {
            Open = () => _app.ShowMainWindow(),
            Settings = () => _app.ShowMainWindow(window => window.ShowSettings()),
            LogFolder = () => Ui.OpenExternal(AppPaths.LogDirectory),
        };
        Update();
        _tray = new MatTray(app, _menu, Mark());
        _tray.MenuOpening += (_, _) => Update();
        DriveService.Changed += OnChanged;
        FlashService.Started += OnStarted;
        FlashService.Finished += OnFinished;
        FlashService.ProgressChanged += OnProgress;
    }

    /// <summary>The model of the menu (MatTray builds the menu from it).</summary>
    public MatTrayMenu Menu => _menu;

    /// <summary>The state of the tray: a running job waits (amber), else ready.</summary>
    public static MatState State => FlashService.IsBusy ? MatState.Waiting : MatState.Running;

    /// <summary>The mark the tray icons are drawn from: the logo on Windows, the template image (black on transparent) on macOS.</summary>
    public static Bitmap Mark(bool? template = null) =>
        new(AssetLoader.Open(new Uri((template ?? OperatingSystem.IsMacOS()) ? "avares://ThixFlash/Assets/tray-macos.png" : "avares://ThixFlash/Assets/logo-64.png")));

    public void SetUpdateAvailable(bool available)
    {
        _updateAvailable = available;
        Refresh();
    }

    /// <summary>A notification of ThixFlash's own (TRAY-04: a job ended, also with the window closed); a click opens the window.</summary>
    public void ShowNotification(string title, string text, bool isWarning = false, Action<MainWindow>? navigate = null) =>
        MatNotification.Show(title, text, isWarning, () => _app.ShowMainWindow(navigate));

    public void Dispose()
    {
        DriveService.Changed -= OnChanged;
        FlashService.Started -= OnStarted;
        FlashService.Finished -= OnFinished;
        FlashService.ProgressChanged -= OnProgress;
        _tray.Dispose();
    }

    private void OnChanged(object? sender, EventArgs e) => PostRefresh();

    private void OnStarted(object? sender, FlashJob job) => PostRefresh();

    private void OnFinished(object? sender, JobOutcome outcome)
    {
        _lastPercent = -1;
        PostRefresh();
    }

    /// <summary>The progress changes the tooltip only every whole percent (not five times a second).</summary>
    private void OnProgress(object? sender, JobProgress progress)
    {
        var percent = (int)(progress.Fraction * 100);
        if (percent != _lastPercent)
        {
            _lastPercent = percent;
            PostRefresh();
        }
    }

    /// <summary>Something changed (any thread): the menu and the icon follow, once for many changes in a row.</summary>
    private void PostRefresh()
    {
        if (Interlocked.Exchange(ref _refreshPosted, 1) == 1)
        {
            return;
        }

        Ui.Post(() =>
        {
            Interlocked.Exchange(ref _refreshPosted, 0);
            Refresh();
        });
    }

    private void Refresh()
    {
        Update();
        _tray.Refresh();
    }

    /// <summary>The model: the state, ThixFlash's own items and whether an update waits.</summary>
    private void Update()
    {
        _menu.State = State;
        var drives = DriveService.Offered;
        if (FlashService.Current is { } job)
        {
            var progress = FlashService.LastProgress;
            _menu.TooltipText = $"{Texts.JobTitle(job)}: {(progress is { Total: > 0 } ? $"{progress.Fraction:P0} – " : "")}{progress?.Message ?? T("Bereite vor …", "Preparing …")}";
        }
        else
        {
            _menu.TooltipText = drives.Count switch
            {
                0 => T("Bereit – kein Stick und keine Karte eingesteckt", "Ready – no stick and no card plugged in"),
                1 => F("Bereit – {0} ({1})", "Ready – {0} ({1})", drives[0].Name, Ui.FormatSize(drives[0].Size)),
                _ => F("Bereit – {0} Laufwerke eingesteckt", "Ready – {0} drives plugged in", drives.Count),
            };
        }

        _menu.InstallUpdate = _updateAvailable ? () => _app.ShowMainWindow(window => window.ShowSettings(Pages.SettingsPage.UpdatesTab)) : null;
        _menu.ClearOwn();
        if (FlashService.Current is { } running)
        {
            _menu.AddOwn($"{Texts.JobTitle(running)} …", () => _app.ShowMainWindow(window => window.ShowJob(running)));
            _menu.AddOwn(T("Abbrechen", "Cancel"), FlashService.Cancel);
            _menu.AddOwnSeparator();
        }

        foreach (var drive in drives.Take(DrivesInMenu))
        {
            var id = drive.Id;
            _menu.AddOwn($"{Short(drive.Name)} · {Ui.FormatSize(drive.Size)}{(drive.MountPoints.Length > 0 ? $" ({drive.MountPoints})" : "")}",
                () => _app.ShowMainWindow(window => window.ShowWrite(driveId: id)));
        }

        if (drives.Count > 0)
        {
            _menu.AddOwnSeparator();
        }

        _menu.AddOwn(T("Stick erstellen …", "Create stick …"), () => _app.ShowMainWindow(window => window.ShowWrite()), enabled: !FlashService.IsBusy);
        _menu.AddOwn(T("Laufwerk sichern …", "Back up drive …"), () => _app.ShowMainWindow(window => window.ShowBackups(newBackup: true)), enabled: !FlashService.IsBusy);
    }

    private static string Short(string title) => title.Length <= 36 ? title : title[..35] + "…";
}
