using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MatDesktop;
using ThixFlash.Core.Business;
using ThixFlash.Core.Models;

namespace ThixFlash.Controls;

/// <summary>
/// The Windows options of a setup stick (like Rufus): hardware checks, local account, regional settings, privacy questions, BitLocker, licence.
/// One code base for the write page and the profile form; several on one window work.
/// </summary>
public sealed class WindowsOptionsEditor : StackPanel
{
    private readonly CheckBox _hardware = FormFields.Check(T("Anforderungen entfernen: 4 GB RAM, Secure Boot und TPM 2.0 (Windows 11)", "Remove requirements: 4 GB RAM, Secure Boot and TPM 2.0 (Windows 11)"));
    private readonly CheckBox _online = FormFields.Check(T("Kein Microsoft-Konto erzwingen (lokales Konto möglich)", "Don’t require a Microsoft account (local account possible)"));
    private readonly CheckBox _createAccount = FormFields.Check(T("Lokales Konto anlegen", "Create a local account"));
    private readonly TextBox _accountName = FormFields.TextBox(T("z. B. Anna", "e.g. Anna"));
    private readonly MatFormField _accountField;
    private readonly CheckBox _regional = FormFields.Check(T("Sprache, Region, Zeitzone und Tastatur wie dieser Computer", "Language, region, time zone and keyboard like this computer"));
    private readonly CheckBox _privacy = FormFields.Check(T("Datenschutzfragen überspringen (keine Diagnosedaten senden)", "Skip the privacy questions (send no diagnostic data)"));
    private readonly CheckBox _bitLocker = FormFields.Check(T("Automatische BitLocker-Verschlüsselung abschalten", "Turn off automatic BitLocker encryption"));
    private readonly CheckBox _eula = FormFields.Check(T("Lizenzbedingungen nicht abfragen", "Don’t ask for the license terms"));

    public WindowsOptionsEditor()
    {
        Spacing = 2;
        Margin = new Thickness(0, 12, 0, 0);
        MaxWidth = 680;
        HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(_accountName, T("Name des lokalen Kontos", "Local account name"));
        _accountField = FormFields.Field(T("Name des Kontos", "Account name"), _accountName, "LocalAccountName",
            T("Ohne Passwort – Windows fragt bei der ersten Anmeldung nach einem.", "Without a password – Windows asks for one at the first sign-in."));
        _accountField.Margin = new Thickness(28, 0, 0, 8);
        _createAccount.IsCheckedChanged += (_, _) =>
        {
            _accountField.IsVisible = _createAccount.IsChecked == true;
            Changed?.Invoke(this, EventArgs.Empty);
        };
        foreach (var box in new[] { _hardware, _online, _regional, _privacy, _bitLocker, _eula })
        {
            box.IsCheckedChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        }

        Children.Add(new TextBlock
        {
            Text = T("Windows Setup liest diese Antworten aus einer autounattend.xml, die ThixFlash auf den Stick legt.",
                "Windows Setup reads these answers from an autounattend.xml that ThixFlash puts on the stick."),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        }.Themed("MatText.Muted"));
        Children.AddRange([_hardware, _online, _createAccount, _accountField, _regional, _privacy, _bitLocker, _eula]);
        Load(new WindowsSetupOptions());
    }

    public event EventHandler? Changed;

    public CheckBox HardwareCheck => _hardware;

    public CheckBox OnlineAccountCheck => _online;

    public CheckBox CreateAccountCheck => _createAccount;

    public TextBox AccountNameBox => _accountName;

    /// <summary>Windows 11 only: the hardware checks exist there.</summary>
    public bool IsWindows11
    {
        set => _hardware.IsVisible = value;
    }

