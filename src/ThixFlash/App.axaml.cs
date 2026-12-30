using System.Net.NetworkInformation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using MatDesktop;
using ThixFlash.Core.Business;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;
using TrayIcon = ThixFlash.Tray.TrayIcon;

namespace ThixFlash;

/// <summary>
/// Start-up and end of ThixFlash.
///  - Windows: the published ThixFlash.exe is also its setup (RunSetupIfRequested).
///  - The look is MatDesktop's theme with ThixFlash's accent (DESK-02).
///  - One instance per user and data folder (MatSingleInstance, DESK-05): a second start opens the window of the first one.
///  - "--autostart" (sign-in) and "--tray" (after an update) start hidden in the tray / menu bar – only with "Anwendung ins Tray minimieren"
///    (TrayBehavior), else the window shows. After an update asked for in the window (or with the window open) the window shows again
///    (UpdateService.TakeShowWindowAfterUpdate).
///  - "Anwendung ins Tray minimieren" off: no tray icon, closing the window ends ThixFlash like "Beenden" (MainWindow.ExitRequested).
/// </summary>
public partial class App : Application
{
    public const string TrayArgument = "--tray";

    /// <summary>ThixFlash's accent (IDENT-01, the colour of its icon, Matthix.Apps docs/ICONS.md): MatDesktop derives every accent token of light and dark from it.</summary>
    public const string Accent = "#475569";

    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private MatSingleInstance? _instance;
    private TrayIcon? _trayIcon;
    private MainWindow? _mainWindow;
    private bool _isExiting;

