using Avalonia;
using Avalonia.Controls;
using MatDesktop;
using ThixFlash.Controls;
using ThixFlash.Core.Business;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;
using ThixFlash.Dialogs;

namespace ThixFlash.Pages;

/// <summary>
/// "Profile": sticks "as I always make them" (synced through the cloud) – the toolbar above the table (search, filter, sort), the actions below
/// (Neues Profil, Stick erstellen, Bearbeiten, Duplizieren … Löschen) and the create/update page of one profile (<see cref="ProfileForm"/>).
/// The list follows every change of the profiles (also from the cloud).
/// </summary>
public sealed class ProfilesPage : UserControl, IFlashPage
{
    private static string[] Filters => [T("Alle", "All"), "Windows", "Linux", "Raspberry Pi", T("Mit eigenen Dateien", "With custom files")];
    private static string[] Sorts => [T("Nach Name", "By name"), T("Zuletzt geändert", "Last changed")];

    private readonly ListToolbar _toolbar = new(T("Profile suchen", "Search profiles"), Filters, Sorts);
    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly TextBlock _count = new();
    private readonly Button _newButton = PageLayout.Primary("plus", T("Neues Profil", "New profile"));
    private readonly Button _useButton = PageLayout.Button("rocket", T("Stick erstellen", "Create stick"));
    private readonly Button _editButton = PageLayout.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Button _duplicateButton = PageLayout.Button("copy", T("Duplizieren", "Duplicate"));
    private readonly Button _deleteButton = PageLayout.Delete();
    private readonly Control _listView;
    private readonly ProfileForm _form = new();
    private IReadOnlyList<Profile> _profiles = [];

    public ProfilesPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _table = new DataTable(
        [
            new TableColumn(T("Name", "Name"), new GridLength(3, GridUnitType.Star), row => DataTable.TwoLines(((Profile)row).Name, ((Profile)row).Description, Texts.FlavorIcon(((Profile)row).Flavor))),
            new TableColumn(T("Art", "Kind"), new GridLength(120), row => DataTable.Badge(Texts.ProfileKind((Profile)row))),
            new TableColumn(T("Image", "Image"), new GridLength(3, GridUnitType.Star), row => DataTable.Text(ImageText((Profile)row), muted: true)),
            new TableColumn("Cloud", new GridLength(150), row => DataTable.Text(Texts.CloudState(((Profile)row).SyncState), muted: true)),
            new TableColumn(T("Geändert", "Changed"), new GridLength(130), row => DataTable.Text(Texts.Ago(((Profile)row).UpdateDate), muted: true)),
        ], T("Profile", "Profiles"))
        {
            KeyOf = row => ((Profile)row).Id,
            EmptyText = T("Noch keine Profile. Lege eines mit „Neues Profil“ an – oder speichere die Einstellungen von „Stick erstellen“ mit „Als Profil speichern“.",
                "No profiles yet. Create one with “New profile” – or save the settings of “Create stick” with “Save as profile”."),
        };
        _table.SelectionChanged += (_, _) => UpdateActions();
        _table.RowActivated += (_, row) => ShowForm((Profile)row);

        _form.Closed += (_, result) =>
        {
            if (result is not null)
            {
                _message.Show(result.Message, InfoSeverity.Success);
            }
            else
            {
                _message.Hide();
            }

            ShowList();
            if (result?.Select is { } id && _profiles.FirstOrDefault(profile => profile.Id == id) is { } saved)
            {
                _table.SelectedItem = saved;
            }
        };

