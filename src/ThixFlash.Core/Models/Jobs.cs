using System.Text.Json.Serialization;

namespace ThixFlash.Core.Models;

/// <summary>What a job does with a drive.</summary>
public enum JobKind
{
    /// <summary>An image onto the drive (also "Wiederherstellen" of a backup).</summary>
    Write = 0,

    /// <summary>The drive into an image file (a backup).</summary>
    Backup = 1,

    /// <summary>The drive empty again with one partition (a normal stick).</summary>
    Format = 2,
}

public enum PartitionScheme
{
    /// <summary>GPT: UEFI (every PC since about 2012, every Mac with Intel).</summary>
    Gpt = 0,

    /// <summary>MBR: UEFI and older BIOS (CSM).</summary>
    Mbr = 1,
}

public enum FormatFileSystem
{
    Fat32 = 0,
    ExFat = 1,
    Ntfs = 2,
}

/// <summary>The file a backup becomes.</summary>
public enum BackupFormat
{
    /// <summary>.img: byte for byte (as large as the drive or its partitions).</summary>
    Img = 0,

    /// <summary>.img.gz: packed (empty space takes almost nothing).</summary>
    ImgGz = 1,

    /// <summary>.zip with the .img inside (opens everywhere).</summary>
    Zip = 2,
}

/// <summary>
/// The Windows options of the setup stick (like Rufus' "Windows User Experience"): they go into an autounattend.xml at the root of the stick;
/// Windows Setup reads it by itself. Empty = no autounattend.xml.
/// </summary>
public sealed record WindowsSetupOptions
{
    /// <summary>Windows 11 also on PCs without TPM 2.0, Secure Boot or 4 GB of memory.</summary>
    public bool RemoveHardwareChecks { get; init; }

    /// <summary>The setup does not insist on a Microsoft account (a local account is offered).</summary>
    public bool AllowLocalAccount { get; init; }

    /// <summary>A local account with this name is created (empty: none); it gets no password and asks for one at the first sign-in.</summary>
    public string LocalAccountName { get; init; } = "";

    /// <summary>Language, region, time zone and keyboard like this computer (no questions about them).</summary>
    public bool UseRegionalSettings { get; init; }

    /// <summary>The privacy questions are answered with "no" (no diagnostics, no advertising id, no location).</summary>
    public bool DisableDataCollection { get; init; }

    /// <summary>No automatic BitLocker device encryption.</summary>
    public bool DisableBitLocker { get; init; }

    /// <summary>The licence terms are accepted for the person (one question less).</summary>
    public bool SkipLicenseQuestion { get; init; }

    /// <summary>Filled from this computer when <see cref="UseRegionalSettings"/>: e.g. de-DE, 0407:00000407, W. Europe Standard Time.</summary>
    public string Locale { get; init; } = "";

    public string InputLocale { get; init; } = "";

    public string TimeZone { get; init; } = "";

    [JsonIgnore]
    public bool IsEmpty => !RemoveHardwareChecks && !AllowLocalAccount && LocalAccountName.Trim().Length == 0 && !UseRegionalSettings
                           && !DisableDataCollection && !DisableBitLocker && !SkipLicenseQuestion;
}

/// <summary>How the Wi-Fi of a Raspberry Pi is protected.</summary>
public enum PiWifiSecurity
{
    /// <summary>With a password: WPA2, also WPA2/WPA3 mixed.</summary>
    Password = 0,

    /// <summary>A router that takes WPA3 alone: the system needs the password itself, no key computed from it.</summary>
    Wpa3Only = 1,

    /// <summary>Open, without a password.</summary>
    Open = 2,
}

/// <summary>The serial port of a Raspberry Pi.</summary>
public enum PiSerial
{
    Unchanged = 0,
    ConsoleAndHardware = 1,
    Console = 2,
    Hardware = 3,
}

/// <summary>
/// The setup of a Raspberry Pi system on the card (like the OS customisation of the Raspberry Pi Imager): written into the boot partition after the
/// image. The passwords are never part of a synced profile (SecretService keeps them per device); a job carries them only on this computer.
/// </summary>
public sealed record RaspberryPiOptions
{
    public bool IsEnabled { get; init; }

    public string HostName { get; init; } = "";

    public string UserName { get; init; } = "";

    /// <summary>The password of the user (never synced, never logged).</summary>
    [JsonIgnore]
    public string Password { get; init; } = "";

