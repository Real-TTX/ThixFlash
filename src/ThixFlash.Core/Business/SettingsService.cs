using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Business;

/// <summary>
/// Reading and changing the settings of this computer. Every change is checked here (values, policy) before it is
/// saved; the UI only offers. <see cref="Changed"/> tells the app (theme, drives, tray) what is new.
/// </summary>
public static class SettingsService
{
    /// <summary>How many recent images the write page offers.</summary>
    public const int RecentImageCount = 8;

    /// <summary>Raised after every saved change (any thread).</summary>
    public static event EventHandler<AppSettings>? Changed;

    public static AppSettings Get() => SettingsStore.Read();

    /// <summary>Changes general settings (not the cloud connection: <see cref="SyncService"/>; not the secrets: <see cref="SecretService"/>).</summary>
    public static AppSettings Update(Func<AppSettings, AppSettings> change)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var current = SettingsStore.Read();
        var changed = change(current);
        var next = changed with
        {
            Cloud = current.Cloud,
            ProtectedSecrets = current.ProtectedSecrets,
            ProfileImages = current.ProfileImages,
            ProfileFiles = current.ProfileFiles,
            RecentImages = current.RecentImages,
            RaspberryPi = current.RaspberryPi,
            ShowExternalDisks = changed.ShowExternalDisks && !AccessPolicy.AreExternalDisksDisabled,
        };
        Validate(next);
        return Save(_ => next);
    }

    private static readonly HashSet<string> WindowModes = new(StringComparer.Ordinal) { "Normal", "Maximized", "FullScreen" };

    /// <summary>Things the app remembers by itself (window place, size and mode, menu): no configuration lock.</summary>
    public static AppSettings Remember(Func<AppSettings, AppSettings> change)
    {
        var current = SettingsStore.Read();
        var next = change(current);
        return Save(_ => current with
        {
            WindowWidth = Math.Clamp(next.WindowWidth, 720, 4000),
            WindowHeight = Math.Clamp(next.WindowHeight, 480, 3000),
            WindowX = next.WindowX,
            WindowY = next.WindowY,
            WindowMode = WindowModes.Contains(next.WindowMode) ? next.WindowMode : "Normal",
            IsSidebarCollapsed = next.IsSidebarCollapsed,
        });
    }

    /// <summary>An image was chosen: it goes to the top of the recent images (without double entries).</summary>
    public static void RememberImage(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var full = Path.GetFullPath(path);
        Save(settings => settings with
        {
            RecentImages = new[] { full }.Concat(settings.RecentImages.Where(other => !string.Equals(other, full, StringComparison.OrdinalIgnoreCase)))
                .Take(RecentImageCount).ToList(),
        });
    }

    /// <summary>The Raspberry Pi setup of the last card (only <see cref="RaspberryPiService"/>).</summary>
    internal static AppSettings RememberRaspberryPi(RaspberryPiOptions options) => Save(settings => settings with { RaspberryPi = options });

    /// <summary>The recent images that are still there.</summary>
    public static IReadOnlyList<string> RecentImages() => Get().RecentImages.Where(File.Exists).ToList();

    /// <summary>The folder for downloads (the setting, or the Downloads folder of the user).</summary>
    public static string DownloadFolder()
    {
        var folder = Get().DownloadFolder;
        return folder.Length > 0 ? folder : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    /// <summary>The folder for backups (the setting, or Documents/ThixFlash).</summary>
    public static string BackupFolder()
    {
        var folder = Get().BackupFolder;
        return folder.Length > 0 ? folder : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ThixFlash");
    }

    /// <summary>The cloud part (only <see cref="SyncService"/>).</summary>
    internal static AppSettings UpdateCloud(Func<CloudSettings, CloudSettings> change) =>
        Save(settings => settings with { Cloud = change(settings.Cloud) });

    /// <summary>The protected secrets (only <see cref="SecretService"/>).</summary>
    internal static AppSettings UpdateSecrets(Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>> change) =>
        Save(settings => settings with { ProtectedSecrets = change(settings.ProtectedSecrets) });

    /// <summary>The paths of the profiles on this device (only <see cref="ProfileService"/>): no configuration lock, like the secrets.</summary>
    internal static AppSettings UpdateProfilePaths(
        Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>> images,
        Func<IReadOnlyDictionary<string, IReadOnlyList<InjectedFile>>, IReadOnlyDictionary<string, IReadOnlyList<InjectedFile>>> files) =>
        Save(settings => settings with { ProfileImages = images(settings.ProfileImages), ProfileFiles = files(settings.ProfileFiles) });

    private static AppSettings Save(Func<AppSettings, AppSettings> change)
    {
        var saved = SettingsStore.Update(change);
        Changed?.Invoke(null, saved);
        return saved;
    }

    private static void Validate(AppSettings settings)
    {
        if (!Enum.IsDefined(settings.Theme) || !Enum.IsDefined(settings.DefaultScheme) || !Enum.IsDefined(settings.DefaultBackupFormat))
        {
            throw new BusinessException(T("Diese Auswahl gibt es nicht.", "This choice does not exist."));
        }

        foreach (var (folder, field) in new[] { (settings.DownloadFolder, nameof(AppSettings.DownloadFolder)), (settings.BackupFolder, nameof(AppSettings.BackupFolder)) })
        {
            if (folder.Length > 0 && !Path.IsPathFullyQualified(folder))
            {
                throw new BusinessException(T("Bitte einen vollständigen Ordnerpfad angeben.", "Please enter a complete folder path."), field);
            }
        }
    }
}
