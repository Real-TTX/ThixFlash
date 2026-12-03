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
            throw new BusinessException("So lässt sich dieses Image nicht schreiben.", "Mode");
        }

        if (!Enum.IsDefined(request.Scheme))
        {
            throw new BusinessException("Dieses Partitionsschema gibt es nicht.", "Scheme");
        }

        var required = request.Mode == WriteMode.Raw || image.Kind is ImageKind.Iso or ImageKind.Archive ? image.RequiredSize : 0;
        if (required > drive.Size)
        {
            throw new BusinessException($"Das Laufwerk ist zu klein: das Image braucht {FlashEngine.Bytes(required)}, „{drive.Name}“ hat {FlashEngine.Bytes(drive.Size)}.", "Drive");
        }

        if (request.Mode == WriteMode.WindowsToGo)
        {
            if (!ImageService.CanWindowsToGo)
            {
                throw new BusinessException("Windows To Go gibt es nur unter Windows.", "Mode");
            }

            if (drive.Size < WindowsToGoMinimumSize)
            {
                throw new BusinessException("Für Windows To Go braucht das Laufwerk mindestens 32 GB.", "Drive");
            }

            if (image.Editions.Count > 0 && image.Editions.All(edition => edition.Index != request.WindowsEdition))
            {
                throw new BusinessException("Diese Edition gibt es im Image nicht.", "WindowsEdition");
            }
        }

        var windows = request.Windows;
        if (!windows.IsEmpty)
        {
            if (!image.IsWindows || request.Mode == WriteMode.Raw)
            {
                throw new BusinessException("Windows-Optionen gibt es nur für ein Windows-Image im ISO-Modus.", "Windows");
            }

            CheckLocalAccount(windows.LocalAccountName);
            windows = WindowsUnattend.WithRegionalSettingsOfThisComputer(windows with { LocalAccountName = windows.LocalAccountName.Trim() });
        }

        RaspberryPiJobSetup? pi = null;
        if (request.RaspberryPi.IsEnabled)
        {
            if (request.Mode != WriteMode.Raw || !image.HasFatPartition)
            {
                throw new BusinessException("Die Raspberry-Pi-Einrichtung braucht ein Image mit Boot-Partition (z. B. Raspberry Pi OS).", "RaspberryPi");
            }

            pi = PrepareRaspberryPi(request.RaspberryPi);
        }

        if (!request.Unraid.IsEmpty && !image.IsUnraid)
        {
            throw new BusinessException("Servername und Netzwerk gibt es nur für Unraid.", "Unraid");
        }

        var unraid = image.IsUnraid ? CheckUnraid(request.Unraid) : null;
        var files = CheckFiles(request.Files);
        if (files.Count > 0 && request.Mode == WriteMode.Raw && !image.HasFatPartition)
        {
            throw new BusinessException("Eigene Dateien brauchen eine FAT-Partition: bei diesem Image nur im ISO-Modus.", "Files");
        }

        if (files.Count > 0 && request.Mode == WriteMode.WindowsToGo)
        {
            throw new BusinessException("Bei Windows To Go kommen keine eigenen Dateien mit.", "Files");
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
            throw new BusinessException("Bitte angeben, wohin die Sicherung soll.", "File");
        }

        if (drive.IsFile && string.Equals(Path.GetFullPath(drive.Id), Path.GetFullPath(request.FilePath), StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException("Die Sicherung kann nicht das Laufwerk selbst sein.", "File");
        }

        var folder = Path.GetDirectoryName(request.FilePath)!;
        if (!Directory.Exists(folder))
        {
            throw new BusinessException("Den Ordner gibt es nicht.", "File");
        }

        if (!Enum.IsDefined(request.Format))
        {
            throw new BusinessException("Dieses Format gibt es nicht.", "Format");
        }

        var root = Path.GetPathRoot(Path.GetFullPath(folder));
        if (root is not null && request.Format == BackupFormat.Img)
        {
            try
            {
                var free = new DriveInfo(root).AvailableFreeSpace;
                if (free < drive.Size / 8 && free < 2L * 1024 * 1024 * 1024)
                {
                    throw new BusinessException($"Auf dem Ziel ist zu wenig Platz frei ({FlashEngine.Bytes(free)}).", "File");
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
            throw new BusinessException("Diese Auswahl gibt es nicht.", "FileSystem");
        }

        if (request.FileSystem == FormatFileSystem.Ntfs && !OperatingSystem.IsWindows())
        {
            throw new BusinessException("NTFS legt nur Windows an – wähle exFAT oder FAT32.", "FileSystem");
        }

        if (request.Label.Trim().Length > 11 && request.FileSystem == FormatFileSystem.Fat32)
        {
            throw new BusinessException("Ein FAT32-Name hat höchstens 11 Zeichen.", "Label");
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
                throw new BusinessException("Es läuft schon ein Auftrag – bitte warten, bis er fertig ist.");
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
            throw new BusinessException("Bitte ein Laufwerk wählen.", "Drive");
        }

        return DriveService.Find(id) ?? throw new BusinessException("Das Laufwerk ist nicht mehr da – wurde es abgezogen?", "Drive");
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
            throw new BusinessException($"Ein Windows-Kontoname hat höchstens {MaxLocalAccountName} Zeichen und keines von \" / \\ [ ] : ; | = , + * ? < > @.", "LocalAccountName");
        }

        if (name.Equals("Administrator", StringComparison.OrdinalIgnoreCase) || name.Equals("Gast", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Guest", StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException("Diesen Namen hat Windows schon vergeben.", "LocalAccountName");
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
            throw new BusinessException("Ein Servername hat höchstens 15 Zeichen: Buchstaben, Ziffern, „-“ und „.“ (nicht am Anfang oder Ende).", "ServerName");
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
            throw new BusinessException("Bitte eine IP-Adresse wie 192.168.1.10 angeben.", "IpAddress");
        }

        if (!UnraidSetup.IsNetmask(netmask))
        {
            throw new BusinessException("Bitte eine Netzmaske wie 255.255.255.0 angeben.", "Netmask");
        }

        if (!UnraidSetup.IsIpv4(gateway))
        {
            throw new BusinessException("Bitte das Gateway angeben – meist der Router, z. B. 192.168.1.1.", "Gateway");
        }

        if (!SameNetwork(address, gateway, netmask))
        {
            throw new BusinessException("Das Gateway liegt nicht im Netz der IP-Adresse (Netzmaske prüfen).", "Gateway");
        }

        if (!UnraidSetup.IsIpv4(dns))
        {
            throw new BusinessException("Bitte einen DNS-Server angeben – meist der Router.", "DnsServer");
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
            throw new BusinessException("Ein Rechnername besteht aus Buchstaben, Ziffern und „-“ (höchstens 63, nicht am Anfang oder Ende).", "HostName");
        }

        var user = options.UserName.Trim();
        if (user.Length > 0)
        {
            if (!UserName().IsMatch(user) || user == "root")
            {
                throw new BusinessException("Ein Benutzername besteht aus Kleinbuchstaben, Ziffern, „-“ und „_“ und beginnt mit einem Buchstaben (nicht „root“).", "PiUserName");
            }

            if (requirePasswords && options.Password.Length == 0)
            {
                throw new BusinessException("Bitte ein Passwort für den Benutzer angeben.", "PiPassword");
            }
        }

        if (options.EnableSsh && options.SshKeysOnly && options.SshPublicKeys.Trim().Length == 0)
        {
            throw new BusinessException("Für „nur mit Schlüssel“ bitte mindestens einen öffentlichen SSH-Schlüssel angeben.", "SshPublicKeys");
        }

        foreach (var key in options.SshPublicKeys.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!SshKey().IsMatch(key))
            {
                throw new BusinessException("Das ist kein öffentlicher SSH-Schlüssel (er beginnt mit ssh-ed25519, ssh-rsa oder ecdsa-…).", "SshPublicKeys");
            }
        }

        var ssid = options.WifiName.Trim();
        if (ssid.Length > 0)
        {
            if (Encoding.UTF8.GetByteCount(ssid) > 32)
            {
                throw new BusinessException("Ein WLAN-Name hat höchstens 32 Zeichen.", "WifiName");
            }

            if (requirePasswords && options.WifiPassword.Length is < 8 or > 64 && !WifiHex().IsMatch(options.WifiPassword))
            {
                throw new BusinessException("Ein WLAN-Passwort hat 8 bis 63 Zeichen.", "WifiPassword");
            }

            if (!Country().IsMatch(options.WifiCountry.Trim()))
            {
                throw new BusinessException("Bitte das Land des WLANs wählen (z. B. DE).", "WifiCountry");
            }
        }

        if (options.TimeZone.Trim().Length > 0 && !TimeZone().IsMatch(options.TimeZone.Trim()))
        {
            throw new BusinessException("Eine Zeitzone heißt z. B. Europe/Berlin.", "TimeZone");
        }

        if (options.KeyboardLayout.Trim().Length > 0 && !Keyboard().IsMatch(options.KeyboardLayout.Trim()))
        {
            throw new BusinessException("Ein Tastaturlayout heißt z. B. de oder us.", "KeyboardLayout");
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
                throw new BusinessException("Bitte angeben, wohin die Datei auf dem Laufwerk soll.", "Files");
            }

            if (target.Split('/').Any(part => part is "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '|', '?', '*']).ToArray()) >= 0))
            {
                throw new BusinessException($"„{file.TargetPath}“ ist kein gültiger Pfad auf dem Laufwerk.", "Files");
            }

            if (!file.IsEmbedded && !File.Exists(file.SourcePath) && !Directory.Exists(file.SourcePath))
            {
                throw new BusinessException($"„{file.SourcePath}“ gibt es nicht (mehr).", "Files");
            }

            if (File.Exists(file.SourcePath) && new FileInfo(file.SourcePath).Length > FlashEngine.FatMaxFileSize)
            {
                throw new BusinessException($"„{Path.GetFileName(file.SourcePath)}“ ist größer als 4 GB – FAT32 kann sie nicht aufnehmen.", "Files");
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
