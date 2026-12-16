using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using ThixFlash.Core.Imaging;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Business;

/// <summary>What the write page sends: an image onto a drive, with everything that goes along.</summary>
public sealed record WriteRequest
{
    public string DriveId { get; init; } = "";

    public string ImagePath { get; init; } = "";

    public WriteMode Mode { get; init; }

    public PartitionScheme Scheme { get; init; }

    public string VolumeLabel { get; init; } = "";

    public bool Verify { get; init; } = true;

    public bool Eject { get; init; }

    public bool BiosBoot { get; init; }

    public WindowsSetupOptions Windows { get; init; } = new();

    public int WindowsEdition { get; init; } = 1;

    public RaspberryPiOptions RaspberryPi { get; init; } = new();

    public UnraidOptions Unraid { get; init; } = new();

    public IReadOnlyList<InjectedFile> Files { get; init; } = [];

    public string ProfileName { get; init; } = "";

    /// <summary>SHA-256 the unpacked image must have (a download of the catalog), empty: not checked.</summary>
    public string ExpectedSha256 { get; init; } = "";
}

/// <summary>What the backup page sends.</summary>
public sealed record BackupRequest(string DriveId, string FilePath, BackupFormat Format, bool UsedOnly = true);

/// <summary>What "Formatieren" sends.</summary>
public sealed record FormatRequest(string DriveId, FormatFileSystem FileSystem, PartitionScheme Scheme, string Label, bool Eject = false);

/// <summary>A job that ended: the job and its result.</summary>
public sealed record JobOutcome(FlashJob Job, JobResult Result);

/// <summary>
/// The jobs: checks a request (the drive, the image, the options – AccessGuard for every drive), makes the job, runs it with the rights it needs
/// (Elevation: in the elevated worker) and keeps the history. One job at a time; progress and the end are events for the page, the tray and the
/// notifications.
/// </summary>
public static partial class FlashService
{
    public const long WindowsToGoMinimumSize = 30L * 1000 * 1000 * 1000;
    public const int MaxLocalAccountName = 20;

    private static readonly object Gate = new();
    private static CancellationTokenSource? _cancel;

    /// <summary>The job that runs (null: none).</summary>
    public static FlashJob? Current { get; private set; }

    /// <summary>The last progress of the running job.</summary>
    public static JobProgress? LastProgress { get; private set; }

    public static bool IsBusy => Current is not null;

    /// <summary>A job started (any thread).</summary>
    public static event EventHandler<FlashJob>? Started;

    /// <summary>Progress of the running job (any thread, several a second).</summary>
    public static event EventHandler<JobProgress>? ProgressChanged;

    /// <summary>A job ended (any thread).</summary>
    public static event EventHandler<JobOutcome>? Finished;

    // ---- Checking -----------------------------------------------------------------------------------------------------