    public void Load(WindowsSetupOptions options)
    {
        _hardware.IsChecked = options.RemoveHardwareChecks;
        _online.IsChecked = options.AllowLocalAccount;
        _createAccount.IsChecked = options.LocalAccountName.Length > 0;
        _accountName.Text = options.LocalAccountName;
        _accountField.IsVisible = options.LocalAccountName.Length > 0;
        _regional.IsChecked = options.UseRegionalSettings;
        _privacy.IsChecked = options.DisableDataCollection;
        _bitLocker.IsChecked = options.DisableBitLocker;
        _eula.IsChecked = options.SkipLicenseQuestion;
    }

    public WindowsSetupOptions Read() => new()
    {
        RemoveHardwareChecks = _hardware.IsVisible && _hardware.IsChecked == true,
        AllowLocalAccount = _online.IsChecked == true,
        LocalAccountName = _createAccount.IsChecked == true ? (_accountName.Text ?? "").Trim() : "",
        UseRegionalSettings = _regional.IsChecked == true,
        DisableDataCollection = _privacy.IsChecked == true,
        DisableBitLocker = _bitLocker.IsChecked == true,
        SkipLicenseQuestion = _eula.IsChecked == true,
    };
}

/// <summary>
/// The Raspberry Pi setup (like the OS customisation of the Raspberry Pi Imager): host name, user and password, SSH, Wi-Fi, time zone and
/// keyboard. The parts show only what applies (the Wi-Fi fields with a Wi-Fi, the keys with SSH). One code base for page and profile form.
/// </summary>
public sealed class RaspberryPiEditor : StackPanel
{
    private static readonly string[] Countries = ["DE", "AT", "CH", "NL", "BE", "LU", "FR", "IT", "ES", "PL", "CZ", "DK", "SE", "NO", "FI", "GB", "IE", "US", "CA"];

