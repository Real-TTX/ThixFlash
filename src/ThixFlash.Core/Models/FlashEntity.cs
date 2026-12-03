using System.Text.Json.Serialization;

namespace ThixFlash.Core.Models;

/// <summary>Whether a row still has to go to the cloud.</summary>
public enum SyncState
{
    Synced = 0,
    Pending = 1,

    /// <summary>The cloud refused it (or the kind never goes there): it stays on this computer only.</summary>
    LocalOnly = 2,
}

/// <summary>
/// Everything ThixFlash keeps of its own (profiles, the history): one row in the store (FlashStore); a profile is also one item in the general
/// sync of MatCloud. The JSON of a record is what the store keeps and what the cloud gets; <see cref="SyncState"/> is local only. Secrets never
/// live in a record: they stay on the device (<see cref="Business.SecretService"/>).
/// </summary>
public abstract record FlashEntity
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public DateTimeOffset CreateDate { get; init; }

    /// <summary>The last change (the cloud: the last writer wins by this).</summary>
    public DateTimeOffset UpdateDate { get; init; }

    [JsonIgnore]
    public SyncState SyncState { get; init; }
}

/// <summary>
/// A profile: a stick "as I always make it" – the image (its name and, on each device, its file), how it is written, the Windows options, the
/// Raspberry Pi setup and own files. Synced through the cloud; the passwords of the Raspberry Pi setup and the paths of this computer stay here.
/// </summary>
public sealed record Profile : FlashEntity
{
    public string Name { get; init; } = "";

    public string Description { get; init; } = "";

    /// <summary>The file name of the image ("ubuntu-24.04.1-desktop-amd64.iso"): a device without the file shows which one is meant.</summary>
    public string ImageName { get; init; } = "";

    /// <summary>Where the image can be downloaded (a Raspberry Pi OS of the catalog, an own address); empty: none.</summary>
    public string ImageUrl { get; init; } = "";

    /// <summary>The image file on this computer (a path of this device: AppSettings.ProfileImages, never in the synced record).</summary>
    [JsonIgnore]
    public string ImagePath { get; init; } = "";

    /// <summary>How it is written (null: what ThixFlash suggests for the image).</summary>
    public WriteMode? Mode { get; init; }

    public PartitionScheme Scheme { get; init; }

    public string VolumeLabel { get; init; } = "";

    public bool Verify { get; init; } = true;

    public bool Eject { get; init; }

    public bool BiosBoot { get; init; }

    public WindowsSetupOptions Windows { get; init; } = new();

    public RaspberryPiOptions RaspberryPi { get; init; } = new();

    public UnraidOptions Unraid { get; init; } = new();

    /// <summary>Small files carried in the profile (synced: every device has them).</summary>
    public IReadOnlyList<InjectedFile> EmbeddedFiles { get; init; } = [];

    /// <summary>Files and folders of this computer that go along (AppSettings.ProfileFiles, never in the synced record).</summary>
    [JsonIgnore]
    public IReadOnlyList<InjectedFile> LocalFiles { get; init; } = [];

    /// <summary>The kind of system, for the icon of the list (from the image name and the options).</summary>
    [JsonIgnore]
    public ImageFlavor Flavor => RaspberryPi.IsEnabled ? ImageFlavor.RaspberryPi
        : !Unraid.IsEmpty || ImageName.Contains("unraid", StringComparison.OrdinalIgnoreCase) ? ImageFlavor.Unraid
        : !Windows.IsEmpty || ImageName.Contains("win", StringComparison.OrdinalIgnoreCase) ? ImageFlavor.WindowsInstaller
        : ImageName.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) ? ImageFlavor.Linux
        : ImageFlavor.Other;
}

/// <summary>What the profile form sends (the business layer checks it).</summary>
public sealed record ProfileInput
{
    public string Name { get; init; } = "";

    public string Description { get; init; } = "";

    public string ImagePath { get; init; } = "";

    public string ImageUrl { get; init; } = "";

    public WriteMode? Mode { get; init; }

    public PartitionScheme Scheme { get; init; }

    public string VolumeLabel { get; init; } = "";

    public bool Verify { get; init; } = true;

    public bool Eject { get; init; }

    public bool BiosBoot { get; init; }

    public WindowsSetupOptions Windows { get; init; } = new();

    public RaspberryPiOptions RaspberryPi { get; init; } = new();

    public UnraidOptions Unraid { get; init; } = new();

    public IReadOnlyList<InjectedFile> EmbeddedFiles { get; init; } = [];

    public IReadOnlyList<InjectedFile> LocalFiles { get; init; } = [];
}

/// <summary>A job that ran on this computer (the history; never synced).</summary>
public sealed record HistoryEntry : FlashEntity
{
    public JobKind Kind { get; init; }

    public WriteMode Mode { get; init; }

    public string DriveName { get; init; } = "";

    public long DriveSize { get; init; }

    /// <summary>The image written, or the backup made.</summary>
    public string ImagePath { get; init; } = "";

    public string ProfileName { get; init; } = "";

    public bool Success { get; init; }

    public bool Cancelled { get; init; }

    public string Message { get; init; } = "";

    public string Sha256 { get; init; } = "";

    public long Bytes { get; init; }

    public double Seconds { get; init; }

    public BackupFormat BackupFormat { get; init; }

    public FormatFileSystem FileSystem { get; init; }

    [JsonIgnore]
    public string ImageName => Path.GetFileName(ImagePath);

    /// <summary>A backup whose file is still there (it can be restored).</summary>
    [JsonIgnore]
    public bool IsRestorableBackup => Kind == JobKind.Backup && Success && File.Exists(ImagePath);
}
