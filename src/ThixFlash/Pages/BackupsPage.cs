using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MatDesktop;
using ThixFlash.Controls;
using ThixFlash.Core.Business;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;
using ThixFlash.Dialogs;

namespace ThixFlash.Pages;

/// <summary>
/// "Sicherungen": the images made of drives (Create Image, like Win32 Disk Imager's "Read") – toolbar above, actions below (Neue Sicherung,
/// Wiederherstellen, Im Ordner zeigen, Vorhandene hinzufügen … Löschen) and the page of a new backup (<see cref="BackupForm"/>). Restoring is
/// writing the image: "Wiederherstellen" opens "Stick erstellen" with it.
/// </summary>
public sealed class BackupsPage : UserControl, IFlashPage
{
    private static readonly string[] Filters = ["Alle", "Datei vorhanden", "Datei fehlt"];
    private static readonly string[] Sorts = ["Neueste zuerst", "Nach Laufwerk", "Nach Größe"];

    private readonly ListToolbar _toolbar = new("Sicherungen suchen", Filters, Sorts);
    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly TextBlock _count = new();
    private readonly Button _newButton = PageLayout.Primary("archive", "Neue Sicherung");
    private readonly Button _restoreButton = PageLayout.Button("restore", "Wiederherstellen");
    private readonly Button _showButton = PageLayout.Button("folder-open", "Im Ordner zeigen");
    private readonly Button _addButton = PageLayout.Button("plus", "Vorhandene hinzufügen …");
    private readonly Button _deleteButton = PageLayout.Delete();
    private readonly Control _listView;
    private readonly BackupForm _form = new();
    private IReadOnlyList<HistoryEntry> _backups = [];

    public BackupsPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _table = new DataTable(
        [
            new TableColumn("Sicherung", new GridLength(3, GridUnitType.Star), row => DataTable.TwoLines(((HistoryEntry)row).ImageName, ((HistoryEntry)row).ImagePath, "archive")),
            new TableColumn("Laufwerk", new GridLength(2, GridUnitType.Star), row => DataTable.Text(((HistoryEntry)row).DriveName, muted: true)),
            new TableColumn("Größe", new GridLength(100), row => DataTable.Text(Ui.FormatSize(((HistoryEntry)row).Bytes), muted: true), HorizontalAlignment.Right),
            new TableColumn("Datei", new GridLength(110), row => DataTable.Badge(File.Exists(((HistoryEntry)row).ImagePath) ? "vorhanden" : "fehlt")),
            new TableColumn("Erstellt", new GridLength(140), row => DataTable.Text(Ui.FormatDateTime(((HistoryEntry)row).UpdateDate), muted: true)),
        ], "Sicherungen")
        {
            KeyOf = row => ((HistoryEntry)row).Id,
            EmptyText = "Noch keine Sicherungen. „Neue Sicherung“ liest einen Stick oder eine Speicherkarte in eine Image-Datei – zum Wiederherstellen oder Vervielfältigen.",
        };
        _table.SelectionChanged += (_, _) => UpdateActions();
        _table.RowActivated += (_, row) => Restore((HistoryEntry)row);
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