    private readonly CheckBox _enabled = FormFields.Check(T("Beim ersten Start einrichten", "Set up at the first start"));
    private readonly StackPanel _fields = new() { Spacing = 0 };
    private readonly TextBox _host = FormFields.TextBox(T("z. B. raspberrypi", "e.g. raspberrypi"));
    private readonly TextBox _user = FormFields.TextBox(T("z. B. pi", "e.g. pi"));
    private readonly TextBox _password = new() { PasswordChar = '●' };
    private readonly CheckBox _ssh = FormFields.Check(T("SSH einschalten", "Turn on SSH"));
    private readonly CheckBox _keysOnly = FormFields.Check(T("Nur mit Schlüssel anmelden (kein Passwort über SSH)", "Sign in with a key only (no password over SSH)"));
    private readonly TextBox _keys = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64, Watermark = T("ssh-ed25519 AAAA… name@rechner", "ssh-ed25519 AAAA… name@computer") };
    private readonly StackPanel _sshFields = new();
    private readonly TextBox _wifi = FormFields.TextBox(T("Name des WLANs (SSID)", "Wi-Fi name (SSID)"));
    private readonly TextBox _wifiPassword = new() { PasswordChar = '●' };
    private readonly ComboBox _country = new() { ItemsSource = Countries, MinWidth = 100 };
    private readonly CheckBox _hidden = FormFields.Check(T("Verstecktes WLAN", "Hidden Wi-Fi"));
    private readonly StackPanel _wifiFields = new();
    private readonly TextBox _timeZone = FormFields.TextBox(T("z. B. Europe/Berlin", "e.g. Europe/Berlin"));
    private readonly TextBox _keyboard = FormFields.TextBox(T("z. B. de", "e.g. de"));

    public RaspberryPiEditor()
    {
        Margin = new Thickness(0, 12, 0, 0);
        MaxWidth = 680;
        HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(_password, T("Passwort des Benutzers", "User’s password"));
        AutomationProperties.SetName(_wifiPassword, T("WLAN-Passwort", "Wi-Fi password"));
        AutomationProperties.SetName(_keys, T("Öffentliche SSH-Schlüssel", "Public SSH keys"));
        AutomationProperties.SetName(_country, T("Land des WLANs", "Wi-Fi country"));
        _keys.FontFamily = MatTheme.MonoFont();
        _sshFields.Children.AddRange([_keysOnly, FormFields.Field(T("Öffentliche Schlüssel", "Public keys"), _keys, "SshPublicKeys", T("Einer pro Zeile.", "One per line."))]);
        _sshFields.Margin = new Thickness(28, 0, 0, 4);
        _wifiFields.Children.AddRange([
            FormFields.Field(T("WLAN-Passwort", "Wi-Fi password"), _wifiPassword, "WifiPassword",
                T("Nur auf diesem Gerät gespeichert; auf die Karte kommt nur der daraus berechnete Schlüssel.", "Saved on this device only; only the key computed from it goes onto the card.")),
            FormFields.Field(T("Land", "Country"), _country, "WifiCountry", T("Das Funkmodul sendet erst, wenn das Land gesetzt ist.", "The radio transmits only once the country is set.")),
            _hidden,
        ]);
        _fields.Children.AddRange([
            FormFields.Field(T("Rechnername", "Host name"), _host, "HostName", T("Unter diesem Namen ist der Pi im Netz erreichbar (name.local).", "The Pi can be reached in the network by this name (name.local).")),
            FormFields.Field(T("Benutzername", "User name"), _user, "PiUserName"),
            FormFields.Field(T("Passwort", "Password"), _password, "PiPassword", T("Auf die Karte kommt nur der Hash (SHA-512), nie das Passwort.", "Only the hash (SHA-512) goes onto the card, never the password.")),
            _ssh,
            _sshFields,
            FormFields.Field(T("WLAN", "Wi-Fi"), _wifi, "WifiName"),
            _wifiFields,
            FormFields.Field(T("Zeitzone", "Time zone"), _timeZone, "TimeZone"),
            FormFields.Field(T("Tastaturlayout", "Keyboard layout"), _keyboard, "KeyboardLayout"),
        ]);
        _enabled.IsCheckedChanged += (_, _) => UpdateVisibility();
        _ssh.IsCheckedChanged += (_, _) => UpdateVisibility();
        _wifi.TextChanged += (_, _) => UpdateVisibility();
        Children.Add(new TextBlock
        {
            Text = T("Wie im Raspberry Pi Imager: ThixFlash schreibt die Einrichtung in die Boot-Partition – passend zum System auf der Karte (firstrun.sh oder cloud-init).",
                "As in the Raspberry Pi Imager: ThixFlash writes the setup into the boot partition – matching the system on the card (firstrun.sh or cloud-init)."),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        }.Themed("MatText.Muted"));
        Children.Add(_enabled);
        Children.Add(_fields);
        Load(new RaspberryPiOptions());
    }

    public CheckBox EnabledCheck => _enabled;

    public TextBox HostBox => _host;

    public TextBox UserBox => _user;

    public TextBox PasswordBox => _password;

    public CheckBox SshCheck => _ssh;

    public TextBox WifiBox => _wifi;

    public TextBox WifiPasswordBox => _wifiPassword;

    public void Load(RaspberryPiOptions options)
    {
        _enabled.IsChecked = options.IsEnabled;
        _host.Text = options.HostName;
        _user.Text = options.UserName;
        _password.Text = options.Password;
        _ssh.IsChecked = options.EnableSsh;
        _keysOnly.IsChecked = options.SshKeysOnly;
        _keys.Text = options.SshPublicKeys;
        _wifi.Text = options.WifiName;
        _wifiPassword.Text = options.WifiPassword;
        _country.SelectedItem = Countries.Contains(options.WifiCountry) ? options.WifiCountry : "DE";
        _hidden.IsChecked = options.WifiHidden;
        _timeZone.Text = options.TimeZone.Length > 0 ? options.TimeZone : TimeZoneOfThisComputer();
        _keyboard.Text = options.KeyboardLayout.Length > 0 ? options.KeyboardLayout : KeyboardOfThisComputer();
        UpdateVisibility();
    }

    public RaspberryPiOptions Read() => new()
    {
        IsEnabled = _enabled.IsChecked == true,
        HostName = (_host.Text ?? "").Trim(),
        UserName = (_user.Text ?? "").Trim(),
        Password = _password.Text ?? "",
        EnableSsh = _ssh.IsChecked == true,
        SshKeysOnly = _keysOnly.IsChecked == true,
        SshPublicKeys = _keys.Text ?? "",
        WifiName = (_wifi.Text ?? "").Trim(),
        WifiPassword = _wifiPassword.Text ?? "",
        WifiCountry = _country.SelectedItem as string ?? "DE",
        WifiHidden = _hidden.IsChecked == true,
        TimeZone = (_timeZone.Text ?? "").Trim(),
        KeyboardLayout = (_keyboard.Text ?? "").Trim(),
    };

    private void UpdateVisibility()
    {
        _fields.IsVisible = _enabled.IsChecked == true;
        _sshFields.IsVisible = _ssh.IsChecked == true;
        _wifiFields.IsVisible = (_wifi.Text ?? "").Trim().Length > 0;
    }

    /// <summary>"Europe/Berlin" (Windows names are translated).</summary>
    private static string TimeZoneOfThisComputer()
    {
        var zone = TimeZoneInfo.Local.Id;
        if (OperatingSystem.IsWindows() && TimeZoneInfo.TryConvertWindowsIdToIanaId(zone, out var iana))
        {
            zone = iana;
        }

        return zone.Contains('/') ? zone : "";
    }

    /// <summary>"de" from the language of this computer.</summary>
    private static string KeyboardOfThisComputer() => System.Globalization.CultureInfo.CurrentCulture.Name switch
    {
        var name when name.StartsWith("de-CH", StringComparison.Ordinal) => "ch",
        var name when name.StartsWith("en-GB", StringComparison.Ordinal) => "gb",
        var name when name.StartsWith("en", StringComparison.Ordinal) => "us",
        var name when name.Length >= 2 => name[..2].ToLowerInvariant(),
        _ => "",
    };
}

