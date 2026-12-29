using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Infrastructure.Disks;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Business;

/// <summary>
/// The drives ThixFlash offers: the sticks and cards of this computer (and external disks when the setting says so, as Rufus' "USB-Festplatten
/// auflisten"), never the system or an internal disk. A watcher asks the system every few seconds and tells when a drive came or went.
/// </summary>
public static class DriveService
{
    private static readonly object Gate = new();
    private static IReadOnlyList<TargetDrive> _all = [];
    private static string _signature = "";
    private static CancellationTokenSource? _stop;

    /// <summary>A drive came, went or changed (any thread).</summary>
    public static event EventHandler? Changed;

    /// <summary>Tests and the snapshots: the drives instead of the system's.</summary>
    internal static Func<IReadOnlyList<TargetDrive>>? ListForTests { get; set; }

    /// <summary>Every drive of the system as seen last (also the internal ones: the worker checks against it).</summary>
    public static IReadOnlyList<TargetDrive> All => _all;

    /// <summary>The drives ThixFlash offers (sticks, cards; external disks when shown), as seen last.</summary>
    public static IReadOnlyList<TargetDrive> Offered => Filter(_all, SettingsService.Get().ShowExternalDisks);

    /// <summary>External disks that are there but hidden (the hint "Externe Festplatten anzeigen").</summary>
    public static int HiddenExternalDisks => _all.Count(drive => drive.IsExternalDisk && !drive.IsSystem) - Offered.Count(drive => drive.IsExternalDisk);

    /// <summary>Asks the system now (and raises <see cref="Changed"/> when something is different).</summary>
    public static IReadOnlyList<TargetDrive> Refresh()
    {
        var drives = ListAll();
        var signature = string.Join("|", drives.Select(drive => $"{drive.Id};{drive.Size};{drive.IsReadOnly};{drive.MountPoints};{drive.Labels}"));
        bool changed;
        lock (Gate)
        {
            changed = signature != _signature;
            _signature = signature;
            _all = drives;
        }

        if (changed)
        {
            Changed?.Invoke(null, EventArgs.Empty);
        }

        return Offered;
    }

    /// <summary>Every drive of the system (Windows: the physical drives, macOS: the physical disks of diskutil, Linux: those of lsblk).</summary>
    public static IReadOnlyList<TargetDrive> ListAll()
    {
        if (ListForTests is { } fake)
        {
            return fake();
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                return WindowsDisks.List();
            }

            if (OperatingSystem.IsMacOS())
            {
                return MacDisks.List();
            }

            if (OperatingSystem.IsLinux())
            {
                return LinuxDrives.List();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.Xml.XmlException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
        {
            Log.Warning($"Listing the drives failed: {exception.Message}");
        }

        return [];
    }

    public static TargetDrive? Find(string id) =>
        _all.FirstOrDefault(drive => string.Equals(drive.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? ListAll().FirstOrDefault(drive => string.Equals(drive.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The drives offered from a listing: no system, no internal disk; external disks only when wanted (and allowed).</summary>
    public static IReadOnlyList<TargetDrive> Filter(IEnumerable<TargetDrive> drives, bool showExternalDisks) =>
        drives.Where(drive => AccessGuard.IsPortable(drive) && (!drive.IsExternalDisk || (showExternalDisks && !AccessPolicy.AreExternalDisksDisabled)))
            .OrderBy(drive => drive.Number)
            .ToList();

    /// <summary>Starts the watcher (every 2 s on Windows, every 4 s on macOS, where diskutil is slower).</summary>
    public static void Start()
    {
        lock (Gate)
        {
            if (_stop is not null)
            {
                return;
            }

            _stop = new CancellationTokenSource();
        }

        var token = _stop.Token;
        var interval = TimeSpan.FromSeconds(OperatingSystem.IsMacOS() ? 4 : 2);
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                if (!FlashService.IsBusy)
                {
                    Refresh();
                }

                try
                {
                    await Task.Delay(interval, token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }, token);
    }

    public static void Stop()
    {
        lock (Gate)
        {
            _stop?.Cancel();
            _stop = null;
        }
    }

    /// <summary>Ejects a drive so it can be pulled out (Windows: "Auswerfen" of Explorer for its volumes; macOS: diskutil eject).</summary>
    public static async Task EjectAsync(string id)
    {
        var drive = Find(id) ?? throw new BusinessException(T("Das Laufwerk ist nicht mehr da.", "The drive is no longer there."));
        if (!AccessGuard.IsPortable(drive) || drive.IsFile)
        {
            throw new BusinessException(T("Dieses Laufwerk wirft ThixFlash nicht aus.", "ThixFlash does not eject this drive."));
        }

        ProcessResult result;
        if (OperatingSystem.IsWindows())
        {
            var letters = drive.Volumes.Select(volume => volume.MountPoint).Where(point => point.Length == 2 && point[1] == ':').ToList();
            if (letters.Count == 0)
            {
                throw new BusinessException(T("Das Laufwerk hat keinen Laufwerksbuchstaben – Windows kann es nicht auswerfen. Es kann einfach abgezogen werden.",
                    "The drive has no drive letter – Windows cannot eject it. You can simply unplug it."));
            }

            var script = string.Join("; ", letters.Select(letter => $"(New-Object -ComObject Shell.Application).Namespace(17).ParseName('{letter}').InvokeVerb('Eject')"));
            result = await ProcessRunner.RunAsync("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", script]);
        }
        else if (OperatingSystem.IsLinux())
        {
            var problem = await Task.Run(() => LinuxDisks.List().FirstOrDefault(disk => disk.Id == drive.Id) is { } disk ? LinuxDisks.Eject(disk) : null);
            if (problem is not null)
            {
                throw new BusinessException(F("Das Auswerfen hat nicht geklappt: {0}", "Ejecting did not work: {0}", problem));
            }

            await Task.Delay(800);
            Refresh();
            return;
        }
        else
        {
            result = await ProcessRunner.RunAsync("/usr/sbin/diskutil", ["eject", drive.Id]);
        }

        if (!result.Succeeded)
        {
            throw new BusinessException(F("Das Auswerfen hat nicht geklappt: {0}", "Ejecting did not work: {0}", result.Message));
        }

        await Task.Delay(800);
        Refresh();
    }
}
