using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using ThixFlash.Controls;
using ThixFlash.Core.Business;
using ThixFlash.Core.Models;
using ThixFlash.Dialogs;

namespace ThixFlash.Pages;

/// <summary>
/// "Laufwerke": the sticks, cards and (when shown) external disks plugged in – toolbar above (search, filter, sort, "Externe Festplatten
/// anzeigen"), actions below (Stick erstellen, Sichern, Formatieren, Auswerfen) and the page that formats a drive (<see cref="FormatForm"/>):
/// a stick that was a Linux installer becomes a normal stick again.
/// </summary>
public sealed class DrivesPage : UserControl, IFlashPage
{
    private static string[] Filters => [T("Alle", "All"), T("USB-Sticks", "USB sticks"), T("Speicherkarten", "Memory cards"), T("Externe Festplatten", "External disks")];
    private static string[] Sorts => [T("Nach Nummer", "By number"), T("Nach Größe", "By size"), T("Nach Name", "By name")];

    private readonly ListToolbar _toolbar = new(T("Laufwerke suchen", "Search drives"), Filters, Sorts);
    private readonly CheckBox _external = new() { Content = T("Externe Festplatten anzeigen", "Show external disks") };
    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly TextBlock _count = new();
    private readonly TextBlock _hint = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly Button _writeButton = PageLayout.Primary("rocket", T("Stick erstellen", "Create stick"));
    private readonly Button _backupButton = PageLayout.Button("archive", T("Sichern", "Back up"));
    private readonly Button _formatButton = PageLayout.Button("broom", T("Formatieren", "Format"));
    private readonly Button _ejectButton = PageLayout.Button("upload", T("Auswerfen", "Eject"));
    private readonly Control _listView;
    private readonly FormatForm _form = new();
    private IReadOnlyList<TargetDrive> _drives = [];
    private bool _filling;