    /// <summary>The user may use sudo without a password.</summary>
    public bool PasswordlessSudo { get; init; }

    public bool EnableSsh { get; init; }

    /// <summary>SSH: only keys, no password sign-in.</summary>
    public bool SshKeysOnly { get; init; }

    /// <summary>Public keys for SSH (one per line).</summary>
    public string SshPublicKeys { get; init; } = "";

    public string WifiName { get; init; } = "";

    /// <summary>The password of the Wi-Fi (never synced, never logged).</summary>
    [JsonIgnore]
    public string WifiPassword { get; init; } = "";

    /// <summary>The auth key of Raspberry Pi Connect ("rpuak_…"; good for one device, so never kept, synced or logged).</summary>
    [JsonIgnore]
    public string ConnectToken { get; init; } = "";

    /// <summary>The Wi-Fi country (DE, AT, CH, …): the radio may only send once it is set.</summary>
    public string WifiCountry { get; init; } = "DE";

    public bool WifiHidden { get; init; }

    public PiWifiSecurity WifiSecurity { get; init; }

    public string TimeZone { get; init; } = "";

    public string KeyboardLayout { get; init; } = "";

    public bool EnableI2c { get; init; }

    public bool EnableSpi { get; init; }

    public bool EnableOneWire { get; init; }

    public PiSerial Serial { get; init; }

    /// <summary>The Pi shows up at a computer as a USB network device (Raspberry Pi OS from Trixie on).</summary>
    public bool EnableUsbGadget { get; init; }
}

/// <summary>
/// The setup of an Unraid stick (like Unraid's USB Creator): the name of the server (config/ident.cfg) and its address (config/network.cfg).
/// Nothing secret: a profile syncs it as it is. Empty = the files of the archive as they are (name "Tower", DHCP).
/// </summary>
public sealed record UnraidOptions
{
    /// <summary>The name of the server in the network (empty: the one of the archive, "Tower").</summary>
    public string ServerName { get; init; } = "";

    /// <summary>A fixed address instead of DHCP.</summary>
    public bool UseStaticAddress { get; init; }

    public string IpAddress { get; init; } = "";

    public string Netmask { get; init; } = "255.255.255.0";

    public string Gateway { get; init; } = "";

    public string DnsServer { get; init; } = "";

    [JsonIgnore]
    public bool IsEmpty => ServerName.Trim().Length == 0 && !UseStaticAddress;
}

/// <summary>A file of the person that goes onto the drive: from a path of this computer or carried in the profile (small files).</summary>
public sealed record InjectedFile
{
    /// <summary>Where it goes on the drive, with "/" ("drivers/net.inf", "autounattend.xml").</summary>
    public string TargetPath { get; init; } = "";

    /// <summary>A file or folder of this computer (a folder goes along with everything in it).</summary>
    public string SourcePath { get; init; } = "";

    /// <summary>The content itself (a file kept in a profile), base64.</summary>
    public string ContentBase64 { get; init; } = "";

    [JsonIgnore]
    public bool IsEmbedded => ContentBase64.Length > 0;
}

/// <summary>
/// One job of the engine (FlashEngine): everything it needs, checked by the business layer before. It goes over the pipe to the elevated
/// worker as JSON, with the passwords of the Raspberry Pi setup (only on this computer, never written to a file).
/// </summary>
public sealed record FlashJob
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public JobKind Kind { get; init; }

    /// <summary>The drive (its device, see TargetDrive.Id) with what was seen of it when the job was checked.</summary>
    public string DriveId { get; init; } = "";

    public string DriveName { get; init; } = "";

    public long DriveSize { get; init; }

    /// <summary>Write: the image; Backup: the file it becomes.</summary>
    public string ImagePath { get; init; } = "";

    public WriteMode Mode { get; init; }

    public PartitionScheme Scheme { get; init; }

    /// <summary>The name of the new volume (Files mode, Format).</summary>
    public string VolumeLabel { get; init; } = "";

    /// <summary>Read everything back and compare (Raw mode) or check every file (Files mode).</summary>
    public bool Verify { get; init; } = true;

    /// <summary>Eject the drive when the job is done (it can be pulled out).</summary>
    public bool Eject { get; init; }

    /// <summary>Also make the drive start on an old BIOS (Files mode, MBR; Windows only through bootsect).</summary>
    public bool BiosBoot { get; init; }

    public WindowsSetupOptions Windows { get; init; } = new();

    /// <summary>Windows To Go: the edition (index in install.wim).</summary>
    public int WindowsEdition { get; init; } = 1;

    /// <summary>The Raspberry Pi setup, passwords included (this computer only).</summary>
    public RaspberryPiJobSetup? RaspberryPi { get; init; }

    /// <summary>The setup of an Unraid stick (null: the files as they are).</summary>
    public UnraidOptions? Unraid { get; init; }

    public IReadOnlyList<InjectedFile> Files { get; init; } = [];

    public BackupFormat BackupFormat { get; init; }

    /// <summary>Backup: only up to the end of the last partition (an 8 GB system on a 128 GB card makes an 8 GB image).</summary>
    public bool BackupUsedOnly { get; init; } = true;

    public FormatFileSystem FileSystem { get; init; }

    /// <summary>A folder for temporary files (split install.wim, unpacked downloads).</summary>
    public string TempDirectory { get; init; } = "";

    /// <summary>macOS: the user whose files a backup becomes (the elevated worker runs as root).</summary>
    public int OwnerUserId { get; init; } = -1;

    public int OwnerGroupId { get; init; } = -1;

    /// <summary>The name of the profile the job came from (history).</summary>
    public string ProfileName { get; init; } = "";

    /// <summary>SHA-256 the unpacked image must have (a download of the catalog); empty: not checked.</summary>
    public string ExpectedSha256 { get; init; } = "";
}

