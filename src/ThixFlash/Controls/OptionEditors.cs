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
    private readonly CheckBox _hardware = FormFields.Check("Anforderungen entfernen: 4 GB RAM, Secure Boot und TPM 2.0 (Windows 11)");
    private readonly CheckBox _online = FormFields.Check("Kein Microsoft-Konto erzwingen (lokales Konto möglich)");
    private readonly CheckBox _createAccount = FormFields.Check("Lokales Konto anlegen");
    private readonly TextBox _accountName = FormFields.TextBox("z. B. Anna");
    private readonly MatFormField _accountField;
    private readonly CheckBox _regional = FormFields.Check("Sprache, Region, Zeitzone und Tastatur wie dieser Computer");
    private readonly CheckBox _privacy = FormFields.Check("Datenschutzfragen überspringen (keine Diagnosedaten senden)");
    private readonly CheckBox _bitLocker = FormFields.Check("Automatische BitLocker-Verschlüsselung abschalten");
    private readonly CheckBox _eula = FormFields.Check("Lizenzbedingungen nicht abfragen");

    public WindowsOptionsEditor()
    {
        Spacing = 2;
        Margin = new Thickness(0, 12, 0, 0);
        MaxWidth = 680;
        HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(_accountName, "Name des lokalen Kontos");
        _accountField = FormFields.Field("Name des Kontos", _accountName, "LocalAccountName", "Ohne Passwort – Windows fragt bei der ersten Anmeldung nach einem.");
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
            Text = "Windows Setup liest diese Antworten aus einer autounattend.xml, die ThixFlash auf den Stick legt.",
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

    private readonly CheckBox _enabled = FormFields.Check("Beim ersten Start einrichten");
    private readonly StackPanel _fields = new() { Spacing = 0 };
    private readonly TextBox _host = FormFields.TextBox("z. B. raspberrypi");
    private readonly TextBox _user = FormFields.TextBox("z. B. pi");
    private readonly TextBox _password = new() { PasswordChar = '●' };
    private readonly CheckBox _ssh = FormFields.Check("SSH einschalten");
    private readonly CheckBox _keysOnly = FormFields.Check("Nur mit Schlüssel anmelden (kein Passwort über SSH)");
    private readonly TextBox _keys = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64, Watermark = "ssh-ed25519 AAAA… name@rechner" };
    private readonly StackPanel _sshFields = new();
    private readonly TextBox _wifi = FormFields.TextBox("Name des WLANs (SSID)");
    private readonly TextBox _wifiPassword = new() { PasswordChar = '●' };
    private readonly ComboBox _country = new() { ItemsSource = Countries, MinWidth = 100 };
    private readonly CheckBox _hidden = FormFields.Check("Verstecktes WLAN");
    private readonly StackPanel _wifiFields = new();
    private readonly TextBox _timeZone = FormFields.TextBox("z. B. Europe/Berlin");
    private readonly TextBox _keyboard = FormFields.TextBox("z. B. de");

    public RaspberryPiEditor()
    {
        Margin = new Thickness(0, 12, 0, 0);
        MaxWidth = 680;
        HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(_password, "Passwort des Benutzers");
        AutomationProperties.SetName(_wifiPassword, "WLAN-Passwort");
        AutomationProperties.SetName(_keys, "Öffentliche SSH-Schlüssel");
        AutomationProperties.SetName(_country, "Land des WLANs");
        _keys.FontFamily = MatTheme.MonoFont();
        _sshFields.Children.AddRange([_keysOnly, FormFields.Field("Öffentliche Schlüssel", _keys, "SshPublicKeys", "Einer pro Zeile.")]);
        _sshFields.Margin = new Thickness(28, 0, 0, 4);
        _wifiFields.Children.AddRange([
            FormFields.Field("WLAN-Passwort", _wifiPassword, "WifiPassword", "Nur auf diesem Gerät gespeichert; auf die Karte kommt nur der daraus berechnete Schlüssel."),
            FormFields.Field("Land", _country, "WifiCountry", "Das Funkmodul sendet erst, wenn das Land gesetzt ist."),
            _hidden,
        ]);
        _fields.Children.AddRange([
            FormFields.Field("Rechnername", _host, "HostName", "Unter diesem Namen ist der Pi im Netz erreichbar (name.local)."),
            FormFields.Field("Benutzername", _user, "PiUserName"),
            FormFields.Field("Passwort", _password, "PiPassword", "Auf die Karte kommt nur der Hash (SHA-512), nie das Passwort."),
            _ssh,
            _sshFields,
            FormFields.Field("WLAN", _wifi, "WifiName"),
            _wifiFields,
            FormFields.Field("Zeitzone", _timeZone, "TimeZone"),
            FormFields.Field("Tastaturlayout", _keyboard, "KeyboardLayout"),
        ]);
        _enabled.IsCheckedChanged += (_, _) => UpdateVisibility();
        _ssh.IsCheckedChanged += (_, _) => UpdateVisibility();
        _wifi.TextChanged += (_, _) => UpdateVisibility();
        Children.Add(new TextBlock
        {
            Text = "Wie im Raspberry Pi Imager: ThixFlash schreibt die Einrichtung in die Boot-Partition – passend zum System auf der Karte (firstrun.sh oder cloud-init).",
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
    private readonly CheckBox _static = FormFields.Check("Feste IP-Adresse statt DHCP");
    private readonly StackPanel _addressFields = new();
    private readonly TextBox _address = FormFields.TextBox("z. B. 192.168.1.10");
    private readonly TextBox _netmask = FormFields.TextBox("255.255.255.0");
    private readonly TextBox _gateway = FormFields.TextBox("z. B. 192.168.1.1");
    private readonly TextBox _dns = FormFields.TextBox("z. B. 192.168.1.1");

    public UnraidEditor()
    {
        Margin = new Thickness(0, 12, 0, 0);
        MaxWidth = 680;
        HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(_name, "Servername");
        AutomationProperties.SetName(_address, "IP-Adresse");
        AutomationProperties.SetName(_netmask, "Netzmaske");
        AutomationProperties.SetName(_gateway, "Gateway");
        AutomationProperties.SetName(_dns, "DNS-Server");
        _addressFields.Children.AddRange([
            FormFields.Field("IP-Adresse", _address, "IpAddress"),
            FormFields.Field("Netzmaske", _netmask, "Netmask"),
            FormFields.Field("Gateway", _gateway, "Gateway", "Meist der Router."),
            FormFields.Field("DNS-Server", _dns, "DnsServer", "Meist auch der Router."),
        ]);
        _addressFields.Margin = new Thickness(28, 0, 0, 4);
        _static.IsCheckedChanged += (_, _) => _addressFields.IsVisible = _static.IsChecked == true;
        Children.Add(new TextBlock
        {
            Text = "Wie in Unraids USB Creator: ThixFlash trägt den Namen in config/ident.cfg und die Adresse in config/network.cfg ein. Leer bleibt es bei „Tower“ und DHCP. Die Lizenz gehört zum Stick – nimm einen guten, er bleibt im Server stecken.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        }.Themed("MatText.Muted"));
        Children.AddRange([
            FormFields.Field("Servername", _name, "ServerName", "Unter diesem Namen ist der Server im Netz erreichbar (höchstens 15 Zeichen)."),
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
    private readonly TextBox _folder = FormFields.TextBox("leer = oberste Ebene, z. B. drivers");
    private readonly Button _addFile = PageLayout.Button("file", "Datei hinzufügen …");
    private readonly Button _addFolder = PageLayout.Button("folder", "Ordner hinzufügen …");
    private readonly Button _remove = PageLayout.Button("x", "Entfernen");
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap };

    public FilesEditor(bool forProfile)
    {
        ForProfile = forProfile;
        Margin = new Thickness(0, 12, 0, 0);
        MaxWidth = 680;
        HorizontalAlignment = HorizontalAlignment.Left;
        _list.Theme = Ui.Theme("MatList");
        _list.ItemContainerTheme = Ui.Theme("MatCardRow");
        AutomationProperties.SetName(_list, "Eigene Dateien");
        AutomationProperties.SetName(_folder, "Zielordner auf dem Laufwerk");
        _hint.Themed("MatText.Muted");
        _hint.Text = forProfile
            ? "Kleine Dateien (bis 256 KB, z. B. Skripte, Konfigurationen) speichert das Profil selbst – sie sind auf jedem Gerät da. Größere Dateien und Ordner bleiben Pfade dieses Computers."
            : "Die Dateien kommen nach dem Schreiben auf das Laufwerk: im ISO-Modus auf die FAT32-Partition, bei einem Image mit Boot-Partition (z. B. Raspberry Pi) dorthin.";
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
        var field = FormFields.Field("Dateien", _list, "Files");
        Children.AddRange([
            _hint,
            FormFields.Field("Zielordner auf dem Laufwerk", _folder, "TargetFolder"),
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
            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Ordner für das Laufwerk", AllowMultiple = false });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path)
            {
                Add(path);
            }

            return;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Dateien für das Laufwerk", AllowMultiple = true });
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
                    Text = file.IsEmbedded ? $"Im Profil gespeichert · {Ui.FormatSize(file.ContentBase64.Length * 3L / 4)} · auf allen Geräten"
                        : Directory.Exists(file.SourcePath) ? $"Ordner {file.SourcePath} · nur dieses Gerät"
                        : $"{file.SourcePath}{(ForProfile ? " · nur dieses Gerät" : "")}",
                    FontSize = MatTokens.Type.FsXs,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                }.Themed("MatText.Muted"),
            },
        }).ToList();
        _remove.IsEnabled = _list.SelectedIndex >= 0;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