    public DrivesPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _table = new DataTable(
        [
            new TableColumn(T("Laufwerk", "Drive"), new GridLength(3, GridUnitType.Star), row => DataTable.TwoLines(((TargetDrive)row).Name, ((TargetDrive)row).Id, Texts.DriveIcon((TargetDrive)row))),
            new TableColumn(T("Art", "Kind"), new GridLength(150), row => DataTable.Badge(Texts.DriveKind((TargetDrive)row))),
            new TableColumn(T("Größe", "Size"), new GridLength(100), row => DataTable.Text(Ui.FormatSize(((TargetDrive)row).Size)), HorizontalAlignment.Right),
            new TableColumn("Volumes", new GridLength(2, GridUnitType.Star), row => DataTable.Text(VolumesText((TargetDrive)row), muted: true)),
            new TableColumn(T("Anschluss", "Connection"), new GridLength(110), row => DataTable.Text(Texts.BusName(((TargetDrive)row).Bus), muted: true)),
        ], T("Laufwerke", "Drives"))
        {
            KeyOf = row => ((TargetDrive)row).Id,
            EmptyText = Texts.DriveHint(0),
        };
        _table.SelectionChanged += (_, _) => UpdateActions();
        _table.RowActivated += (_, row) => Window()?.ShowWrite(driveId: ((TargetDrive)row).Id);
        AutomationProperties.SetName(_external, T("Externe Festplatten anzeigen", "Show external disks"));
        _external.IsCheckedChanged += (_, _) =>
        {
            if (_filling)
            {
                return;
            }

            try
            {
                SettingsService.Update(settings => settings with { ShowExternalDisks = _external.IsChecked == true });
            }
            catch (BusinessException exception)
            {
                _message.Show(exception.Message, InfoSeverity.Error);
            }
        };
        _toolbar.AddExtra(_external);
        _toolbar.Changed += (_, _) => Show();
        _form.Closed += (_, message) =>
        {
            if (message is not null)
            {
                _message.Show(message, InfoSeverity.Success);
            }
            else
            {
                _message.Hide();
            }

            ShowList();
        };
        _hint.Themed("MatText.Muted");
        _listView = BuildList();
        Content = _listView;
        DriveService.Changed += (_, _) => Ui.Post(Load);
        SettingsService.Changed += (_, _) => Ui.Post(Load);
        FlashService.Started += (_, _) => Ui.Post(UpdateActions);
        FlashService.Finished += (_, _) => Ui.Post(UpdateActions);
        Load();
    }

    public DataTable Table => _table;

    public ListToolbar Toolbar => _toolbar;

    public CheckBox ExternalCheck => _external;

    public InfoBar Message => _message;

    public FormatForm Form => _form;

    public Button FormatButton => _formatButton;

    public Button EjectButton => _ejectButton;

    public void Refresh()
    {
        Load();
        _ = Task.Run(DriveService.Refresh);
    }

    public void ShowList()
    {
        Content = _listView;
        Load();
    }

    public void ShowFormat(TargetDrive drive)
    {
        Content = _form;
        _form.Load(drive);
    }

    private void Load()
    {
        _filling = true;
        _external.IsChecked = SettingsService.Get().ShowExternalDisks;
        _external.IsEnabled = !AccessPolicy.AreExternalDisksDisabled && !AccessPolicy.IsConfigurationLocked;
        _filling = false;
        _drives = DriveService.Offered;
        Show();
    }

    private void Show()
    {
        IEnumerable<TargetDrive> shown = _drives.Where(drive => _toolbar.Matches(drive.Name, drive.MountPoints, drive.Labels, drive.Id));
        shown = _toolbar.FilterIndex switch
        {
            1 => shown.Where(drive => drive.Bus == DriveBus.Usb && !drive.IsExternalDisk),
            2 => shown.Where(drive => drive.Bus == DriveBus.SdCard),
            3 => shown.Where(drive => drive.IsExternalDisk),
            _ => shown,
        };
        shown = _toolbar.SortIndex switch
        {
            1 => shown.OrderByDescending(drive => drive.Size),
            2 => shown.OrderBy(drive => drive.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => shown.OrderBy(drive => drive.Number),
        };
        var list = shown.ToList();
        _table.EmptyText = Texts.DriveHint(DriveService.HiddenExternalDisks);
        _table.Items = list.Cast<object>().ToList();
        _count.Text = Texts.Count(list.Count, T("Laufwerk", "drive"), T("Laufwerke", "drives"));
        UpdateActions();
    }

    private Control BuildList()
    {
        _writeButton.Click += (_, _) =>
        {
            if (Selected() is { } drive)
            {
                Window()?.ShowWrite(driveId: drive.Id);
            }
        };
        _backupButton.Click += (_, _) =>
        {
            if (Selected() is { } drive)
            {
                Window()?.ShowBackups(newBackup: true, driveId: drive.Id);
            }
        };
        _formatButton.Click += (_, _) =>
        {
            if (Selected() is { } drive)
            {
                ShowFormat(drive);
            }
        };
        _ejectButton.Click += async (_, _) =>
        {
            if (Selected() is not { } drive)
            {
                return;
            }

            try
            {
                await DriveService.EjectAsync(drive.Id);
                _message.Show(F("„{0}“ kann jetzt abgezogen werden.", "“{0}” can be unplugged now.", drive.Name), InfoSeverity.Success);
            }
            catch (BusinessException exception)
            {
                _message.Show(exception.Message, InfoSeverity.Error);
            }
        };
        var actions = new ActionBar { Children = { _writeButton, _backupButton, _formatButton, _ejectButton } };
        return PageLayout.List(T("Laufwerke", "Drives"),
            T("USB-Sticks, Speicherkarten und – wenn eingeschaltet – externe Festplatten. Interne Festplatten und das System zeigt und beschreibt ThixFlash nie.",
                "USB sticks, memory cards and – when turned on – external disks. ThixFlash never shows or writes internal disks and the system."),
            _toolbar, _message, _table, actions, _count);
    }

    private TargetDrive? Selected() => _table.SelectedItems.Count == 1 ? _table.SelectedItem as TargetDrive : null;

    private void UpdateActions()
    {
        var drive = Selected();
        var busy = FlashService.IsBusy;
        _writeButton.IsEnabled = drive is not null && !busy && AccessGuard.WhyNotWritable(drive) is null;
        _formatButton.IsEnabled = _writeButton.IsEnabled;
        _backupButton.IsEnabled = drive is not null && !busy && AccessGuard.WhyNotReadable(drive) is null;
        _ejectButton.IsEnabled = drive is not null && !busy;
    }

    private MainWindow? Window() => Ui.WindowOf(this) as MainWindow;

    private static string VolumesText(TargetDrive drive) =>
        drive.Volumes.Count == 0 ? "–" : string.Join(", ", drive.Volumes.Select(volume =>
            string.Join(" ", new[] { volume.MountPoint, volume.Label.Length > 0 ? F("„{0}“", "“{0}”", volume.Label) : "", volume.FileSystem }.Where(part => part.Length > 0))));
}

/// <summary>
/// Formats a drive: one partition with FAT32 (ThixFlash's own, no 32-GB limit), exFAT or NTFS (Windows), GPT or MBR, a name. "Formatieren"
/// asks first (everything on it is lost), the progress shows in the card, "Zurück" leaves.
/// </summary>
public sealed class FormatForm : UserControl
{
    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new();
    private readonly InfoBar _message = new();
    private readonly InfoBar _result = new();
    private readonly ComboBox _fileSystem = new() { MinWidth = 380 };
    private readonly ComboBox _scheme = new() { MinWidth = 380, ItemsSource = new[] { Texts.SchemeName(PartitionScheme.Gpt), Texts.SchemeName(PartitionScheme.Mbr) } };
    private readonly TextBox _label = FormFields.TextBox(T("z. B. USB", "e.g. USB"));
    private readonly CheckBox _eject = FormFields.Check(T("Danach auswerfen", "Eject afterwards"));
    private readonly JobPanel _job = new(JobKind.Format);
    private readonly Button _start = PageLayout.Primary("broom", T("Formatieren", "Format"));
    private readonly ActionBar _actions;
    private TargetDrive? _drive;

