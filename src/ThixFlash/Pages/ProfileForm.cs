using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using MatDesktop;
using ThixFlash.Controls;
using ThixFlash.Core.Business;
using ThixFlash.Core.Models;
using ThixFlash.Dialogs;

namespace ThixFlash.Pages;

/// <summary>
/// The create/update page of a profile: tabs Allgemein (name, image, way of writing) | Windows | Raspberry Pi | Unraid | Eigene Dateien; buttons Speichern,
/// Stick erstellen (saves, then fills "Stick erstellen" with it), Zurück … Löschen. The business layer checks everything; an error shows at its
/// field (on its tab).
/// </summary>
public sealed class ProfileForm : UserControl
{
    private static readonly string[] Modes = ["Wie für das Image vorgeschlagen", ImageService.ModeName(WriteMode.Raw), ImageService.ModeName(WriteMode.Files), ImageService.ModeName(WriteMode.WindowsToGo)];

    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new();
    private readonly InfoBar _message = new();
    private readonly TabControl _tabs = new();
    private readonly TextBox _name = FormFields.TextBox("z. B. Windows 11 ohne TPM-Prüfung");
    private readonly TextBox _description = FormFields.TextBox("Wofür das Profil da ist");
    private readonly TextBox _image = FormFields.TextBox("Pfad der Image-Datei auf diesem Computer");
    private readonly Button _browse = PageLayout.Button("folder-open", "Wählen …");
    private readonly TextBox _url = FormFields.TextBox("https://… (wo es das Image gibt)");
    private readonly ComboBox _mode = new() { ItemsSource = Modes, MinWidth = 340 };
    private readonly ComboBox _scheme = new() { ItemsSource = new[] { Texts.SchemeName(PartitionScheme.Gpt), Texts.SchemeName(PartitionScheme.Mbr) }, MinWidth = 340 };
    private readonly TextBox _label = FormFields.TextBox("Name des Laufwerks");
    private readonly CheckBox _bios = FormFields.Check("Auch auf älteren PCs mit BIOS starten (nur Windows, MBR)");
    private readonly CheckBox _verify = FormFields.Check("Nach dem Schreiben prüfen");
    private readonly CheckBox _eject = FormFields.Check("Danach auswerfen");
    private readonly WindowsOptionsEditor _windows = new();
    private readonly RaspberryPiEditor _pi = new();
    private readonly UnraidEditor _unraid = new();
    private readonly FilesEditor _files = new(forProfile: true);
    private readonly Button _saveButton = PageLayout.Primary("save", "Speichern");
    private readonly Button _useButton = PageLayout.Button("rocket", "Stick erstellen");
    private readonly Button _deleteButton = PageLayout.Delete();
    private Profile? _profile;

    public ProfileForm()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        AutomationProperties.SetName(_name, "Name des Profils");
        AutomationProperties.SetName(_mode, "Schreibweise");
        AutomationProperties.SetName(_scheme, "Partitionsschema");
        _browse.Click += async (_, _) => await BrowseAsync();
        var imageRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        imageRow.Children.Add(_image);
        Grid.SetColumn(_browse, 1);
        imageRow.Children.Add(_browse);

        var general = FormFields.Column(
            FormFields.Field("Name", _name, "ProfileName"),
            FormFields.Field("Beschreibung", _description, "Description"),
            FormFields.Field("Image", imageRow, "Image", "Der Pfad gilt nur auf diesem Computer; andere Geräte sehen den Dateinamen."),
            FormFields.Field("Download-Adresse", _url, "ImageUrl", "Optional: wo es das Image gibt (für Geräte ohne die Datei)."),
            FormFields.Field("Schreibweise", _mode, "Mode"),
            FormFields.Field("Partitionsschema", _scheme, "Scheme", "Gilt für den ISO-Modus und Windows To Go."),
            FormFields.Field("Name des Laufwerks", _label, "VolumeLabel"),
            _bios,
            _verify,
            _eject);
        _tabs.ItemsSource = new[]
        {
            PageLayout.Tab("Allgemein", general),
            PageLayout.Tab("Windows", _windows),
            PageLayout.Tab("Raspberry Pi", _pi),
            PageLayout.Tab("Unraid", _unraid),
            PageLayout.Tab("Eigene Dateien", _files),
        };