    /// <summary>Checks a write request and makes its job (the passwords of the Raspberry Pi setup become hashes here).</summary>
    public static FlashJob PrepareWrite(WriteRequest request)
    {
        AccessPolicy.EnsureWritingAllowed();
        var drive = DriveOf(request.DriveId);
        AccessGuard.EnsureWritable(drive);
        var image = ImageService.Inspect(request.ImagePath);
        if (!image.Modes.Contains(request.Mode))
        {
            throw new BusinessException(T("So lässt sich dieses Image nicht schreiben.", "This image cannot be written this way."), "Mode");
        }

        if (!Enum.IsDefined(request.Scheme))
        {
            throw new BusinessException(T("Dieses Partitionsschema gibt es nicht.", "This partition scheme does not exist."), "Scheme");
        }

        var required = request.Mode == WriteMode.Raw || image.Kind is ImageKind.Iso or ImageKind.Archive ? image.RequiredSize : 0;
        if (required > drive.Size)
        {
            throw new BusinessException(F("Das Laufwerk ist zu klein: das Image braucht {0}, „{1}“ hat {2}.", "The drive is too small: the image needs {0}, “{1}” has {2}.",
                FlashEngine.Bytes(required), drive.Name, FlashEngine.Bytes(drive.Size)), "Drive");
        }

        if (request.Mode == WriteMode.WindowsToGo)
        {
            if (!ImageService.CanWindowsToGo)
            {
                throw new BusinessException(T("Windows To Go gibt es nur unter Windows.", "Windows To Go is only available on Windows."), "Mode");
            }

            if (drive.Size < WindowsToGoMinimumSize)
            {
                throw new BusinessException(T("Für Windows To Go braucht das Laufwerk mindestens 32 GB.", "For Windows To Go the drive needs at least 32 GB."), "Drive");
            }

            if (image.Editions.Count > 0 && image.Editions.All(edition => edition.Index != request.WindowsEdition))
            {
                throw new BusinessException(T("Diese Edition gibt es im Image nicht.", "This edition is not in the image."), "WindowsEdition");
            }
        }

        var windows = request.Windows;
        if (!windows.IsEmpty)
        {
            if (!image.IsWindows || request.Mode == WriteMode.Raw)
            {
                throw new BusinessException(T("Windows-Optionen gibt es nur für ein Windows-Image im ISO-Modus.", "Windows options are only available for a Windows image in ISO mode."), "Windows");
            }

            CheckLocalAccount(windows.LocalAccountName);
            windows = WindowsUnattend.WithRegionalSettingsOfThisComputer(windows with { LocalAccountName = windows.LocalAccountName.Trim() });
        }

        RaspberryPiJobSetup? pi = null;
        if (request.RaspberryPi.IsEnabled)
        {
            if (request.Mode != WriteMode.Raw || !image.HasFatPartition)
            {
                throw new BusinessException(T("Die Raspberry-Pi-Einrichtung braucht ein Image mit Boot-Partition (z. B. Raspberry Pi OS).",
                    "The Raspberry Pi setup needs an image with a boot partition (e.g. Raspberry Pi OS)."), "RaspberryPi");
            }

            pi = PrepareRaspberryPi(request.RaspberryPi);
        }

        if (!request.Unraid.IsEmpty && !image.IsUnraid)
        {
            throw new BusinessException(T("Servername und Netzwerk gibt es nur für Unraid.", "Server name and network are only available for Unraid."), "Unraid");
        }

        var unraid = image.IsUnraid ? CheckUnraid(request.Unraid) : null;
        var files = CheckFiles(request.Files);
        if (files.Count > 0 && request.Mode == WriteMode.Raw && !image.HasFatPartition)
        {
            throw new BusinessException(T("Eigene Dateien brauchen eine FAT-Partition: bei diesem Image nur im ISO-Modus.",
                "Custom files need a FAT partition: with this image only in ISO mode."), "Files");
        }

        if (files.Count > 0 && request.Mode == WriteMode.WindowsToGo)
        {
            throw new BusinessException(T("Bei Windows To Go kommen keine eigenen Dateien mit.", "Windows To Go does not take custom files along."), "Files");
        }

        return new FlashJob
        {
            Kind = JobKind.Write,
            DriveId = drive.Id,
            DriveName = drive.Name,
            DriveSize = drive.Size,
            ImagePath = Path.GetFullPath(request.ImagePath),
            Mode = request.Mode,

            // Unraid: MBR and the name UNRAID, as Unraid's USB Creator makes the stick (Unraid finds it by that name)
            Scheme = image.IsUnraid ? PartitionScheme.Mbr : request.Scheme,
            VolumeLabel = image.IsUnraid ? UnraidSetup.VolumeLabel : FlashEngine.VolumeLabel(request.VolumeLabel, image.Label),
            Verify = request.Verify,
            Eject = request.Eject,
            BiosBoot = request.BiosBoot && !image.IsUnraid && request.Scheme == PartitionScheme.Mbr && request.Mode == WriteMode.Files,
            Windows = windows,
            WindowsEdition = request.WindowsEdition,
            RaspberryPi = pi,
            Unraid = unraid,
            Files = files,
            TempDirectory = Path.Combine(AppPaths.DataDirectory, "temp"),
            ProfileName = request.ProfileName,
            ExpectedSha256 = request.ExpectedSha256.Trim().ToLowerInvariant(),
        };
    }