    /// <summary>The program file; the autostart entry points to it.</summary>
    public static string ExecutablePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "ThixFlash");

    public static App Instance => (App)Current!;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        // German or English (the system, or the setting Language): MatDesktop's texts, the windows and the core library follow this one choice.
        ApplyLanguage(LanguageForTests ?? SettingsService.Get().Language);
        // the icon of every window (MatWindow.DefaultIcon): the main window, the dialogs, the setup
        MatTheme.Install(this, new MatThemeOptions(Accent) { Icon = Ui.AppIcon });
        // the menu of the program on macOS (instead of "About Avalonia"): Über ThixFlash = the About page, Einstellungen … = the settings page, ThixFlash beenden = the tray's Beenden (asks while a job runs)
        MatAppMenu.Install(this, "ThixFlash",
            about: () => ShowMainWindow(window => window.ShowAbout()),
            settings: () => ShowMainWindow(window => window.ShowSettings()),
            quit: () => _ = RequestExitAsync());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return;
        }

        _desktop = desktop;
        var args = desktop.Args ?? [];

        var selfTest = Array.IndexOf(args, SelfTest.Argument);
        if (selfTest >= 0)
        {
            var report = selfTest + 1 < args.Length ? args[selfTest + 1] : Path.Combine(AppPaths.DataDirectory, "self-test.txt");
            Dispatcher.UIThread.Post(async () => EndProcess(await SelfTest.RunAsync(report)));
            return;
        }

        if (RunSetupIfRequested(args))
        {
            return;
        }

        if (!TakeSingleInstance())
        {
            EndProcess(0);
            return;
        }

        _ = StartAsync(args);
    }

    /// <summary>On Linux a closed keyring asks for its password first; everywhere else this starts at once.</summary>
    private async Task StartAsync(string[] args)
    {
        await SecretService.UnlockAsync();
        Start(args);
    }

    /// <summary>The main window (null during setup).</summary>
    public MainWindow? MainWindow => _mainWindow;

    /// <summary>The main window is on the screen (not only in the tray).</summary>
    public bool IsMainWindowShown => _mainWindow is { IsVisible: true };

    /// <summary>
    /// Ends the process through the main loop. Shutting down straight from OnFrameworkInitializationCompleted (update,
    /// quiet uninstall, second instance) throws "Dispatcher shut down" because the loop has not started yet.
    /// </summary>
    private void EndProcess(int exitCode) => Dispatcher.UIThread.Post(() => _desktop?.Shutdown(exitCode));

    /// <summary>Installed by MatLauncher: its sign-in at MatCloud goes along (in the background; a cloud that does not answer changes nothing).</summary>
    private async Task ConnectFromLauncherAsync()
    {
        if (await Task.Run(() => SyncService.ConnectFromLauncherAsync()) is { } account)
        {
            Ui.Post(() => _trayIcon?.ShowNotification(T("Mit der MatCloud verbunden", "Connected to MatCloud"),
                F("ThixFlash gleicht deine Profile jetzt mit der MatCloud ab (Konto {0}, angemeldet von MatLauncher).", "ThixFlash now syncs your profiles with MatCloud (account {0}, signed in by MatLauncher).", account)));
        }
    }

    private void Start(string[] args)
    {
        Dispatcher.UIThread.UnhandledException += OnUnhandledException;
        ReleaseAtExitOf(_desktop!);
        UiWatchdog.Start();
        Log.Info($"ThixFlash {AppInfo.Version} starting on {UpdateService.PlatformKey} ({string.Join(' ', args)})");

        ApplyTheme(SettingsService.Get().Theme);
        SettingsService.Changed += (_, settings) => Ui.Post(() => ApplyTheme(settings.Theme));

        _mainWindow = new MainWindow();
        _mainWindow.ExitRequested += (_, _) => Dispatcher.UIThread.Post(() => _ = RequestExitAsync());
        _trayIcon = new TrayIcon(this);
        // "Anwendung ins Tray minimieren": the icon only while it is on (Einstellungen › Allgemein changes it at once)
        TrayBehavior.ApplyTrayIcon();
        SettingsService.Changed += (_, _) => Ui.Post(TrayBehavior.ApplyTrayIcon);

        SyncService.Start();
        DriveService.Start();
        _ = Task.Run(DriveService.Refresh);
        _ = ConnectFromLauncherAsync();
        FlashService.Finished += OnJobFinished;

        // After an update asked for in the window (or with the window open) the window comes back, even though the restart says "--tray".
        // Without the tray a start in the background would leave nothing to see: then the window shows.
        var startHidden = (args.Contains(TrayArgument) || args.Contains(AutostartService.StartupArgument)) && !UpdateService.TakeShowWindowAfterUpdate()
                          && TrayBehavior.MinimizeToTray;
        if (!startHidden)
        {
            _mainWindow.ShowFromTray();
        }

        // Crashed or hung last time: say so, with the report.
        Dispatcher.UIThread.Post(() => Dialogs.ProblemReportDialog.ShowUnseen(), DispatcherPriority.Background);

        // macOS: opening the app again (Finder, Spotlight, Dock) shows the window.
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
        {
            activatable.Activated += (_, activation) =>
            {
                if (activation.Kind == ActivationKind.Reopen)
                {
                    ShowMainWindow();
                }
            };
        }

        UpdateCoordinator.Checked += (_, result) =>
        {
            _trayIcon?.SetUpdateAvailable(result.IsUpdateAvailable);
            if (result is { IsUpdateAvailable: true, Manifest: { } manifest } && (!SettingsService.Get().InstallUpdatesAutomatically || !UpdateService.MayInstallAutomatically(manifest)))
            {
                _trayIcon?.ShowNotification(T("Update verfügbar", "Update available"), F("ThixFlash {0} kann installiert werden (Einstellungen › Updates).", "ThixFlash {0} can be installed (Settings › Updates).", manifest.Version));
            }
        };
        UpdateCoordinator.Start();

        // After sleep, a network change or a new Wi-Fi the cloud is asked at once.
        NetworkChange.NetworkAvailabilityChanged += (_, availability) =>
        {
            if (availability.IsAvailable)
            {
                SyncService.Kick();
            }
        };
        NetworkChange.NetworkAddressChanged += (_, _) =>
        {
            SyncService.Kick();
        };

        SyncService.StatusChanged += (_, status) =>
        {
            if (status.State == CloudState.SignedOut)
            {
                Ui.Post(() => _trayIcon?.ShowNotification("MatCloud", status.Message, isWarning: true));
            }
        };
    }

    /// <summary>
    /// A job ended (TRAY-04): a notification when the window is not in front – the person may be elsewhere while a stick is written for minutes.
    /// In front, the page shows the result itself.
    /// </summary>
    private void OnJobFinished(object? sender, Core.Business.JobOutcome outcome) => Ui.Post(() =>
    {
        if (!SettingsService.Get().NotifyWhenDone || (_mainWindow is { IsVisible: true, IsActive: true }))
        {
            return;
        }

        var (job, result) = (outcome.Job, outcome.Result);
        var title = result.Success ? job.Kind switch
        {
            JobKind.Backup => T("Sicherung fertig", "Backup done"),
            JobKind.Format => T("Formatiert", "Formatted"),
            _ => T("Stick fertig", "Stick done"),
        } : result.Cancelled ? T("Abgebrochen", "Canceled") : T("Fehlgeschlagen", "Failed");
        _trayIcon?.ShowNotification(title, $"{Texts.JobTitle(job)}: {result.Message}", isWarning: !result.Success, navigate: window => window.ShowJob(job));
    });

    /// <summary>
    /// "Beenden" from the tray or the menu – and closing the window with "Anwendung ins Tray minimieren" off: while a job runs it asks first –
    /// ending cancels the job and leaves a half-written drive.
    /// </summary>
    public async Task RequestExitAsync()
    {
        if (FlashService.Current is { } job)
        {
            if (!await Dialogs.ConfirmDialog.AskAsync(_mainWindow is { IsVisible: true } ? _mainWindow : null, T("Auftrag abbrechen und beenden?", "Cancel the job and quit?"),
                    F("„{0}“ läuft noch. Beenden bricht ihn ab – das Laufwerk muss danach neu beschrieben werden.", "“{0}” is still running. Quitting cancels it – the drive has to be written again afterwards.", Texts.JobTitle(job)),
                    T("Abbrechen und beenden", "Cancel and quit"), isDestructive: true))
            {
                return;
            }

            FlashService.Cancel();
            for (var wait = 0; wait < 100 && FlashService.IsBusy; wait++)
            {
                await Task.Delay(100);
            }
        }

        ExitApplication();
    }

    /// <summary>A notification of ThixFlash (a click opens the window).</summary>
    public void Notify(string title, string text, bool isWarning = false, Action<MainWindow>? navigate = null) =>
        _trayIcon?.ShowNotification(title, text, isWarning, navigate);

    /// <summary>Opens the main window (tray, second start, Dock) and optionally navigates.</summary>
    public void ShowMainWindow(Action<MainWindow>? navigate = null)
    {
        if (_mainWindow is null || _isExiting)
        {
            return;
        }

        _mainWindow.ShowFromTray();
        navigate?.Invoke(_mainWindow);
    }

    /// <summary>The setting "Erscheinungsbild": Wie das System, Hell, Dunkel (DESK-02).</summary>
    public static void ApplyTheme(ThemeChoice theme) => MatTheme.SetAppearance(theme switch
    {
        ThemeChoice.Light => MatAppearance.Light,
        ThemeChoice.Dark => MatAppearance.Dark,
        _ => MatAppearance.System,
    });

    /// <summary>The language the tests run in, whatever the system and the settings say (set before the test app starts; else an English runner of CI starts the app in English).</summary>
    internal static string? LanguageForTests { get; set; }

    /// <summary>Sets the language of the process (null = the system); at the start, and in the tests and the snapshots.</summary>
    public static string ApplyLanguage(string? setting) => MatLanguage.Apply(setting);

    /// <summary>"Jetzt neu starten" of the setting Language: a new process waits for this one, which ends as Beenden does.</summary>
    public void Restart()
    {
        if (MatRestart.Start())
        {
            ExitApplication();
        }
    }

    /// <summary>
    /// Ends the application (<paramref name="forUpdate"/>: the update of the window or the automatic one, the setup that asks a running
    /// ThixFlash to end). A running job is cancelled: the elevated worker sees the pipe close and stops.
    /// </summary>
    public void ExitApplication(bool forUpdate = false)
    {
        if (_isExiting)
        {
            return;
        }

        Release(forUpdate);
        _desktop?.Shutdown(0);
    }

    /// <summary>Logging off, a restart of the computer and "Beenden" in the Dock end ThixFlash without <see cref="ExitApplication"/>: what it holds goes there too.</summary>
    internal void ReleaseAtExitOf(IControlledApplicationLifetime lifetime) => lifetime.Exit += (_, _) => Release();

    private void Release(bool forUpdate = false)
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;
        UiWatchdog.Stop();
        Log.Info(forUpdate ? "ThixFlash exiting for an update" : "ThixFlash exiting");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        void Step(string name, Action action)
        {
            var started = watch.ElapsedMilliseconds;
            action();
            if (watch.ElapsedMilliseconds - started > 300)
            {
                Log.Warning($"Exit step {name} took {watch.ElapsedMilliseconds - started} ms");
            }
        }

        Step("drives", DriveService.Stop);
        Step("sync", SyncService.Stop);
        Step("tray icon", () => _trayIcon?.Dispose());
        if (_mainWindow is not null)
        {
            _mainWindow.IsExiting = true;
            Step("main window", _mainWindow.Close);
        }

        FlashService.Cancel();
        Step("database", FlashStore.Close);
        _instance?.Dispose();
        Log.Info($"ThixFlash ended after {watch.ElapsedMilliseconds} ms");
    }

    /// <summary>
    /// The command line of SETUP-05 with the install options of SETUP-08 (InstallerOptions; a wrong value: exit code 2).
    /// Windows: the published ThixFlash.exe is its own setup (InstallService):
    ///  - "--uninstall" (from "Installierte Apps"): the uninstall assistant, or silently with "--quiet".
    ///  - "--quiet [options]" (MatLauncher, ThixInstall, an administrator): installs without a window; "--start" starts it in the tray.
    ///  - "--update [options]" (downloaded by the update check): installs itself silently and starts the installed ThixFlash in the tray.
    ///  - started anywhere else than the program folder (e.g. from Downloads): the setup assistant.
    /// Both systems: "--configure [options]" applies the options to the installed ThixFlash and ends (macOS: MatLauncher calls
    /// it after it copied the bundle). A development build (not single-file) runs as the application otherwise.
    /// </summary>
    private bool RunSetupIfRequested(string[] args)
    {
        SetupRequest request;
        try
        {
            request = InstallerOptions.Parse(args);
        }
        catch (BusinessException exception)
        {
            Log.Warning($"Setup arguments refused: {exception.Message}");
            Console.Error.WriteLine(exception.Message);
            EndProcess(2);
            return true;
        }

        if (request.Action == SetupAction.Configure)
        {
            var executable = OperatingSystem.IsWindows() && File.Exists(InstallService.InstalledExecutable) ? InstallService.InstalledExecutable : ExecutablePath;
            InstallerOptions.Apply(request.Choices, executable, Log.Info);
            EndProcess(0);
            return true;
        }

        return OperatingSystem.IsWindows() && RunWindowsSetup(request);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private bool RunWindowsSetup(SetupRequest request)
    {
        if (request.Action == SetupAction.Uninstall)
        {
            if (request.Quiet)
            {
                if (InstallService.Uninstall(deleteUserData: false, Log.Info))
                {
                    InstallService.ScheduleProgramFolderRemoval();
                }

                EndProcess(0);
                return true;
            }

            Setup.ThixFlashSetup.Run(isUninstall: true, removeProgramFolder =>
            {
                if (removeProgramFolder)
                {
                    InstallService.ScheduleProgramFolderRemoval();
                }

                EndProcess(0);
            });
            return true;
        }

        if (request.Action is SetupAction.Install or SetupAction.Update)
        {
            var exitCode = 0;
            try
            {
                InstallService.Install(ExecutablePath, request.Choices, Log.Info);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
                                                  or System.Runtime.InteropServices.COMException or System.Security.SecurityException)
            {
                Log.Error(request.Action == SetupAction.Update ? "Update failed" : "Quiet install failed", exception);
                Console.Error.WriteLine(exception.Message);
                exitCode = 1;
            }

            // an update starts ThixFlash again in the tray; a quiet install only with "--start"
            if ((request.Action == SetupAction.Update || request.Start) && File.Exists(InstallService.InstalledExecutable))
            {
                InstallService.StartInstalled(TrayArgument);
            }

            EndProcess(exitCode);
            return true;
        }

#if SINGLE_FILE
        const bool isPublishedBuild = true;
#else
        const bool isPublishedBuild = false;
#endif
        if (isPublishedBuild && !InstallService.IsInstalledExecutable(ExecutablePath))
        {
            Setup.ThixFlashSetup.Run(isUninstall: false, _ => EndProcess(0));
            return true;
        }

        return false;
    }

    /// <summary>
    /// One instance per user and data folder (MatSingleInstance, DESK-05: a named mutex and a pipe, on macOS a lock file
    /// and a socket): a second start hands its arguments to the first one, which shows its window, and ends. A development
    /// run with its own THIXFLASH_DATA_DIR does not meet the installed one. On Windows the setup may also ask the running
    /// instance to end (ListenForExitSignal).
    /// </summary>
    private bool TakeSingleInstance()
    {
        _instance = new MatSingleInstance(AppInfo.ProductName, AppPaths.HasOverride ? AppPaths.DataDirectory : null);
        _instance.SecondStart += (_, _) => Ui.Post(() => ShowMainWindow());
        if (!_instance.TryClaim(_desktop?.Args ?? []))
        {
            Log.Info("ThixFlash runs already: its window was asked to show");
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            ListenForExitSignal();
        }

        return true;
    }

    /// <summary>
    /// The setup asks a running ThixFlash to end (install, update, uninstall); an update starts ThixFlash again afterwards.

    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void ListenForExitSignal()
    {
        if (AppPaths.HasOverride)
        {
            return; // a development run with its own data folder is none of the setup's business
        }

        var exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, InstallService.ExitSignalName);
        var listener = new Thread(() =>
        {
            exitSignal.WaitOne();
            Ui.Post(() =>
            {
                Log.Info("Setup asked ThixFlash to end");
                ExitApplication(forUpdate: true);
            });
        })
        {
            IsBackground = true,
            Name = "ThixFlash exit signal listener",
        };
        listener.Start();
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled error", e.Exception);
        e.Handled = true;
        if (e.Exception is BusinessException business)
        {
            _trayIcon?.ShowNotification("ThixFlash", business.Message, isWarning: true);
            return;
        }

        _trayIcon?.ShowNotification(T("Unerwarteter Fehler", "Unexpected error"), F("{0} – Details im Protokoll ({1}).", "{0} – details in the log ({1}).", e.Exception.Message, AppPaths.LogDirectory), isWarning: true);
    }
}