/// <summary>
/// The setup of an Unraid stick (like Unraid's USB Creator): the name of the server and, instead of DHCP, a fixed address. Empty leaves the files
/// of the release as they are ("Tower", DHCP). One code base for page and profile form.
/// </summary>
public sealed class UnraidEditor : StackPanel
{
    private readonly TextBox _name = FormFields.TextBox("Tower");
    private readonly CheckBox _static = FormFields.Check(T("Feste IP-Adresse statt DHCP", "Fixed IP address instead of DHCP"));
    private readonly StackPanel _addressFields = new();
    private readonly TextBox _address = FormFields.TextBox(T("z. B. 192.168.1.10", "e.g. 192.168.1.10"));
    private readonly TextBox _netmask = FormFields.TextBox("255.255.255.0");
    private readonly TextBox _gateway = FormFields.TextBox(T("z. B. 192.168.1.1", "e.g. 192.168.1.1"));
    private readonly TextBox _dns = FormFields.TextBox(T("z. B. 192.168.1.1", "e.g. 192.168.1.1"));

    public UnraidEditor()
    {
        Margin = new Thickness(0, 12, 0, 0);
        MaxWidth = 680;
        HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(_name, T("Servername", "Server name"));
        AutomationProperties.SetName(_address, T("IP-Adresse", "IP address"));
        AutomationProperties.SetName(_netmask, T("Netzmaske", "Netmask"));
        AutomationProperties.SetName(_gateway, T("Gateway", "Gateway"));
        AutomationProperties.SetName(_dns, T("DNS-Server", "DNS server"));
        _addressFields.Children.AddRange([
            FormFields.Field(T("IP-Adresse", "IP address"), _address, "IpAddress"),
            FormFields.Field(T("Netzmaske", "Netmask"), _netmask, "Netmask"),
            FormFields.Field(T("Gateway", "Gateway"), _gateway, "Gateway", T("Meist der Router.", "Usually the router.")),
            FormFields.Field(T("DNS-Server", "DNS server"), _dns, "DnsServer", T("Meist auch der Router.", "Usually the router too.")),
        ]);
        _addressFields.Margin = new Thickness(28, 0, 0, 4);
        _static.IsCheckedChanged += (_, _) => _addressFields.IsVisible = _static.IsChecked == true;
        Children.Add(new TextBlock
        {
            Text = T("Wie in Unraids USB Creator: ThixFlash trägt den Namen in config/ident.cfg und die Adresse in config/network.cfg ein. Leer bleibt es bei „Tower“ und DHCP. Die Lizenz gehört zum Stick – nimm einen guten, er bleibt im Server stecken.",
                "As in Unraid’s USB Creator: ThixFlash enters the name in config/ident.cfg and the address in config/network.cfg. Left empty, it stays “Tower” and DHCP. The license belongs to the stick – take a good one, it stays plugged into the server."),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        }.Themed("MatText.Muted"));
        Children.AddRange([
            FormFields.Field(T("Servername", "Server name"), _name, "ServerName",
                T("Unter diesem Namen ist der Server im Netz erreichbar (höchstens 15 Zeichen).", "The server can be reached in the network by this name (at most 15 characters).")),
            _static,
            _addressFields,
        ]);
        Load(new UnraidOptions());
    }