    public static FlashJob PrepareBackup(BackupRequest request)
    {
        AccessPolicy.EnsureBackupsAllowed();
        var drive = DriveOf(request.DriveId);
        AccessGuard.EnsureReadable(drive);
        if (string.IsNullOrWhiteSpace(request.FilePath) || !Path.IsPathFullyQualified(request.FilePath))
        {
            throw new BusinessException(T("Bitte angeben, wohin die Sicherung soll.", "Please enter where the backup should go."), "File");
        }

        if (drive.IsFile && string.Equals(Path.GetFullPath(drive.Id), Path.GetFullPath(request.FilePath), StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException(T("Die Sicherung kann nicht das Laufwerk selbst sein.", "The backup cannot be the drive itself."), "File");
        }

        var folder = Path.GetDirectoryName(request.FilePath)!;
        if (!Directory.Exists(folder))
        {
            throw new BusinessException(T("Den Ordner gibt es nicht.", "The folder does not exist."), "File");
        }

        if (!Enum.IsDefined(request.Format))
        {
            throw new BusinessException(T("Dieses Format gibt es nicht.", "This format does not exist."), "Format");
        }

        var root = Path.GetPathRoot(Path.GetFullPath(folder));
        if (root is not null && request.Format == BackupFormat.Img)
        {
            try
            {
                var free = new DriveInfo(root).AvailableFreeSpace;
                if (free < drive.Size / 8 && free < 2L * 1024 * 1024 * 1024)
                {
                    throw new BusinessException(F("Auf dem Ziel ist zu wenig Platz frei ({0}).", "There is not enough free space on the target ({0}).", FlashEngine.Bytes(free)), "File");
                }
            }
            catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
            {
                // a network folder: the job will tell
            }
        }

        return new FlashJob
        {
            Kind = JobKind.Backup,
            DriveId = drive.Id,
            DriveName = drive.Name,
            DriveSize = drive.Size,
            ImagePath = Path.GetFullPath(request.FilePath),
            BackupFormat = request.Format,
            BackupUsedOnly = request.UsedOnly,
            OwnerUserId = OwnerUser(),
            OwnerGroupId = OwnerGroup(),
            TempDirectory = Path.Combine(AppPaths.DataDirectory, "temp"),
        };
    }

    public static FlashJob PrepareFormat(FormatRequest request)
    {
        AccessPolicy.EnsureWritingAllowed();
        var drive = DriveOf(request.DriveId);
        AccessGuard.EnsureWritable(drive);
        if (!Enum.IsDefined(request.FileSystem) || !Enum.IsDefined(request.Scheme))
        {
            throw new BusinessException(T("Diese Auswahl gibt es nicht.", "This choice does not exist."), "FileSystem");
        }

        if (request.FileSystem == FormatFileSystem.Ntfs && !OperatingSystem.IsWindows())
        {
            throw new BusinessException(T("NTFS legt nur Windows an – wähle exFAT oder FAT32.", "Only Windows creates NTFS – choose exFAT or FAT32."), "FileSystem");
        }

        if (request.Label.Trim().Length > 11 && request.FileSystem == FormatFileSystem.Fat32)
        {
            throw new BusinessException(T("Ein FAT32-Name hat höchstens 11 Zeichen.", "A FAT32 label has at most 11 characters."), "Label");
        }

        return new FlashJob
        {
            Kind = JobKind.Format,
            DriveId = drive.Id,
            DriveName = drive.Name,
            DriveSize = drive.Size,
            FileSystem = request.FileSystem,
            Scheme = request.Scheme,
            VolumeLabel = request.Label.Trim(),
            Eject = request.Eject,
        };
    }

    // ---- Running ------------------------------------------------------------------------------------------------------

    /// <summary>Runs a job (one at a time); the history keeps it.</summary>
    public static async Task<JobResult> RunAsync(FlashJob job)
    {
        CancellationTokenSource cancel;
        lock (Gate)
        {
            if (Current is not null)
            {
                throw new BusinessException(T("Es läuft schon ein Auftrag – bitte warten, bis er fertig ist.", "A job is already running – please wait until it is done."));
            }

            Current = job;
            LastProgress = null;
            cancel = _cancel = new CancellationTokenSource();
        }

        Started?.Invoke(null, job);
        JobResult result;
        try
        {
            var progress = new InlineProgress<JobProgress>(report =>
            {
                LastProgress = report;
                ProgressChanged?.Invoke(null, report);
            });
            result = await Elevation.RunAsync(job, progress, line => Log.Info($"Engine: {line}"), cancel.Token);
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException or InvalidOperationException
                                              or System.Text.Json.JsonException or TimeoutException)
        {
            Log.Warning($"Job {job.Id} failed: {exception.Message}");
            result = JobResult.Failed(exception.Message);
        }
        finally
        {
            lock (Gate)
            {
                Current = null;
                _cancel = null;
            }

            cancel.Dispose();
        }

        HistoryService.Add(job, result);
        if (result.Success && job.Eject && OperatingSystem.IsWindows() && Infrastructure.Disks.DiskTarget.IsDeviceId(job.DriveId))
        {
            try
            {
                await Task.Delay(1500);
                await DriveService.EjectAsync(job.DriveId);
            }
            catch (BusinessException exception)
            {
                Log.Warning($"Eject after the job: {exception.Message}");
            }
        }

        DriveService.Refresh();
        Finished?.Invoke(null, new JobOutcome(job, result));
        return result;
    }

    /// <summary>Cancels the running job (it stops at the next block; a half-written drive must be written again).</summary>
    public static void Cancel()
    {
        lock (Gate)
        {
            _cancel?.Cancel();
        }
    }

    // ---- Parts ------------------------------------------------------------------------------------------------------

    private static TargetDrive DriveOf(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new BusinessException(T("Bitte ein Laufwerk wählen.", "Please choose a drive."), "Drive");
        }

        return DriveService.Find(id) ?? throw new BusinessException(T("Das Laufwerk ist nicht mehr da – wurde es abgezogen?", "The drive is no longer there – was it unplugged?"), "Drive");
    }