/// <summary>The Raspberry Pi setup as it goes to the engine: the options with the hashes of the passwords (never the passwords themselves).</summary>
public sealed record RaspberryPiJobSetup
{
    /// <summary>How the system of the image takes the setup (never None in a job).</summary>
    public PiSetupFormat Format { get; init; } = PiSetupFormat.Script;

    public string HostName { get; init; } = "";

    public string UserName { get; init; } = "";

    /// <summary>SHA-512 crypt of the user's password ($6$…), empty: no user.</summary>
    public string PasswordHash { get; init; } = "";

    public bool PasswordlessSudo { get; init; }

    public string ConnectToken { get; init; } = "";

    public bool EnableSsh { get; init; }

    public bool SshKeysOnly { get; init; }

    public string SshPublicKeys { get; init; } = "";

    public string WifiName { get; init; } = "";

    /// <summary>The WPA key derived from the Wi-Fi password and its name (64 hex digits); WPA3 alone: the password itself; empty: no Wi-Fi or an open one.</summary>
    public string WifiKey { get; init; } = "";

    public string WifiCountry { get; init; } = "";

    public bool WifiHidden { get; init; }

    public PiWifiSecurity WifiSecurity { get; init; }

    public string TimeZone { get; init; } = "";

    public string KeyboardLayout { get; init; } = "";

    public bool EnableI2c { get; init; }

    public bool EnableSpi { get; init; }

    public bool EnableOneWire { get; init; }

    public PiSerial Serial { get; init; }

    /// <summary>The Pi shows up at a computer as a USB network device (Raspberry Pi OS from Trixie on).</summary>
    public bool EnableUsbGadget { get; init; }
}

/// <summary>The steps of a job.</summary>
public enum JobPhase
{
    Preparing = 0,
    Unmounting = 1,
    Partitioning = 2,
    Writing = 3,
    Copying = 4,
    Splitting = 5,
    Customizing = 6,
    Verifying = 7,
    Reading = 8,
    Formatting = 9,
    Finishing = 10,
    Applying = 11,
}

/// <summary>How far a job is: the step, bytes done of the step's total (0: not known), the speed, a line for the person.</summary>
public sealed record JobProgress(JobPhase Phase, long Done, long Total, double BytesPerSecond, string Message)
{
    public double Fraction => Total > 0 ? Math.Clamp((double)Done / Total, 0, 1) : 0;

    /// <summary>The time left at this speed (null: not known).</summary>
    public TimeSpan? Remaining => Total > 0 && BytesPerSecond > 1 ? TimeSpan.FromSeconds((Total - Done) / BytesPerSecond) : null;
}

/// <summary>How a job ended.</summary>
public sealed record JobResult
{
    public bool Success { get; init; }

    public bool Cancelled { get; init; }

    public string Message { get; init; } = "";

    /// <summary>SHA-256 of what was written or read (hex), when it was computed.</summary>
    public string Sha256 { get; init; } = "";

    public long Bytes { get; init; }

    public TimeSpan Duration { get; init; }

    public static JobResult Failed(string message) => new() { Message = message };
}