    public TextBox NameBox => _name;

    public CheckBox StaticCheck => _static;

    public TextBox AddressBox => _address;

    public TextBox NetmaskBox => _netmask;

    public TextBox GatewayBox => _gateway;

    public TextBox DnsBox => _dns;

    public void Load(UnraidOptions options)
    {
        _name.Text = options.ServerName;
        _static.IsChecked = options.UseStaticAddress;
        _address.Text = options.IpAddress;
        _netmask.Text = options.Netmask.Length > 0 ? options.Netmask : "255.255.255.0";
        _gateway.Text = options.Gateway;
        _dns.Text = options.DnsServer;
        _addressFields.IsVisible = options.UseStaticAddress;
    }

    public UnraidOptions Read() => new()
    {
        ServerName = (_name.Text ?? "").Trim(),
        UseStaticAddress = _static.IsChecked == true,
        IpAddress = (_address.Text ?? "").Trim(),
        Netmask = (_netmask.Text ?? "").Trim(),
        Gateway = (_gateway.Text ?? "").Trim(),
        DnsServer = (_dns.Text ?? "").Trim(),
    };
}

/// <summary>
/// Own files that go onto the drive: a list (target on the drive, source, whether the profile carries it) with "Datei hinzufügen …",
/// "Ordner hinzufügen …" and "Entfernen". The target folder is asked in one field above. One code base for page and profile form.
/// </summary>
public sealed class FilesEditor : StackPanel
{
    private readonly List<InjectedFile> _files = [];
    private readonly ListBox _list = new() { MinHeight = 90, MaxHeight = 220 };
    private readonly TextBox _folder = FormFields.TextBox(T("leer = oberste Ebene, z. B. drivers", "empty = top level, e.g. drivers"));
    private readonly Button _addFile = PageLayout.Button("file", T("Datei hinzufügen …", "Add file …"));
    private readonly Button _addFolder = PageLayout.Button("folder", T("Ordner hinzufügen …", "Add folder …"));
    private readonly Button _remove = PageLayout.Button("x", T("Entfernen", "Remove"));
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap };

    public FilesEditor(bool forProfile)
    {
        ForProfile = forProfile;
        Margin = new Thickness(0, 12, 0, 0);
        MaxWidth = 680;
        HorizontalAlignment = HorizontalAlignment.Left;
        _list.Theme = Ui.Theme("MatList");
        _list.ItemContainerTheme = Ui.Theme("MatCardRow");
        AutomationProperties.SetName(_list, T("Eigene Dateien", "Custom files"));
        AutomationProperties.SetName(_folder, T("Zielordner auf dem Laufwerk", "Target folder on the drive"));
        _hint.Themed("MatText.Muted");
        _hint.Text = forProfile
            ? T("Kleine Dateien (bis 256 KB, z. B. Skripte, Konfigurationen) speichert das Profil selbst – sie sind auf jedem Gerät da. Größere Dateien und Ordner bleiben Pfade dieses Computers.",
                "The profile saves small files (up to 256 KB, e.g. scripts, configurations) itself – they are there on every device. Larger files and folders stay paths of this computer.")
            : T("Die Dateien kommen nach dem Schreiben auf das Laufwerk: im ISO-Modus auf die FAT32-Partition, bei einem Image mit Boot-Partition (z. B. Raspberry Pi) dorthin.",
                "The files go onto the drive after writing: in ISO mode onto the FAT32 partition, for an image with a boot partition (e.g. Raspberry Pi) there.");
        _addFile.Click += async (_, _) => await AddAsync(folder: false);
        _addFolder.Click += async (_, _) => await AddAsync(folder: true);
        _remove.Click += (_, _) =>
        {
            if (_list.SelectedIndex >= 0)
            {
                _files.RemoveAt(_list.SelectedIndex);
                Show();
            }
        };
        _list.SelectionChanged += (_, _) => _remove.IsEnabled = _list.SelectedIndex >= 0;
        var field = FormFields.Field(T("Dateien", "Files"), _list, "Files");
        Children.AddRange([
            _hint,
            FormFields.Field(T("Zielordner auf dem Laufwerk", "Target folder on the drive"), _folder, "TargetFolder"),
            field,
            new ActionBar { Children = { _addFile, _addFolder, _remove }, Margin = new Thickness(0, 2, 0, 0) },
        ]);
        Show();
    }

    public bool ForProfile { get; }

    public event EventHandler? Changed;

    public IReadOnlyList<InjectedFile> Files => _files;

    public ListBox List => _list;

    public void Load(IEnumerable<InjectedFile> files)
    {
        _files.Clear();
        _files.AddRange(files);
        Show();
    }

    /// <summary>Adds a file or folder of this computer (tests, drag and drop).</summary>
    public void Add(string sourcePath)
    {
        try
        {
            var folder = (_folder.Text ?? "").Trim();
            var file = ForProfile
                ? ProfileService.FileFor(sourcePath, folder)
                : new InjectedFile
                {
                    SourcePath = sourcePath,
                    TargetPath = (folder.Length > 0 ? folder.Replace('\\', '/').Trim('/') + "/" : "") + Path.GetFileName(sourcePath.TrimEnd('\\', '/')),
                };
            _files.RemoveAll(existing => string.Equals(existing.TargetPath, file.TargetPath, StringComparison.OrdinalIgnoreCase));
            _files.Add(file);
            FormErrors.ShowError(this, null, "");
            Show();
        }
        catch (BusinessException exception)
        {
            FormErrors.ShowError(this, "Files", exception.Message);
        }
    }

    private async Task AddAsync(bool folder)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        if (folder)
        {
            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = T("Ordner für das Laufwerk", "Folder for the drive"), AllowMultiple = false });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path)
            {
                Add(path);
            }

            return;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = T("Dateien für das Laufwerk", "Files for the drive"), AllowMultiple = true });
        foreach (var file in files)
        {
            if (file.TryGetLocalPath() is { } path)
            {
                Add(path);
            }
        }
    }

    private void Show()
    {
        _list.ItemsSource = _files.Select(file => (Control)new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = file.TargetPath, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock
                {
                    Text = file.IsEmbedded ? F("Im Profil gespeichert · {0} · auf allen Geräten", "Saved in the profile · {0} · on all devices", Ui.FormatSize(file.ContentBase64.Length * 3L / 4))
                        : Directory.Exists(file.SourcePath) ? F("Ordner {0} · nur dieses Gerät", "Folder {0} · this device only", file.SourcePath)
                        : ForProfile ? F("{0} · nur dieses Gerät", "{0} · this device only", file.SourcePath) : file.SourcePath,
                    FontSize = MatTokens.Type.FsXs,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                }.Themed("MatText.Muted"),
            },
        }).ToList();
        _remove.IsEnabled = _list.SelectedIndex >= 0;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