        _toolbar.Changed += (_, _) => Show();
        _listView = BuildList();
        Content = _listView;
        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind == EntityKind.History)
            {
                Ui.Post(Load);
            }
        };
        FlashService.Started += (_, _) => Ui.Post(UpdateActions);
        FlashService.Finished += (_, _) => Ui.Post(UpdateActions);
        Load();
    }

    public DataTable Table => _table;

    public ListToolbar Toolbar => _toolbar;

    public InfoBar Message => _message;

    public BackupForm Form => _form;

    public Button NewButton => _newButton;

    public Button RestoreButton => _restoreButton;

    public Button DeleteButton => _deleteButton;

    public IReadOnlyList<HistoryEntry> Backups => _backups;

    public void Refresh()
    {
        if (Content == _listView)
        {
            Load();
        }
        else
        {
            _form.Refresh();
        }
    }

    public void ShowList()
    {
        Content = _listView;
        Load();
    }

    /// <summary>The page of a new backup (of a drive when given).</summary>
    public void ShowNew(string? driveId = null)
    {
        Content = _form;
        _form.Load(driveId);
    }

    private void Load()
    {
        _backups = HistoryService.Backups();
        Show();
    }

    private void Show()
    {
        IEnumerable<HistoryEntry> shown = _backups.Where(entry => _toolbar.Matches(entry.ImageName, entry.DriveName, entry.ImagePath));
        shown = _toolbar.FilterIndex switch
        {
            1 => shown.Where(entry => File.Exists(entry.ImagePath)),
            2 => shown.Where(entry => !File.Exists(entry.ImagePath)),
            _ => shown,
        };
        shown = _toolbar.SortIndex switch
        {
            1 => shown.OrderBy(entry => entry.DriveName, StringComparer.CurrentCultureIgnoreCase),
            2 => shown.OrderByDescending(entry => entry.Bytes),
            _ => shown.OrderByDescending(entry => entry.UpdateDate),
        };
        var list = shown.ToList();
        _table.Items = list.Cast<object>().ToList();
        _count.Text = list.Count == _backups.Count ? Texts.Count(_backups.Count, "Sicherung", "Sicherungen") : $"{list.Count} von {_backups.Count} Sicherungen";
        UpdateActions();
    }

    private Control BuildList()
    {
        _newButton.Click += (_, _) => ShowNew();
        _restoreButton.Click += (_, _) =>
        {
            if (Selected() is { } entry)
            {
                Restore(entry);
            }
        };
        _showButton.Click += (_, _) =>
        {
            if (Selected() is { } entry && Path.GetDirectoryName(entry.ImagePath) is { } folder)
            {
                Ui.OpenExternal(folder);
            }
        };
        _addButton.Click += async (_, _) => await AddExistingAsync();
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        var actions = new ActionBar { Children = { _newButton, _restoreButton, _showButton, _addButton, _deleteButton } };
        return PageLayout.List("Sicherungen",
            "Ein Stick oder eine Speicherkarte als Image-Datei – etwa ein eingerichteter Raspberry Pi. Wiederherstellen schreibt sie zurück, auch auf ein anderes Laufwerk derselben Größe oder größer.",
            _toolbar, _message, _table, actions, _count);
    }

    private HistoryEntry? Selected() => _table.SelectedItems.Count == 1 ? _table.SelectedItem as HistoryEntry : null;

    private void UpdateActions()
    {
        var entry = Selected();
        _newButton.IsEnabled = !FlashService.IsBusy && AccessGuard.CanBackUp;
        _restoreButton.IsEnabled = entry is not null && File.Exists(entry.ImagePath) && !FlashService.IsBusy;
        _showButton.IsEnabled = entry is not null && File.Exists(entry.ImagePath);
        _deleteButton.IsEnabled = entry is not null;
    }

    private void Restore(HistoryEntry entry)
    {
        if (!File.Exists(entry.ImagePath))
        {
            _message.Show($"Die Datei „{entry.ImagePath}“ gibt es nicht mehr.", InfoSeverity.Warning);
            return;
        }

        if (Ui.WindowOf(this) is MainWindow window)
        {
            window.ShowWrite(entry.ImagePath);
        }
    }

    private async Task AddExistingAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Vorhandene Sicherung hinzufügen",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Images") { Patterns = ["*.img", "*.gz", "*.zip", "*.xz", "*.raw", "*.bin"] }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path)
        {
            return;
        }

        try
        {
            HistoryService.AddExistingBackup(path);
            _message.Show($"„{Path.GetFileName(path)}“ ist in der Liste.", InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private async Task DeleteAsync()
    {
        if (Selected() is not { } entry)
        {
            return;
        }

        var exists = File.Exists(entry.ImagePath);
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Sicherung löschen?",
                exists ? $"Die Datei „{entry.ImageName}“ ({Ui.FormatSize(new FileInfo(entry.ImagePath).Length)}) wird gelöscht. Das lässt sich nicht rückgängig machen."
                    : $"„{entry.ImageName}“ verschwindet aus der Liste (die Datei gibt es schon nicht mehr).",
                "Löschen", isDestructive: true))
        {
            return;
        }

        try
        {
            HistoryService.Delete(entry.Id, deleteFile: true);
            _message.Show($"„{entry.ImageName}“ ist gelöscht.", InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }
}

/// <summary>
/// The page of a new backup: the drive, where the file goes, its format, "nur belegte Bereiche"; "Sichern" starts it (with the progress card),
/// "Zurück" leaves.
/// </summary>
public sealed class BackupForm : UserControl
{
    private readonly InfoBar _message = new();
    private readonly InfoBar _result = new();
    private readonly ComboBox _drive = new() { MinWidth = 420 };
    private readonly TextBox _file = FormFields.TextBox("Wohin die Sicherung soll");
    private readonly Button _browse = PageLayout.Button("folder-open", "Wählen …");
    private readonly ComboBox _format = new() { MinWidth = 420, ItemsSource = Enum.GetValues<BackupFormat>().Select(Texts.BackupFormatName).ToList() };
    private readonly CheckBox _usedOnly = FormFields.Check("Nur bis zum Ende der letzten Partition (eine 8-GB-Installation auf einer 128-GB-Karte wird 8 GB groß)");
    private readonly JobPanel _job = new(JobKind.Backup);
    private readonly Button _start = PageLayout.Primary("archive", "Sichern");
    private readonly Button _back = PageLayout.Back();
    private readonly ActionBar _actions;

    public BackupForm()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        AutomationProperties.SetName(_drive, "Laufwerk");
        AutomationProperties.SetName(_file, "Datei der Sicherung");
        AutomationProperties.SetName(_format, "Format");
        _drive.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<TargetDrive>((drive, _) =>
            new TextBlock { Text = drive is null ? "" : $"{Texts.DriveLine(drive)} · {Texts.DriveKind(drive)}" }, supportsRecycling: false);
        _drive.SelectionChanged += (_, _) => SuggestFile();
        _format.SelectionChanged += (_, _) => SuggestFile(keepFolder: true);
        _browse.Click += async (_, _) => await BrowseAsync();
        _start.Click += async (_, _) => await StartAsync();
        _back.Click += (_, _) => Closed?.Invoke(this, null);
        _job.Ended += (_, outcome) =>
        {
            _actions!.IsVisible = true;
            var result = outcome.Result;
            if (result.Success)
            {
                Closed?.Invoke(this, $"{result.Message}{(result.Sha256.Length > 0 ? $" SHA-256: {result.Sha256}" : "")}");
            }
            else
            {
                _result.Show(result.Message, result.Cancelled ? InfoSeverity.Warning : InfoSeverity.Error);
            }
        };

        var fileRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        fileRow.Children.Add(_file);
        Grid.SetColumn(_browse, 1);
        fileRow.Children.Add(_browse);
        var fields = FormFields.Column(
            FormFields.Field("Laufwerk", _drive, "Drive"),
            FormFields.Field("Datei", fileRow, "File"),
            FormFields.Field("Format", _format, "Format"),
            _usedOnly);
        _actions = new ActionBar { Children = { _start, _back } };
        var title = new TextBlock { Text = "Neue Sicherung" };
        var subtitle = new TextBlock { Text = "Das Laufwerk wird Byte für Byte gelesen. Es bleibt dabei, wie es ist." };
        var body = new StackPanel { Spacing = 14, Children = { fields, _job, _result } };
        _result.Margin = new Thickness(0);
        Content = PageLayout.Form(PageLayout.Header(title, subtitle), _message, new ScrollViewer { Content = body }, _actions);
        DriveService.Changed += (_, _) => Ui.Post(FillDrives);
    }

    /// <summary>The form was left: the message for the list (null: "Zurück").</summary>
    public event EventHandler<string?>? Closed;

    public ComboBox DriveBox => _drive;

    public TextBox FileBox => _file;

    public ComboBox FormatBox => _format;

    public Button StartButton => _start;

    public InfoBar Message => _message;

    public void Load(string? driveId)
    {
        _message.Hide();
        _result.Hide();
        FormErrors.ShowError(this, null, "");
        _format.SelectedIndex = (int)SettingsService.Get().DefaultBackupFormat;
        _usedOnly.IsChecked = true;
        _file.Text = "";
        FillDrives();
        if (driveId is not null && DriveService.Offered.FirstOrDefault(drive => drive.Id == driveId) is { } wanted)
        {
            _drive.SelectedItem = wanted;
        }

        SuggestFile();
    }

    public void Refresh() => _ = Task.Run(DriveService.Refresh);

    public async Task StartAsync()
    {
        _message.Hide();
        _result.Hide();
        FormErrors.ShowError(this, null, "");
        FlashJob job;
        try
        {
            var path = (_file.Text ?? "").Trim();
            if (path.Length > 0 && File.Exists(path) && !await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Datei ersetzen?",
                    $"„{Path.GetFileName(path)}“ gibt es schon. Sie wird durch die neue Sicherung ersetzt.", "Ersetzen", isDestructive: true))
            {
                return;
            }

            job = FlashService.PrepareBackup(new BackupRequest((_drive.SelectedItem as TargetDrive)?.Id ?? "", path,
                (BackupFormat)Math.Max(0, _format.SelectedIndex), _usedOnly.IsChecked == true));
        }
        catch (BusinessException exception)
        {
            PageLayout.ShowError(this, null, _message, exception);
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

    private void FillDrives()
    {
        var chosen = (_drive.SelectedItem as TargetDrive)?.Id;
        var drives = DriveService.Offered;
        _drive.ItemsSource = drives;
        _drive.SelectedItem = drives.FirstOrDefault(drive => drive.Id == chosen) ?? (drives.Count == 1 ? drives[0] : null);
        _drive.PlaceholderText = drives.Count == 0 ? "Kein Laufwerk gefunden" : "Laufwerk wählen";
    }

    /// <summary>"Documents/ThixFlash/SanDisk-Ultra-2026-12-02.img.gz" (the folder the person chose stays).</summary>
    private void SuggestFile(bool keepFolder = false)
    {
        var current = (_file.Text ?? "").Trim();
        var folder = keepFolder && current.Length > 0 ? Path.GetDirectoryName(current) ?? SettingsService.BackupFolder() : SettingsService.BackupFolder();
        var drive = _drive.SelectedItem as TargetDrive;
        var name = drive is null ? "Sicherung" : string.Concat(drive.Name.Select(character => char.IsLetterOrDigit(character) ? character : '-')).Trim('-');
        var extension = Texts.BackupExtension((BackupFormat)Math.Max(0, _format.SelectedIndex));
        _file.Text = Path.Combine(folder, $"{name}-{Core.Infrastructure.AppClock.Today:yyyy-MM-dd}{extension}");
    }

    private async Task BrowseAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var extension = Texts.BackupExtension((BackupFormat)Math.Max(0, _format.SelectedIndex));
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Sicherung speichern unter",
            SuggestedFileName = Path.GetFileName(_file.Text ?? "Sicherung" + extension),
            DefaultExtension = extension.TrimStart('.'),
            ShowOverwritePrompt = false,
        });
        if (file?.TryGetLocalPath() is { } path)
        {
            _file.Text = path;
        }
    }
}
