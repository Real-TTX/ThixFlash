using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ThixFlash.Core.Imaging;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Business;

/// <summary>
/// The setup of a Raspberry Pi system (like the OS customisation of the Raspberry Pi Imager): its rules, what goes onto the card, the lists to choose
/// from, the public SSH keys of this computer, and the setup of the last card, offered again for the next one.
/// </summary>
public static partial class RaspberryPiService
{
    private const string PasswordKey = "last-card/pi-password";
    private const string WifiPasswordKey = "last-card/wifi-password";
    private const long LargestKeyFile = 64 * 1024;

    // ---- To choose from -------------------------------------------------------------------------------------------------

    /// <summary>The countries with rules for Wi-Fi (ISO 3166, what the kernel knows as regulatory domain).</summary>
    public static IReadOnlyList<string> Countries { get; } = (
        "AD AE AF AI AL AM AN AR AS AT AU AW AZ BA BB BD BE BF BG BH BL BM BN BO BR BS BT BY BZ CA CF CH CI CL CN CO CR CU CX CY CZ DE DK DM DO DZ EC EE EG ES ET FI FM FR "
        + "GB GD GE GF GH GL GP GR GT GU GY HK HN HR HT HU ID IE IL IN IR IS IT JM JO JP KE KH KN KP KR KW KY KZ LB LC LI LK LS LT LU LV MA MC MD ME MF MH MK MN MO MP MQ MR MT "
        + "MU MV MW MX MY NG NI NL NO NP NZ OM PA PE PF PG PH PK PL PM PR PT PW PY QA RE RO RS RU RW SA SE SG SI SK SN SR SV SY TC TD TG TH TN TR TT TW TZ UA UG US UY UZ VC VE "
        + "VI VN VU WF WS YE YT ZA ZW").Split(' ');

    /// <summary>The keyboard layouts (XKB).</summary>
    public static IReadOnlyList<string> KeyboardLayouts { get; } = (
        "af al am ara at au az ba bd be bg br brai bt bw by ca cd ch cm cn cz de dk dz ee epo es et fi fo fr gb ge gh gn gr hr hu id ie il in iq ir is it jp jv ke kg kh kr kz la "
        + "latam lk lt lv ma mao md me mk ml mm mn mt mv my ng nl no np ph pk pl pt ro rs ru se si sk sn sy tg th tj tm tr tw tz ua us uz vn za").Split(' ');

    /// <summary>The time zones ("Europe/Berlin").</summary>
    public static IReadOnlyList<string> TimeZones { get; } = ReadTimeZones();