    internal static void CheckLocalAccount(string name)
    {
        name = name.Trim();
        if (name.Length == 0)
        {
            return;
        }

        if (name.Length > MaxLocalAccountName || name.IndexOfAny(['"', '/', '\\', '[', ']', ':', ';', '|', '=', ',', '+', '*', '?', '<', '>', '@']) >= 0 || name.EndsWith('.'))
        {
            throw new BusinessException(F("Ein Windows-Kontoname hat höchstens {0} Zeichen und keines von \" / \\ [ ] : ; | = , + * ? < > @.",
                "A Windows account name has at most {0} characters and none of \" / \\ [ ] : ; | = , + * ? < > @.", MaxLocalAccountName), "LocalAccountName");
        }

        if (name.Equals("Administrator", StringComparison.OrdinalIgnoreCase) || name.Equals("Gast", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Guest", StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException(T("Diesen Namen hat Windows schon vergeben.", "Windows already uses this name."), "LocalAccountName");
        }
    }

    /// <summary>
    /// The rules of the Unraid setup (also for a profile): a server name Unraid takes, a fixed address with netmask, gateway in its network and a
    /// DNS server. Returns the options as they go onto the stick (trimmed; null: nothing to set up).
    /// </summary>
    public static UnraidOptions? CheckUnraid(UnraidOptions options)
    {
        if (options.IsEmpty)
        {
            return null;
        }

        var name = options.ServerName.Trim();
        if (name.Length > 0 && !UnraidSetup.IsServerName(name))
        {
            throw new BusinessException(T("Ein Servername hat höchstens 15 Zeichen: Buchstaben, Ziffern, „-“ und „.“ (nicht am Anfang oder Ende).",
                "A server name has at most 15 characters: letters, digits, “-” and “.” (not at the start or end)."), "ServerName");
        }

        if (!options.UseStaticAddress)
        {
            return new UnraidOptions { ServerName = name };
        }

        var address = options.IpAddress.Trim();
        var netmask = options.Netmask.Trim();
        var gateway = options.Gateway.Trim();
        var dns = options.DnsServer.Trim();
        if (!UnraidSetup.IsIpv4(address))
        {
            throw new BusinessException(T("Bitte eine IP-Adresse wie 192.168.1.10 angeben.", "Please enter an IP address like 192.168.1.10."), "IpAddress");
        }

        if (!UnraidSetup.IsNetmask(netmask))
        {
            throw new BusinessException(T("Bitte eine Netzmaske wie 255.255.255.0 angeben.", "Please enter a netmask like 255.255.255.0."), "Netmask");
        }

        if (!UnraidSetup.IsIpv4(gateway))
        {
            throw new BusinessException(T("Bitte das Gateway angeben – meist der Router, z. B. 192.168.1.1.", "Please enter the gateway – usually the router, e.g. 192.168.1.1."), "Gateway");
        }

        if (!SameNetwork(address, gateway, netmask))
        {
            throw new BusinessException(T("Das Gateway liegt nicht im Netz der IP-Adresse (Netzmaske prüfen).", "The gateway is not in the network of the IP address (check the netmask)."), "Gateway");
        }

        if (!UnraidSetup.IsIpv4(dns))
        {
            throw new BusinessException(T("Bitte einen DNS-Server angeben – meist der Router.", "Please enter a DNS server – usually the router."), "DnsServer");
        }

        return new UnraidOptions { ServerName = name, UseStaticAddress = true, IpAddress = address, Netmask = netmask, Gateway = gateway, DnsServer = dns };
    }

    private static bool SameNetwork(string left, string right, string netmask)
    {
        var mask = System.Net.IPAddress.Parse(netmask).GetAddressBytes();
        var a = System.Net.IPAddress.Parse(left).GetAddressBytes();
        var b = System.Net.IPAddress.Parse(right).GetAddressBytes();
        return Enumerable.Range(0, 4).All(index => (a[index] & mask[index]) == (b[index] & mask[index]));
    }

    /// <summary>Checks the Raspberry Pi setup and turns the passwords into what goes onto the card (SHA-512 crypt, the WPA key).</summary>
    internal static RaspberryPiJobSetup PrepareRaspberryPi(RaspberryPiOptions options)
    {
        CheckRaspberryPi(options, requirePasswords: true);
        return new RaspberryPiJobSetup
        {
            HostName = options.HostName.Trim(),
            UserName = options.UserName.Trim(),
            PasswordHash = options.UserName.Trim().Length > 0 && options.Password.Length > 0 ? ShaCrypt.Hash(options.Password) : "",
            EnableSsh = options.EnableSsh,
            SshKeysOnly = options.EnableSsh && options.SshKeysOnly,
            SshPublicKeys = options.EnableSsh ? options.SshPublicKeys.Trim() : "",
            WifiName = options.WifiName.Trim(),
            WifiKey = options.WifiName.Trim().Length == 0 ? ""
                : WifiHex().IsMatch(options.WifiPassword) ? options.WifiPassword.ToLowerInvariant()
                : ShaCrypt.WifiKey(options.WifiName.Trim(), options.WifiPassword),
            WifiCountry = options.WifiCountry.Trim().ToUpperInvariant(),
            WifiHidden = options.WifiHidden,
            TimeZone = options.TimeZone.Trim(),
            KeyboardLayout = options.KeyboardLayout.Trim(),
        };
    }

    /// <summary>The rules of the Raspberry Pi setup (also for a profile, where the passwords may be left for later).</summary>
    public static void CheckRaspberryPi(RaspberryPiOptions options, bool requirePasswords)
    {
        if (!options.IsEnabled)
        {
            return;
        }

        var host = options.HostName.Trim();
        if (host.Length > 0 && !HostName().IsMatch(host))
        {
            throw new BusinessException(T("Ein Rechnername besteht aus Buchstaben, Ziffern und „-“ (höchstens 63, nicht am Anfang oder Ende).",
                "A host name consists of letters, digits and “-” (at most 63, not at the start or end)."), "HostName");
        }

        var user = options.UserName.Trim();
        if (user.Length > 0)
        {
            if (!UserName().IsMatch(user) || user == "root")
            {
                throw new BusinessException(T("Ein Benutzername besteht aus Kleinbuchstaben, Ziffern, „-“ und „_“ und beginnt mit einem Buchstaben (nicht „root“).",
                    "A user name consists of lowercase letters, digits, “-” and “_” and starts with a letter (not “root”)."), "PiUserName");
            }

            if (requirePasswords && options.Password.Length == 0)
            {
                throw new BusinessException(T("Bitte ein Passwort für den Benutzer angeben.", "Please enter a password for the user."), "PiPassword");
            }
        }

        if (options.EnableSsh && options.SshKeysOnly && options.SshPublicKeys.Trim().Length == 0)
        {
            throw new BusinessException(T("Für „nur mit Schlüssel“ bitte mindestens einen öffentlichen SSH-Schlüssel angeben.",
                "For “key only” please enter at least one public SSH key."), "SshPublicKeys");
        }

        foreach (var key in options.SshPublicKeys.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!SshKey().IsMatch(key))
            {
                throw new BusinessException(T("Das ist kein öffentlicher SSH-Schlüssel (er beginnt mit ssh-ed25519, ssh-rsa oder ecdsa-…).",
                    "This is not a public SSH key (it starts with ssh-ed25519, ssh-rsa or ecdsa-…)."), "SshPublicKeys");
            }
        }

        var ssid = options.WifiName.Trim();
        if (ssid.Length > 0)
        {
            if (Encoding.UTF8.GetByteCount(ssid) > 32)
            {
                throw new BusinessException(T("Ein WLAN-Name hat höchstens 32 Zeichen.", "A Wi-Fi name has at most 32 characters."), "WifiName");
            }

            if (requirePasswords && options.WifiPassword.Length is < 8 or > 64 && !WifiHex().IsMatch(options.WifiPassword))
            {
                throw new BusinessException(T("Ein WLAN-Passwort hat 8 bis 63 Zeichen.", "A Wi-Fi password has 8 to 63 characters."), "WifiPassword");
            }

            if (!Country().IsMatch(options.WifiCountry.Trim()))
            {
                throw new BusinessException(T("Bitte das Land des WLANs wählen (z. B. DE).", "Please choose the country of the Wi-Fi (e.g. DE)."), "WifiCountry");
            }
        }

        if (options.TimeZone.Trim().Length > 0 && !TimeZone().IsMatch(options.TimeZone.Trim()))
        {
            throw new BusinessException(T("Eine Zeitzone heißt z. B. Europe/Berlin.", "A time zone is named like Europe/Berlin."), "TimeZone");
        }

        if (options.KeyboardLayout.Trim().Length > 0 && !Keyboard().IsMatch(options.KeyboardLayout.Trim()))
        {
            throw new BusinessException(T("Ein Tastaturlayout heißt z. B. de oder us.", "A keyboard layout is named like de or us."), "KeyboardLayout");
        }
    }

