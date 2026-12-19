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
/// The setup of a Raspberry Pi system, with the choices of the Raspberry Pi Imager: host name and region, user, SSH, Wi-Fi, Raspberry Pi Connect and the
/// interfaces. Only what the system of the image takes is shown (<see cref="Format"/>). One code base for page and profile form.
/// </summary>
public sealed class RaspberryPiEditor : StackPanel
{
    private readonly bool _forProfile;
    private readonly TextBlock _intro = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
    private readonly CheckBox _enabled = FormFields.Check(T("Beim ersten Start einrichten", "Set up at the first start"));
    private readonly StackPanel _fields = new() { Spacing = 0 };
    private readonly TextBox _host = FormFields.TextBox(T("z. B. raspberrypi", "e.g. raspberrypi"));
    private readonly ComboBox _timeZone = List(T("Zeitzone", "Time zone"));
    private readonly ComboBox _keyboard = List(T("Tastaturlayout", "Keyboard layout"));
    private readonly TextBox _user = FormFields.TextBox(T("z. B. pi", "e.g. pi"));
    private readonly TextBox _password = new() { PasswordChar = '●' };
    private readonly CheckBox _sudo = FormFields.Check(T("sudo ohne Passwort erlauben", "Allow sudo without a password"));
    private readonly CheckBox _ssh = FormFields.Check(T("SSH einschalten", "Turn on SSH"));
    private readonly CheckBox _keysOnly = FormFields.Check(T("Nur mit Schlüssel anmelden (kein Passwort über SSH)", "Sign in with a key only (no password over SSH)"));
    private readonly TextBox _keys = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64, Watermark = T("ssh-ed25519 AAAA… name@rechner", "ssh-ed25519 AAAA… name@computer") };
    private readonly Button _ownKeys = PageLayout.Button("key", T("Von diesem Computer", "From this computer"));
    private readonly Button _keyFile = PageLayout.Button("folder", T("Aus Datei …", "From file …"));
    private readonly StackPanel _sshFields = new();
    private readonly TextBox _wifi = FormFields.TextBox(T("leer: kein WLAN", "empty: no Wi-Fi"));
    private readonly ComboBox _security = List(T("Sicherheit des WLANs", "Wi-Fi security"));
    private readonly TextBox _wifiPassword = new() { PasswordChar = '●' };
    private readonly MatFormField _wifiPasswordField;
    private readonly ComboBox _country = List(T("Land des WLANs", "Wi-Fi country"));
    private readonly CheckBox _hidden = FormFields.Check(T("Verstecktes WLAN", "Hidden Wi-Fi"));
    private readonly StackPanel _wifiFields = new();
    private readonly TextBox _token = new() { Watermark = "rpuak_…" };
    private readonly StackPanel _connectFields = new();
    private readonly CheckBox _i2c = FormFields.Check("I²C");
    private readonly CheckBox _spi = FormFields.Check("SPI");
    private readonly CheckBox _oneWire = FormFields.Check("1-Wire");
    private readonly ComboBox _serial = List(T("Serielle Schnittstelle", "Serial port"));
    private readonly CheckBox _gadget = FormFields.Check(T("USB-Gadget-Modus (der Pi meldet sich am USB-Anschluss eines Computers als Netzwerkkarte)", "USB gadget mode (the Pi shows up at a computer’s USB port as a network card)"));
    private readonly StackPanel _interfaceFields = new();
    private PiSetupFormat _format = PiSetupFormat.CloudInitPi;

    public RaspberryPiEditor()
        : this(forProfile: false)
    {
    }

    public RaspberryPiEditor(bool forProfile)
    {
        _forProfile = forProfile;
        Margin = new Thickness(0, 12, 0, 0);
        MaxWidth = 680;
        HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(_password, T("Passwort des Benutzers", "User’s password"));
        AutomationProperties.SetName(_wifiPassword, T("WLAN-Passwort", "Wi-Fi password"));
        AutomationProperties.SetName(_keys, T("Öffentliche SSH-Schlüssel", "Public SSH keys"));
        AutomationProperties.SetName(_token, T("Auth-Schlüssel von Raspberry Pi Connect", "Auth key of Raspberry Pi Connect"));
        _keys.FontFamily = MatTheme.MonoFont();
        _token.FontFamily = MatTheme.MonoFont();
        Fill(_security, [
            new(nameof(PiWifiSecurity.Password), T("Mit Passwort (WPA2/WPA3) – die meisten Router", "With a password (WPA2/WPA3) – most routers")),
            new(nameof(PiWifiSecurity.Wpa3Only), T("Nur WPA3", "WPA3 only")),
            new(nameof(PiWifiSecurity.Open), T("Offen, ohne Passwort", "Open, without a password")),
        ]);
        Fill(_serial, [
            new(nameof(PiSerial.Unchanged), T("Wie das System es vorgibt", "As the system has it")),
            new(nameof(PiSerial.ConsoleAndHardware), T("Konsole und Hardware (UART)", "Console and hardware (UART)")),
            new(nameof(PiSerial.Console), T("Nur Konsole", "Console only")),
            new(nameof(PiSerial.Hardware), T("Nur Hardware (UART)", "Hardware (UART) only")),
        ]);

        _ownKeys.IsVisible = RaspberryPiService.PublicKeysOfThisComputer().Length > 0;
        _ownKeys.Click += (_, _) => AddKeys(RaspberryPiService.PublicKeysOfThisComputer());
        _keyFile.Click += async (_, _) => await AddKeyFileAsync();
        _sshFields.Children.AddRange([
            _keysOnly,
            FormFields.Field(T("Öffentliche Schlüssel", "Public keys"), _keys, "SshPublicKeys", T("Einer pro Zeile. Mit Schlüssel geht die Anmeldung ohne Passwort.", "One per line. With a key you sign in without a password.")),
            new ActionBar { Margin = new Thickness(0, 0, 0, 10), Children = { _ownKeys, _keyFile } },
        ]);
        _sshFields.Margin = new Thickness(28, 0, 0, 4);
        _wifiPasswordField = FormFields.Field(T("WLAN-Passwort", "Wi-Fi password"), _wifiPassword, "WifiPassword");
        _wifiFields.Children.AddRange([
            FormFields.Field(T("Sicherheit", "Security"), _security, "WifiSecurity"),
            _wifiPasswordField,
            FormFields.Field(T("Land", "Country"), _country, "WifiCountry", T("Das Funkmodul sendet erst, wenn das Land gesetzt ist.", "The radio transmits only once the country is set.")),
            _hidden,
        ]);

        var openConnect = PageLayout.Button("external", T("Auth-Schlüssel holen", "Get an auth key"));
        openConnect.Click += (_, _) => Ui.OpenExternal("https://connect.raspberrypi.com/");
        _connectFields.Children.AddRange([
            Section("Raspberry Pi Connect"),
            FormFields.Field(T("Auth-Schlüssel", "Auth key"), _token, "ConnectToken",
                T("Damit ist der Pi im Browser erreichbar (connect.raspberrypi.com). Der Schlüssel gilt für ein Gerät und wird nicht gespeichert. Leer: aus.",
                    "It makes the Pi reachable in the browser (connect.raspberrypi.com). The key is good for one device and is not saved. Empty: off.")),
            new ActionBar { Margin = new Thickness(0, 0, 0, 10), Children = { openConnect } },
        ]);
        _interfaceFields.Children.AddRange([
            Section(T("Schnittstellen", "Interfaces")),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24, Children = { _i2c, _spi, _oneWire } },
            FormFields.Field(T("Serielle Schnittstelle", "Serial port"), _serial, "Serial"),
            _gadget,
        ]);

        _fields.Children.AddRange([
            Section(T("Gerät und Region", "Device and region")),
            FormFields.Field(T("Rechnername", "Host name"), _host, "HostName", T("Unter diesem Namen ist der Pi im Netz erreichbar (name.local).", "The Pi can be reached in the network by this name (name.local).")),
            FormFields.Field(T("Zeitzone", "Time zone"), _timeZone, "TimeZone"),
            FormFields.Field(T("Tastaturlayout", "Keyboard layout"), _keyboard, "KeyboardLayout"),
            Section(T("Benutzer und SSH", "User and SSH")),
            FormFields.Field(T("Benutzername", "User name"), _user, "PiUserName"),
            FormFields.Field(T("Passwort", "Password"), _password, "PiPassword", T("Auf die Karte kommt nur der Hash (SHA-512), nie das Passwort.", "Only the hash (SHA-512) goes onto the card, never the password.")),
            _sudo,
            _ssh,
            _sshFields,
            Section(T("WLAN", "Wi-Fi")),
            FormFields.Field(T("Name (SSID)", "Name (SSID)"), _wifi, "WifiName"),
            _wifiFields,
            _connectFields,
            _interfaceFields,
        ]);
        _enabled.IsCheckedChanged += (_, _) => UpdateVisibility();
        _ssh.IsCheckedChanged += (_, _) => UpdateVisibility();
        _wifi.TextChanged += (_, _) => UpdateVisibility();
        _security.SelectionChanged += (_, _) => UpdateVisibility();
        Children.Add(_intro.Themed("MatText.Muted"));
        Children.Add(_enabled);
        Children.Add(_fields);
        Load(RaspberryPiService.ForThisComputer());
    }

    /// <summary>How the system of the image takes the setup: what it cannot do is not shown, None says so instead of the fields.</summary>
    public PiSetupFormat Format
    {
        get => _format;
        set
        {
            _format = value;
            UpdateVisibility();
        }
    }

    public CheckBox EnabledCheck => _enabled;

    public TextBox HostBox => _host;

    public TextBox UserBox => _user;

    public TextBox PasswordBox => _password;

    public CheckBox SshCheck => _ssh;

    public TextBox KeysBox => _keys;

    public Button OwnKeysButton => _ownKeys;

    public TextBox WifiBox => _wifi;

    public TextBox WifiPasswordBox => _wifiPassword;

    public ComboBox SecurityBox => _security;

    public TextBox ConnectBox => _token;

    public CheckBox GadgetCheck => _gadget;

    public CheckBox I2cCheck => _i2c;

    public void Load(RaspberryPiOptions options)
    {
        _enabled.IsChecked = options.IsEnabled;
        _host.Text = options.HostName;
        _user.Text = options.UserName;
        _password.Text = options.Password;
        _sudo.IsChecked = options.PasswordlessSudo;
        _ssh.IsChecked = options.EnableSsh;
        _keysOnly.IsChecked = options.SshKeysOnly;
        _keys.Text = options.SshPublicKeys;
        _wifi.Text = options.WifiName;
        _wifiPassword.Text = options.WifiPassword;
        _hidden.IsChecked = options.WifiHidden;
        _token.Text = options.ConnectToken;
        _i2c.IsChecked = options.EnableI2c;
        _spi.IsChecked = options.EnableSpi;
        _oneWire.IsChecked = options.EnableOneWire;
        _gadget.IsChecked = options.EnableUsbGadget;

        // a setup without a region (of an older profile) starts with the one of this computer
        var own = RaspberryPiService.ForThisComputer();
        Choose(_timeZone, RaspberryPiService.TimeZones.Select(zone => new Choice(zone, zone)), options.TimeZone.Length > 0 ? options.TimeZone : own.TimeZone);
        Choose(_keyboard, RaspberryPiService.KeyboardLayouts.Select(layout => new Choice(layout, layout)), options.KeyboardLayout.Length > 0 ? options.KeyboardLayout : own.KeyboardLayout);
        Choose(_country, RaspberryPiService.Countries.Select(country => new Choice(country, NameOfCountry(country))).OrderBy(choice => choice.Text, StringComparer.CurrentCulture), options.WifiCountry);
        Select(_security, options.WifiSecurity.ToString());
        Select(_serial, options.Serial.ToString());
        UpdateVisibility();
    }

    public RaspberryPiOptions Read() => new()
    {
        IsEnabled = _format != PiSetupFormat.None && _enabled.IsChecked == true,
        HostName = (_host.Text ?? "").Trim(),
        UserName = (_user.Text ?? "").Trim(),
        Password = _password.Text ?? "",
        PasswordlessSudo = _sudo.IsChecked == true,
        EnableSsh = _ssh.IsChecked == true,
        SshKeysOnly = _keysOnly.IsChecked == true,
        SshPublicKeys = _keys.Text ?? "",
        WifiName = (_wifi.Text ?? "").Trim(),
        WifiPassword = _wifiPassword.Text ?? "",
        WifiSecurity = Enum.TryParse<PiWifiSecurity>(ValueOf(_security), out var security) ? security : PiWifiSecurity.Password,
        WifiCountry = ValueOf(_country),
        WifiHidden = _hidden.IsChecked == true,
        TimeZone = ValueOf(_timeZone),
        KeyboardLayout = ValueOf(_keyboard),
        ConnectToken = _connectFields.IsVisible ? (_token.Text ?? "").Trim() : "",
        EnableI2c = _i2c.IsChecked == true,
        EnableSpi = _spi.IsChecked == true,
        EnableOneWire = _oneWire.IsChecked == true,
        Serial = Enum.TryParse<PiSerial>(ValueOf(_serial), out var serial) ? serial : PiSerial.Unchanged,
        EnableUsbGadget = _gadget.IsChecked == true,
    };

    private void UpdateVisibility()
    {
        var isPossible = _format != PiSetupFormat.None;
        _intro.Text = !isPossible
            ? T("Dieses System nimmt keine Einrichtung vom Computer an: es fragt beim ersten Start selbst oder hat eigene Dateien dafür. Mit Raspberry Pi OS und Ubuntu Server geht es.",
                "This system does not take a setup from the computer: it asks at the first start itself or has files of its own for it. Raspberry Pi OS and Ubuntu Server do.")
            : _forProfile
                ? T("Wie im Raspberry Pi Imager: ThixFlash schreibt die Einrichtung in die Boot-Partition. Die Passwörter bleiben auf diesem Gerät.",
                    "As in the Raspberry Pi Imager: ThixFlash writes the setup into the boot partition. The passwords stay on this device.")
                : T("Wie im Raspberry Pi Imager: ThixFlash schreibt die Einrichtung in die Boot-Partition und merkt sie sich auf diesem Gerät für die nächste Karte.",
                    "As in the Raspberry Pi Imager: ThixFlash writes the setup into the boot partition and remembers it on this device for the next card.");
        _enabled.IsVisible = isPossible;
        _fields.IsVisible = isPossible && _enabled.IsChecked == true;
        _sshFields.IsVisible = _ssh.IsChecked == true;
        _wifiFields.IsVisible = (_wifi.Text ?? "").Trim().Length > 0;
        _wifiPasswordField.IsVisible = ValueOf(_security) != nameof(PiWifiSecurity.Open);
        _wifiPasswordField.Hint = ValueOf(_security) == nameof(PiWifiSecurity.Wpa3Only)
            ? T("WPA3 braucht das Passwort selbst: es steht lesbar auf der Karte. Ältere Systeme können kein WPA3.", "WPA3 needs the password itself: it is readable on the card. Older systems cannot do WPA3.")
            : T("Auf die Karte kommt nur der daraus berechnete Schlüssel.", "Only the key computed from it goes onto the card.");

        // a key of Connect is good for one device: nothing for a profile
        _connectFields.IsVisible = _format == PiSetupFormat.CloudInitPi && !_forProfile;
        _interfaceFields.IsVisible = _format is PiSetupFormat.Script or PiSetupFormat.CloudInitPi;
        _gadget.IsVisible = _format == PiSetupFormat.CloudInitPi;
    }

    // ---- SSH keys -------------------------------------------------------------------------------------------------------

    private void AddKeys(string keys)
    {
        var known = (_keys.Text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _keys.Text = string.Join('\n', known.Concat(keys.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Distinct(StringComparer.Ordinal));
    }

    private async Task AddKeyFileAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Öffentlichen SSH-Schlüssel wählen", "Choose a public SSH key"),
            SuggestedStartLocation = await storage.TryGetFolderFromPathAsync(RaspberryPiService.KeyFolder),
            FileTypeFilter =
            [
                new FilePickerFileType(T("Öffentliche Schlüssel", "Public keys")) { Patterns = ["*.pub"] },
                new FilePickerFileType(T("Alle Dateien", "All files")) { Patterns = ["*"] },
            ],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path)
        {
            return;
        }

        try
        {
            AddKeys(RaspberryPiService.ReadPublicKeys(path));
            FormErrors.ShowError(this, null, "");
        }
        catch (BusinessException exception)
        {
            FormErrors.ShowError(this, exception.Field, exception.Message);
        }
    }

    // ---- lists ----------------------------------------------------------------------------------------------------------

    private static ComboBox List(string name)
    {
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, IsTextSearchEnabled = true };
        AutomationProperties.SetName(box, name);
        return box;
    }

    private static TextBlock Section(string title) =>
        new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 14, 0, 8) };

    private static void Fill(ComboBox box, IReadOnlyList<Choice> choices) => box.ItemsSource = choices;

    /// <summary>Fills a list and chooses a value; one that is not in it (typed into an older profile) comes along at the top.</summary>
    private static void Choose(ComboBox box, IEnumerable<Choice> choices, string value)
    {
        var all = choices.ToList();
        if (value.Length > 0 && all.All(choice => choice.Value != value))
        {
            all.Insert(0, new Choice(value, value));
        }

        Fill(box, all);
        Select(box, value);
    }

    private static void Select(ComboBox box, string value) => box.SelectedItem = box.ItemsSource?.OfType<Choice>().FirstOrDefault(choice => choice.Value == value);

    private static string ValueOf(ComboBox box) => (box.SelectedItem as Choice)?.Value ?? "";

    /// <summary>"Deutschland (DE)", in an English app "Germany (DE)" (DisplayName speaks the language of the system, not of the app).</summary>
    private static string NameOfCountry(string code)
    {
        try
        {
            var region = new System.Globalization.RegionInfo(code);
            return $"{T(region.DisplayName, region.EnglishName)} ({code})";
        }
        catch (ArgumentException)
        {
            return code;
        }
    }

    private sealed record Choice(string Value, string Text)
    {
        public override string ToString() => Text;
    }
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