        _toolbar.Changed += (_, _) => Show();
        _listView = BuildList();
        Content = _listView;
        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind == EntityKind.Profile)
            {
                Ui.Post(Load);
            }
        };
        Load();
    }

    public DataTable Table => _table;

    public ListToolbar Toolbar => _toolbar;

    public InfoBar Message => _message;

    public ProfileForm Form => _form;

    public Button NewButton => _newButton;

    public Button UseButton => _useButton;

    public Button EditButton => _editButton;

    public Button DuplicateButton => _duplicateButton;

    public Button DeleteButton => _deleteButton;

    public IReadOnlyList<Profile> Profiles => _profiles;

    public void Refresh()
    {
        if (Content == _listView)
        {
            Load();
        }
    }

    public void ShowList()
    {
        Content = _listView;
        Load();
    }

    /// <summary>The form of a new profile, filled (from "Als Profil speichern" or empty).</summary>
    public void ShowNew(ProfileInput input)
    {
        Content = _form;
        _form.Load(null, input);
    }

    private void Load()
    {
        _profiles = ProfileService.List();
        Show();
    }

    private void Show()
    {
        IEnumerable<Profile> shown = _profiles.Where(profile => _toolbar.Matches(profile.Name, profile.Description, profile.ImageName));
        shown = _toolbar.FilterIndex switch
        {
            1 => shown.Where(profile => profile.Flavor == ImageFlavor.WindowsInstaller),
            2 => shown.Where(profile => profile.Flavor == ImageFlavor.Linux),
            3 => shown.Where(profile => profile.Flavor == ImageFlavor.RaspberryPi),
            4 => shown.Where(profile => profile.EmbeddedFiles.Count + profile.LocalFiles.Count > 0),
            _ => shown,
        };
        shown = _toolbar.SortIndex switch
        {
            1 => shown.OrderByDescending(profile => profile.UpdateDate),
            _ => shown.OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase),
        };
        var list = shown.ToList();
        _table.Items = list.Cast<object>().ToList();
        _count.Text = list.Count == _profiles.Count
            ? Texts.Count(_profiles.Count, T("Profil", "profile"), T("Profile", "profiles"))
            : F("{0} von {1} Profilen", "{0} of {1} profiles", list.Count, _profiles.Count);
        UpdateActions();
    }

    private Control BuildList()
    {
        _newButton.Click += (_, _) => ShowNew(new ProfileInput());
        _useButton.Click += (_, _) =>
        {
            if (Selected() is { } profile && Ui.WindowOf(this) is MainWindow window)
            {
                window.ShowWrite(profile);
            }
        };
        _editButton.Click += (_, _) =>
        {
            if (Selected() is { } profile)
            {
                ShowForm(profile);
            }
        };
        _duplicateButton.Click += (_, _) =>
        {
            if (Selected() is not { } profile)
            {
                return;
            }

            try
            {
                var copy = ProfileService.Duplicate(profile.Id);
                Load();
                _table.SelectedItem = _profiles.FirstOrDefault(other => other.Id == copy.Id);
                _message.Show(F("„{0}“ ist angelegt.", "“{0}” is created.", copy.Name), InfoSeverity.Success);
            }
            catch (BusinessException exception)
            {
                _message.Show(exception.Message, InfoSeverity.Error);
            }
        };
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        var actions = new ActionBar { Children = { _newButton, _useButton, _editButton, _duplicateButton, _deleteButton } };
        return PageLayout.List(T("Profile", "Profiles"),
            T("Ein Profil merkt sich einen Stick, wie du ihn immer machst: Image, Schreibweise, Windows-Optionen, Raspberry-Pi-Einrichtung und eigene Dateien – mit MatCloud auf allen Geräten.",
                "A profile remembers a stick the way you always make it: image, write mode, Windows options, Raspberry Pi setup and custom files – with MatCloud on all your devices."),
            _toolbar, _message, _table, actions, _count);
    }

    /// <summary>The form of a profile (snapshots, tests).</summary>
    public void ShowEdit(Profile profile) => ShowForm(profile);

    private void ShowForm(Profile profile)
    {
        Content = _form;
        _form.Load(profile, ProfileService.ToInput(profile));
    }

    private Profile? Selected() => _table.SelectedItems.Count == 1 ? _table.SelectedItem as Profile : null;

    private void UpdateActions()
    {
        var one = Selected() is not null;
        _useButton.IsEnabled = one && !FlashService.IsBusy;
        _editButton.IsEnabled = one;
        _duplicateButton.IsEnabled = one;
        _deleteButton.IsEnabled = one;
    }

    private async Task DeleteAsync()
    {
        if (Selected() is not { } profile)
        {
            return;
        }

        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Profil löschen?", "Delete profile?"),
                F("Das Profil „{0}“ wird gelöscht – auf allen Geräten der Cloud. Das Image und deine Dateien bleiben.",
                    "The profile “{0}” is deleted – on every device of the cloud. The image and your files stay.", profile.Name),
                T("Löschen", "Delete"), isDestructive: true))
        {
            return;
        }

        try
        {
            ProfileService.Delete(profile.Id);
            _message.Show(F("Das Profil „{0}“ ist gelöscht.", "The profile “{0}” is deleted.", profile.Name), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }

        Load();
    }

    /// <summary>"ubuntu.iso" or "ubuntu.iso (nicht auf diesem Gerät)".</summary>
    private static string ImageText(Profile profile) =>
        profile.ImageName.Length == 0 ? "–"
        : profile.ImagePath.Length > 0 && File.Exists(profile.ImagePath) ? profile.ImageName
        : F("{0} (nicht auf diesem Gerät)", "{0} (not on this device)", profile.ImageName);
}