    /// <summary>The own files: each source must be there, each target a plain relative path.</summary>
    internal static IReadOnlyList<InjectedFile> CheckFiles(IReadOnlyList<InjectedFile> files)
    {
        foreach (var file in files)
        {
            var target = file.TargetPath.Replace('\\', '/').Trim('/');
            if (target.Length == 0 && !Directory.Exists(file.SourcePath))
            {
                throw new BusinessException(T("Bitte angeben, wohin die Datei auf dem Laufwerk soll.", "Please enter where the file should go on the drive."), "Files");
            }

            if (target.Split('/').Any(part => part is "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '|', '?', '*']).ToArray()) >= 0))
            {
                throw new BusinessException(F("„{0}“ ist kein gültiger Pfad auf dem Laufwerk.", "“{0}” is not a valid path on the drive.", file.TargetPath), "Files");
            }

            if (!file.IsEmbedded && !File.Exists(file.SourcePath) && !Directory.Exists(file.SourcePath))
            {
                throw new BusinessException(F("„{0}“ gibt es nicht (mehr).", "“{0}” does not exist (anymore).", file.SourcePath), "Files");
            }

            if (File.Exists(file.SourcePath) && new FileInfo(file.SourcePath).Length > FlashEngine.FatMaxFileSize)
            {
                throw new BusinessException(F("„{0}“ ist größer als 4 GB – FAT32 kann sie nicht aufnehmen.", "“{0}” is larger than 4 GB – FAT32 cannot hold it.", Path.GetFileName(file.SourcePath)), "Files");
            }
        }

        return files.Select(file => file with { TargetPath = file.TargetPath.Replace('\\', '/').Trim('/') }).ToList();
    }

    private static int OwnerUser() => OperatingSystem.IsWindows() ? -1 : (int)getuid();

    private static int OwnerGroup() => OperatingSystem.IsWindows() ? -1 : (int)getgid();

    [DllImport("libc")]
    private static extern uint getuid();

    [DllImport("libc")]
    private static extern uint getgid();

    [GeneratedRegex(@"^[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?$")]
    private static partial Regex HostName();

    [GeneratedRegex(@"^[a-z][a-z0-9_-]{0,31}$")]
    private static partial Regex UserName();

    [GeneratedRegex(@"^(ssh-(ed25519|rsa|dss)|ecdsa-sha2-nistp\d+|sk-(ssh-ed25519|ecdsa-sha2-nistp256)@openssh\.com) [A-Za-z0-9+/=]+( .*)?$")]
    private static partial Regex SshKey();

    [GeneratedRegex(@"^[0-9a-fA-F]{64}$")]
    private static partial Regex WifiHex();

    [GeneratedRegex(@"^[A-Za-z]{2}$")]
    private static partial Regex Country();

    [GeneratedRegex(@"^[A-Za-z]+(/[A-Za-z0-9_+\-]+){0,2}$|^UTC$")]
    private static partial Regex TimeZone();

    [GeneratedRegex(@"^[a-z]{2,8}(\([a-z0-9_-]+\))?$")]
    private static partial Regex Keyboard();
}