    private static IReadOnlyList<string> ReadTimeZones()
    {
        using var stream = typeof(RaspberryPiService).Assembly.GetManifestResourceStream("timezones.txt")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    // ---- The last card --------------------------------------------------------------------------------------------------

    /// <summary>The setup to start with: the one of the last card, else a new one with the region of this computer (turned on, so it is seen).</summary>
    public static RaspberryPiOptions Suggested()
    {
        if (SettingsService.Get().RaspberryPi is not { } last)
        {
            return ForThisComputer() with { IsEnabled = true };
        }

        return last with
        {
            Password = SecretService.Read(PasswordKey) ?? "",
            WifiPassword = SecretService.Read(WifiPasswordKey) ?? "",
        };
    }

    /// <summary>Keeps the setup for the next card (on this computer only; the passwords protected, the key of Raspberry Pi Connect not at all).</summary>
    public static void Remember(RaspberryPiOptions options)
    {
        SettingsService.RememberRaspberryPi(options with { Password = "", WifiPassword = "", ConnectToken = "" });
        if (!options.IsEnabled)
        {
            return; // only turned off this time: what was typed in stays for the next one
        }

        SecretService.SaveOrForget(PasswordKey, options.Password);
        SecretService.SaveOrForget(WifiPasswordKey, options.WifiPassword);
    }

    /// <summary>An empty setup with the time zone, the keyboard and the Wi-Fi country of this computer.</summary>
    public static RaspberryPiOptions ForThisComputer()
    {
        var zone = TimeZoneInfo.Local.Id;
        if (OperatingSystem.IsWindows() && TimeZoneInfo.TryConvertWindowsIdToIanaId(zone, out var iana))
        {
            zone = iana;
        }

        var culture = CultureInfo.CurrentCulture;
        var country = RegionInfo.CurrentRegion.TwoLetterISORegionName.ToUpperInvariant();
        return new RaspberryPiOptions
        {
            TimeZone = zone.Contains('/') ? zone : "",
            KeyboardLayout = KeyboardOf(culture),
            WifiCountry = Countries.Contains(country) ? country : "DE",
        };
    }

    /// <summary>"de" of "de-DE": the layout of the country for Switzerland and Great Britain, else of the language.</summary>
    private static string KeyboardOf(CultureInfo culture) => culture.Name switch
    {
        var name when name.EndsWith("-CH", StringComparison.Ordinal) => "ch",
        var name when name.EndsWith("-GB", StringComparison.Ordinal) => "gb",
        _ when culture.TwoLetterISOLanguageName == "en" => "us",
        _ when KeyboardLayouts.Contains(culture.TwoLetterISOLanguageName) => culture.TwoLetterISOLanguageName,
        _ => "us",
    };

    // ---- SSH keys -------------------------------------------------------------------------------------------------------

    /// <summary>Where the SSH keys of the person are (also when there are none).</summary>
    public static string KeyFolder => KeyFolderForTests ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");

    internal static string? KeyFolderForTests { get; set; }

    /// <summary>The public keys of this computer (~/.ssh/*.pub), one per line; empty: none.</summary>
    public static string PublicKeysOfThisComputer()
    {
        try
        {
            return Directory.Exists(KeyFolder)
                ? string.Join('\n', Directory.EnumerateFiles(KeyFolder, "*.pub").Order(StringComparer.OrdinalIgnoreCase).SelectMany(KeysIn).Distinct(StringComparer.Ordinal))
                : "";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    /// <summary>The public keys in a file; a private key is refused – it must never get onto a card.</summary>
    public static string ReadPublicKeys(string path)
    {
        IReadOnlyList<string> keys;
        try
        {
            if (new FileInfo(path).Length <= LargestKeyFile && File.ReadAllText(path).Contains("PRIVATE KEY", StringComparison.Ordinal))
            {
                throw new BusinessException(T("Das ist der private Schlüssel – er bleibt auf deinem Computer. Bitte die Datei mit der Endung .pub wählen.",
                    "This is the private key – it stays on your computer. Please choose the file ending in .pub."), "SshPublicKeys");
            }

            keys = KeysIn(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new BusinessException(F("„{0}“ ließ sich nicht lesen.", "“{0}” could not be read.", Path.GetFileName(path)), "SshPublicKeys");
        }

        return keys.Count > 0 ? string.Join('\n', keys)
            : throw new BusinessException(F("In „{0}“ ist kein öffentlicher SSH-Schlüssel.", "There is no public SSH key in “{0}”.", Path.GetFileName(path)), "SshPublicKeys");
    }

    private static List<string> KeysIn(string path) =>
        new FileInfo(path).Length > LargestKeyFile ? [] : File.ReadAllLines(path).Select(line => line.Trim()).Where(line => SshKey().IsMatch(line)).ToList();

    // ---- Rules ----------------------------------------------------------------------------------------------------------

    /// <summary>Checks the setup and turns the passwords into what goes onto the card (SHA-512 crypt, the WPA key).</summary>
    internal static RaspberryPiJobSetup Prepare(RaspberryPiOptions options, PiSetupFormat format)
    {
        Check(options, requirePasswords: true);
        var user = options.UserName.Trim();
        var wifi = options.WifiName.Trim();

        // what the image cannot do does not go along (the page does not offer it either)
        var isPiOs = format is PiSetupFormat.Script or PiSetupFormat.CloudInitPi;
        var isNewPiOs = format == PiSetupFormat.CloudInitPi;
        return new RaspberryPiJobSetup
        {
            Format = format,
            HostName = options.HostName.Trim(),
            UserName = user,
            PasswordHash = user.Length > 0 ? ShaCrypt.Hash(options.Password) : "",
            PasswordlessSudo = options.PasswordlessSudo && user.Length > 0,
            ConnectToken = isNewPiOs ? options.ConnectToken.Trim() : "",
            EnableSsh = options.EnableSsh,
            SshKeysOnly = options.EnableSsh && options.SshKeysOnly,
            SshPublicKeys = options.EnableSsh ? options.SshPublicKeys.Trim() : "",
            WifiName = wifi,
            WifiKey = wifi.Length == 0 || options.WifiSecurity == PiWifiSecurity.Open ? ""
                : options.WifiSecurity == PiWifiSecurity.Wpa3Only ? options.WifiPassword
                : WifiHex().IsMatch(options.WifiPassword) ? options.WifiPassword.ToLowerInvariant()
                : ShaCrypt.WifiKey(wifi, options.WifiPassword),
            WifiCountry = options.WifiCountry.Trim().ToUpperInvariant(),
            WifiHidden = options.WifiHidden,
            WifiSecurity = options.WifiSecurity,
            TimeZone = options.TimeZone.Trim(),
            KeyboardLayout = options.KeyboardLayout.Trim(),
            EnableI2c = isPiOs && options.EnableI2c,
            EnableSpi = isPiOs && options.EnableSpi,
            EnableOneWire = isPiOs && options.EnableOneWire,
            Serial = isPiOs ? options.Serial : PiSerial.Unchanged,
            EnableUsbGadget = isNewPiOs && options.EnableUsbGadget,
        };
    }

    /// <summary>The rules of the setup (also for a profile, where the passwords may be left for later).</summary>
    public static void Check(RaspberryPiOptions options, bool requirePasswords)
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

        CheckUser(options, requirePasswords);
        CheckWifi(options, requirePasswords);
        if (options.TimeZone.Trim().Length > 0 && !TimeZone().IsMatch(options.TimeZone.Trim()))
        {
            throw new BusinessException(T("Eine Zeitzone heißt z. B. Europe/Berlin.", "A time zone is named like Europe/Berlin."), "TimeZone");
        }

        if (options.KeyboardLayout.Trim().Length > 0 && !Keyboard().IsMatch(options.KeyboardLayout.Trim()))
        {
            throw new BusinessException(T("Ein Tastaturlayout heißt z. B. de oder us.", "A keyboard layout is named like de or us."), "KeyboardLayout");
        }

        if (!Enum.IsDefined(options.Serial) || !Enum.IsDefined(options.WifiSecurity))
        {
            throw new BusinessException(T("Diese Auswahl gibt es nicht.", "This choice does not exist."), "RaspberryPi");
        }
    }

    private static void CheckUser(RaspberryPiOptions options, bool requirePasswords)
    {
        var user = options.UserName.Trim();
        if (user.Length > 0 && (!UserName().IsMatch(user) || user == "root"))
        {
            throw new BusinessException(T("Ein Benutzername besteht aus Kleinbuchstaben, Ziffern, „-“ und „_“ und beginnt mit einem Buchstaben (nicht „root“).",
                "A user name consists of lowercase letters, digits, “-” and “_” and starts with a letter (not “root”)."), "PiUserName");
        }

        if (user.Length > 0 && requirePasswords && options.Password.Length == 0)
        {
            throw new BusinessException(T("Bitte ein Passwort für den Benutzer angeben.", "Please enter a password for the user."), "PiPassword");
        }

        if (options.EnableSsh && options.SshKeysOnly && options.SshPublicKeys.Trim().Length == 0)
        {
            throw new BusinessException(T("Für „nur mit Schlüssel“ bitte mindestens einen öffentlichen SSH-Schlüssel angeben.",
                "For “key only” please enter at least one public SSH key."), "SshPublicKeys");
        }

        if (options.EnableSsh && options.SshPublicKeys.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(key => !SshKey().IsMatch(key)))
        {
            throw new BusinessException(T("Das ist kein öffentlicher SSH-Schlüssel (er beginnt mit ssh-ed25519, ssh-rsa oder ecdsa-…).",
                "This is not a public SSH key (it starts with ssh-ed25519, ssh-rsa or ecdsa-…)."), "SshPublicKeys");
        }

        // Raspberry Pi OS has no user of its own: without one nobody can sign in over the network
        if (options.EnableSsh && user.Length == 0)
        {
            throw new BusinessException(T("Für SSH bitte einen Benutzer angeben – das System bringt keinen mit.", "For SSH please enter a user – the system does not come with one."), "PiUserName");
        }

        var token = options.ConnectToken.Trim();
        if (token.Length == 0)
        {
            return;
        }

        if (!ConnectToken().IsMatch(token))
        {
            throw new BusinessException(T("Das ist kein Auth-Schlüssel von Raspberry Pi Connect (er beginnt mit rpuak_ oder rpoak_).",
                "This is not an auth key of Raspberry Pi Connect (it starts with rpuak_ or rpoak_)."), "ConnectToken");
        }

        if (user.Length == 0)
        {
            throw new BusinessException(T("Für Raspberry Pi Connect bitte einen Benutzer angeben.", "For Raspberry Pi Connect please enter a user."), "PiUserName");
        }
    }

    private static void CheckWifi(RaspberryPiOptions options, bool requirePasswords)
    {
        var ssid = options.WifiName.Trim();
        if (ssid.Length == 0)
        {
            return;
        }

        if (Encoding.UTF8.GetByteCount(ssid) > 32 || ssid.Any(char.IsControl))
        {
            throw new BusinessException(T("Ein WLAN-Name hat höchstens 32 Zeichen.", "A Wi-Fi name has at most 32 characters."), "WifiName");
        }

        var password = options.WifiPassword;
        if (options.WifiSecurity == PiWifiSecurity.Wpa3Only && (WifiHex().IsMatch(password) || password.Any(char.IsControl)))
        {
            throw new BusinessException(T("WPA3 braucht das WLAN-Passwort selbst, nicht den Schlüssel aus 64 Zeichen.", "WPA3 needs the Wi-Fi password itself, not the key of 64 characters."), "WifiPassword");
        }

        if (options.WifiSecurity != PiWifiSecurity.Open && requirePasswords && password.Length is < 8 or > 63 && !WifiHex().IsMatch(password))
        {
            throw new BusinessException(T("Ein WLAN-Passwort hat 8 bis 63 Zeichen.", "A Wi-Fi password has 8 to 63 characters."), "WifiPassword");
        }

        if (!Country().IsMatch(options.WifiCountry.Trim()))
        {
            throw new BusinessException(T("Bitte das Land des WLANs wählen (z. B. DE).", "Please choose the country of the Wi-Fi (e.g. DE)."), "WifiCountry");
        }
    }

    [GeneratedRegex(@"^[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?\z")]
    private static partial Regex HostName();

    [GeneratedRegex(@"^[a-z][a-z0-9_-]{0,31}\z")]
    private static partial Regex UserName();

    [GeneratedRegex(@"^(ssh-(ed25519|rsa|dss)|ecdsa-sha2-nistp\d+|sk-(ssh-ed25519|ecdsa-sha2-nistp256)@openssh\.com) [A-Za-z0-9+/=]+( .*)?\z")]
    private static partial Regex SshKey();

    [GeneratedRegex(@"^[0-9a-fA-F]{64}\z")]
    private static partial Regex WifiHex();

    [GeneratedRegex(@"^[A-Za-z]{2}\z")]
    private static partial Regex Country();

    [GeneratedRegex(@"^([A-Za-z]+(/[A-Za-z0-9_+\-]+){0,2}|UTC)\z")]
    private static partial Regex TimeZone();

    [GeneratedRegex(@"^[a-z]{2,8}(\([a-z0-9_-]+\))?\z")]
    private static partial Regex Keyboard();

    [GeneratedRegex(@"^rp[uo]ak_[1-9A-HJ-NP-Za-km-z]{8,120}\z")]
    private static partial Regex ConnectToken();
}
