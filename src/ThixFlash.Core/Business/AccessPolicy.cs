using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Business;

/// <summary>
/// The permission checks of the business layer. Every service calls them itself before it changes something, whatever
/// the UI shows or hides.
///
/// An administrator can restrict ThixFlash with machine policies (value 1 / true):
///   Windows: HKLM\SOFTWARE\Policies\ThixFlash (DWORD)
///   macOS:   a configuration profile for the domain info.schmoldt.thixflash (/Library/Managed Preferences)
/// Policies:
///   LockConfiguration   the settings are read-only (writing stays possible)
///   DisableCloud        no connection to MatCloud (nothing leaves the computer)
///   DisableUpdates      no update check, no update installation
///   DisableWriting      no drive is written or formatted (backups stay possible)
///   DisableBackups      no drive is read into an image file
///   DisableExternalDisks  only sticks and cards: no external hard disk is listed or written
///   DisableDownloads    no image is downloaded from the catalog
/// </summary>
public static class AccessPolicy
{
    public const string MacPolicyDomain = "info.schmoldt.thixflash";

    private const string PolicyKeyPath = @"SOFTWARE\Policies\ThixFlash";

    private static readonly string MacPolicyFile = $"/Library/Managed Preferences/{MacPolicyDomain}.plist";

    private static Func<string, bool> _readPolicy = ReadMachinePolicy;

    private static (DateTime Written, Dictionary<string, bool> Values) _macPolicies = (DateTime.MinValue, []);

    public static bool IsConfigurationLocked => _readPolicy("LockConfiguration");

    public static bool IsCloudDisabled => _readPolicy("DisableCloud");

    public static bool AreUpdatesDisabled => _readPolicy("DisableUpdates");

    public static bool IsWritingDisabled => _readPolicy("DisableWriting");

    public static bool AreBackupsDisabled => _readPolicy("DisableBackups");

    public static bool AreExternalDisksDisabled => _readPolicy("DisableExternalDisks");

    public static bool AreDownloadsDisabled => _readPolicy("DisableDownloads");

    public static void EnsureConfigurationEditable()
    {
        if (IsConfigurationLocked)
        {
            throw new BusinessException(T("Die Einstellungen wurden von einem Administrator gesperrt (Richtlinie LockConfiguration).",
                "The settings have been locked by an administrator (policy LockConfiguration)."));
        }
    }

    public static void EnsureCloudAllowed()
    {
        if (IsCloudDisabled)
        {
            throw new BusinessException(T("Die Cloud-Synchronisierung wurde von einem Administrator deaktiviert (Richtlinie DisableCloud).",
                "Cloud sync has been turned off by an administrator (policy DisableCloud)."));
        }
    }

    public static void EnsureUpdatesAllowed()
    {
        if (AreUpdatesDisabled)
        {
            throw new BusinessException(T("Updates wurden von einem Administrator deaktiviert (Richtlinie DisableUpdates).",
                "Updates have been turned off by an administrator (policy DisableUpdates)."));
        }
    }

    public static void EnsureWritingAllowed()
    {
        if (IsWritingDisabled)
        {
            throw new BusinessException(T("Das Beschreiben und Formatieren von Laufwerken wurde von einem Administrator gesperrt (Richtlinie DisableWriting).",
                "Writing to and formatting drives has been blocked by an administrator (policy DisableWriting)."));
        }
    }

    public static void EnsureBackupsAllowed()
    {
        if (AreBackupsDisabled)
        {
            throw new BusinessException(T("Sicherungen von Laufwerken wurden von einem Administrator gesperrt (Richtlinie DisableBackups).",
                "Backups of drives have been blocked by an administrator (policy DisableBackups)."));
        }
    }

    public static void EnsureDownloadsAllowed()
    {
        if (AreDownloadsDisabled)
        {
            throw new BusinessException(T("Downloads aus dem Katalog wurden von einem Administrator gesperrt (Richtlinie DisableDownloads).",
                "Downloads from the catalog have been blocked by an administrator (policy DisableDownloads)."));
        }
    }

    /// <summary>Tests replace the registry with their own answers.</summary>
    internal static void UsePolicyReaderForTests(Func<string, bool>? reader) => _readPolicy = reader ?? ReadMachinePolicy;

    private static bool ReadMachinePolicy(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return ReadWindowsPolicy(name);
        }

        return OperatingSystem.IsMacOS() && ReadMacPolicies().GetValueOrDefault(name);
    }

    [SupportedOSPlatform("windows")]
    private static bool ReadWindowsPolicy(string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(PolicyKeyPath);
        return key?.GetValue(name) is int value && value == 1;
    }

    /// <summary>The managed preferences are a (binary) plist; plutil turns it into JSON. Read again only after a change.</summary>
    private static Dictionary<string, bool> ReadMacPolicies()
    {
        var written = File.Exists(MacPolicyFile) ? File.GetLastWriteTimeUtc(MacPolicyFile) : DateTime.MinValue;
        if (written == _macPolicies.Written)
        {
            return _macPolicies.Values;
        }

        var values = new Dictionary<string, bool>();
        if (written != DateTime.MinValue)
        {
            try
            {
                var startInfo = new ProcessStartInfo("/usr/bin/plutil") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var argument in new[] { "-convert", "json", "-o", "-", MacPolicyFile })
                {
                    startInfo.ArgumentList.Add(argument);
                }

                using var process = Process.Start(startInfo)!;
                var json = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                using var document = JsonDocument.Parse(json);
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    values[property.Name] = property.Value.ValueKind == JsonValueKind.True ||
                                            (property.Value.ValueKind == JsonValueKind.Number && property.Value.GetInt32() == 1);
                }
            }
            catch (Exception exception) when (exception is IOException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Log.Warning($"Could not read the policies in {MacPolicyFile}: {exception.Message}");
            }
        }

        _macPolicies = (written, values);
        return values;
    }
}