    public FormatForm()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        AutomationProperties.SetName(_fileSystem, T("Dateisystem", "File system"));
        AutomationProperties.SetName(_label, T("Name", "Name"));
        var systems = new List<FormatFileSystem> { FormatFileSystem.Fat32, FormatFileSystem.ExFat };
        if (OperatingSystem.IsWindows())
        {
            systems.Add(FormatFileSystem.Ntfs);
        }

        _fileSystem.ItemsSource = systems.Select(Texts.FileSystemName).ToList();
        _start.Click += async (_, _) => await StartAsync();
        var back = PageLayout.Back();
        back.Click += (_, _) => Closed?.Invoke(this, null);
        _job.Ended += (_, outcome) =>
        {
            _actions!.IsVisible = true;
            if (outcome.Result.Success)
            {
                Closed?.Invoke(this, outcome.Result.Message);
            }
            else
            {
                _result.Show(outcome.Result.Message, outcome.Result.Cancelled ? InfoSeverity.Warning : InfoSeverity.Error);
            }
        };
        var fields = FormFields.Column(
            FormFields.Field(T("Dateisystem", "File system"), _fileSystem, "FileSystem", T("FAT32 liest jedes Gerät (Autoradio, Fernseher, Drucker), exFAT nimmt Dateien über 4 GB.", "Every device reads FAT32 (car radio, TV, printer), exFAT takes files over 4 GB.")),
            FormFields.Field(T("Partitionsschema", "Partition scheme"), _scheme, "Scheme"),
            FormFields.Field(T("Name", "Name"), _label, "Label", T("Höchstens 11 Zeichen bei FAT32.", "At most 11 characters with FAT32.")),
            _eject);
        _actions = new ActionBar { Children = { _start, back } };
        _result.Margin = new Thickness(0);
        Content = PageLayout.Form(PageLayout.Header(_title, _subtitle), _message, new ScrollViewer { Content = new StackPanel { Spacing = 14, Children = { fields, _job, _result } } }, _actions);
    }

    public event EventHandler<string?>? Closed;

    public ComboBox FileSystemBox => _fileSystem;

    public TextBox LabelBox => _label;

    public Button StartButton => _start;

    public InfoBar Message => _message;

    public void Load(TargetDrive drive)
    {
        _drive = drive;
        _message.Hide();
        _result.Hide();
        FormErrors.ShowError(this, null, "");
        _title.Text = F("{0} formatieren", "Format {0}", drive.Name);
        _subtitle.Text = F("{0} – alles darauf wird gelöscht.", "{0} – everything on it is deleted.",
            $"{Texts.DriveKind(drive)} · {Ui.FormatSize(drive.Size)}{(drive.MountPoints.Length > 0 ? " · " + drive.MountPoints : "")}");
        _fileSystem.SelectedIndex = drive.Size > 64L * 1024 * 1024 * 1024 ? 1 : 0;
        _scheme.SelectedIndex = (int)PartitionScheme.Mbr;
        _label.Text = "USB";
        _eject.IsChecked = SettingsService.Get().EjectWhenDone;
    }

    public async Task StartAsync(bool confirmed = false)
    {
        if (_drive is not { } drive)
        {
            return;
        }

        _message.Hide();
        _result.Hide();
        FlashJob job;
        try
        {
            job = FlashService.PrepareFormat(new FormatRequest(drive.Id, (FormatFileSystem)Math.Max(0, _fileSystem.SelectedIndex),
                (PartitionScheme)Math.Max(0, _scheme.SelectedIndex), _label.Text ?? "", _eject.IsChecked == true));
        }
        catch (BusinessException exception)
        {
            PageLayout.ShowError(this, null, _message, exception);
            return;
        }

        if (!confirmed && !await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Laufwerk formatieren?", "Format the drive?"),
                F("Alles auf „{0}“ ({1}) wird gelöscht.", "Everything on “{0}” ({1}) is deleted.", drive.Name, Ui.FormatSize(drive.Size)), T("Formatieren", "Format"), isDestructive: true))
        {
            return;
        }

        _actions.IsVisible = false;
        try
        {
            await FlashService.RunAsync(job);
        }
        catch (BusinessException exception)
        {
            _actions.IsVisible = true;
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }
}