        _saveButton.IsDefault = true;
        _saveButton.Click += (_, _) =>
        {
            if (Save() is { } profile)
            {
                Closed?.Invoke(this, new ProfileFormResult($"Das Profil „{profile.Name}“ ist gespeichert.", profile.Id));
            }
        };
        _useButton.Click += (_, _) =>
        {
            if (Save() is { } profile && Ui.WindowOf(this) is MainWindow window)
            {
                Closed?.Invoke(this, new ProfileFormResult($"Das Profil „{profile.Name}“ ist gespeichert.", profile.Id));
                window.ShowWrite(profile);
            }
        };
        var back = PageLayout.Back();
        back.Click += (_, _) => Closed?.Invoke(this, null);
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        Content = PageLayout.Form(PageLayout.Header(_title, _subtitle), _message, _tabs, new ActionBar { Children = { _saveButton, _useButton, back, _deleteButton } });
    }

    /// <summary>The form was left: what to tell on the list (and which profile to select), or null ("Zurück").</summary>
    public event EventHandler<ProfileFormResult?>? Closed;

    public TabControl Tabs => _tabs;

    public InfoBar Message => _message;

    public TextBox NameBox => _name;

    public TextBox ImageBox => _image;

    public ComboBox ModeBox => _mode;

    public WindowsOptionsEditor WindowsEditor => _windows;

    public RaspberryPiEditor RaspberryPiEditor => _pi;

    public UnraidEditor UnraidEditor => _unraid;

    public FilesEditor FilesEditor => _files;

    public Button SaveButton => _saveButton;

    public Button UseButton => _useButton;

    public Button DeleteButton => _deleteButton;

    public Profile? Current => _profile;

    public void Load(Profile? profile, ProfileInput input)
    {
        _profile = profile;
        _message.Hide();
        FormErrors.ShowError(this, null, "");
        _name.Text = input.Name;
        _description.Text = input.Description;
        _image.Text = input.ImagePath;
        _url.Text = input.ImageUrl;
        _mode.SelectedIndex = input.Mode is { } mode ? (int)mode + 1 : 0;
        _scheme.SelectedIndex = (int)input.Scheme;
        _label.Text = input.VolumeLabel;
        _bios.IsChecked = input.BiosBoot;
        _verify.IsChecked = input.Verify;
        _eject.IsChecked = input.Eject;
        _windows.Load(input.Windows);
        _pi.Load(input.RaspberryPi);
        _unraid.Load(input.Unraid);
        _files.Load(input.EmbeddedFiles.Concat(input.LocalFiles));
        _title.Text = profile is null ? "Neues Profil" : profile.Name;
        _subtitle.Text = profile is null
            ? "Ein Stick, wie du ihn immer machst – mit ThixCloud auf allen Geräten. Passwörter und Pfade dieses Computers bleiben hier."
            : profile.Description.Length > 0 ? profile.Description : $"Profil · {Texts.CloudState(profile.SyncState)}";
        _deleteButton.IsVisible = profile is not null;
        _tabs.SelectedIndex = 0;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _name.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    public ProfileInput Read() => new()
    {
        Name = _name.Text ?? "",
        Description = _description.Text ?? "",
        ImagePath = (_image.Text ?? "").Trim(),
        ImageUrl = (_url.Text ?? "").Trim(),
        Mode = _mode.SelectedIndex > 0 ? (WriteMode)(_mode.SelectedIndex - 1) : null,
        Scheme = (PartitionScheme)Math.Max(0, _scheme.SelectedIndex),
        VolumeLabel = _label.Text ?? "",
        BiosBoot = _bios.IsChecked == true,
        Verify = _verify.IsChecked == true,
        Eject = _eject.IsChecked == true,
        Windows = _windows.Read(),
        RaspberryPi = _pi.Read(),
        Unraid = _unraid.Read(),
        EmbeddedFiles = _files.Files.Where(file => file.IsEmbedded).ToList(),
        LocalFiles = _files.Files.Where(file => !file.IsEmbedded).ToList(),
    };

    /// <summary>Creates or updates the profile; null when the business layer refused it (the error shows at its field).</summary>
    public Profile? Save()
    {
        FormErrors.ShowError(this, null, "");
        _message.Hide();
        try
        {
            var input = Read();
            var profile = _profile is null ? ProfileService.Create(input) : ProfileService.Update(_profile.Id, input);
            _profile = profile;
            _title.Text = profile.Name;
            _deleteButton.IsVisible = true;
            return profile;
        }
        catch (BusinessException exception)
        {
            PageLayout.ShowError(this, _tabs, _message, exception);
            return null;
        }
    }

    private async Task BrowseAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Image für das Profil",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Images (ISO, IMG, gepackt)") { Patterns = ImageService.Patterns.ToList() }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
        {
            _image.Text = path;
            if ((_name.Text ?? "").Trim().Length == 0)
            {
                _name.Text = Path.GetFileNameWithoutExtension(path);
            }
        }
    }

    private async Task DeleteAsync()
    {
        if (_profile is not { } profile)
        {
            return;
        }

        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Profil löschen?",
                $"Das Profil „{profile.Name}“ wird gelöscht – auf allen Geräten der Cloud. Das Image und deine Dateien bleiben.", "Löschen", isDestructive: true))
        {
            return;
        }

        try
        {
            ProfileService.Delete(profile.Id);
            Closed?.Invoke(this, new ProfileFormResult($"Das Profil „{profile.Name}“ ist gelöscht.", null));
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }
}

/// <summary>What the profile form tells its list when it closes: a message, and the profile to select (or none).</summary>
public sealed record ProfileFormResult(string Message, Guid? Select);
