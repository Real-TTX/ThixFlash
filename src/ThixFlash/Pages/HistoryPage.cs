using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using ThixFlash.Controls;
using ThixFlash.Core.Business;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;
using ThixFlash.Dialogs;

namespace ThixFlash.Pages;

/// <summary>
/// "Verlauf": every job of this computer (written, backed up, formatted) with its result and checksum – toolbar above, actions below (Erneut
/// schreiben, Prüfsumme kopieren … Entfernen). It stays on this computer.
/// </summary>
public sealed class HistoryPage : UserControl, IFlashPage
{
    private static string[] Filters => [T("Alle", "All"), T("Geschrieben", "Written"), T("Sicherungen", "Backups"), T("Formatiert", "Formatted"), T("Fehlgeschlagen", "Failed")];
    private static string[] Sorts => [T("Neueste zuerst", "Newest first"), T("Älteste zuerst", "Oldest first"), T("Nach Laufwerk", "By drive")];

    private readonly ListToolbar _toolbar = new(T("Verlauf durchsuchen", "Search history"), Filters, Sorts);
    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly TextBlock _count = new();
    private readonly Button _againButton = PageLayout.Primary("rocket", T("Erneut schreiben", "Write again"));
    private readonly Button _copyButton = PageLayout.Button("copy", T("Prüfsumme kopieren", "Copy checksum"));
    private readonly Button _deleteButton = PageLayout.Delete(T("Entfernen", "Remove"));
    private IReadOnlyList<HistoryEntry> _entries = [];

    public HistoryPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _table = new DataTable(
        [
            new TableColumn(T("Wann", "When"), new GridLength(140), row => DataTable.Text(Ui.FormatDateTime(((HistoryEntry)row).UpdateDate))),
            new TableColumn(T("Was", "What"), new GridLength(3, GridUnitType.Star), row => DataTable.TwoLines(Texts.HistoryKind((HistoryEntry)row), What((HistoryEntry)row))),
            new TableColumn(T("Laufwerk", "Drive"), new GridLength(2, GridUnitType.Star), row => DataTable.Text(((HistoryEntry)row).DriveName, muted: true)),
            new TableColumn(T("Dauer", "Duration"), new GridLength(110), row => DataTable.Text(Texts.Duration(((HistoryEntry)row).Seconds), muted: true)),
            new TableColumn(T("Ergebnis", "Result"), new GridLength(140), row => new StateWord(Texts.HistoryState((HistoryEntry)row), Texts.HistoryToken((HistoryEntry)row))),
        ], T("Verlauf", "History"))
        {
            KeyOf = row => ((HistoryEntry)row).Id,
            EmptyText = T("Noch nichts geschrieben, gesichert oder formatiert.", "Nothing written, backed up or formatted yet."),
        };
        _table.SelectionChanged += (_, _) => UpdateActions();
        _table.RowActivated += (_, row) => _message.Show(((HistoryEntry)row).Message + (((HistoryEntry)row).Sha256.Length > 0 ? $"\nSHA-256: {((HistoryEntry)row).Sha256}" : ""), InfoSeverity.Info);
        _toolbar.Changed += (_, _) => Show();
        _againButton.Click += (_, _) =>
        {
            if (Selected() is { } entry && Ui.WindowOf(this) is MainWindow window)
            {
                window.ShowWrite(entry.ImagePath);
            }
        };
        _copyButton.Click += async (_, _) =>
        {
            if (Selected() is { Sha256.Length: > 0 } entry)
            {
                await Ui.CopyTextAsync(this, entry.Sha256);
                _message.Show(T("Die Prüfsumme (SHA-256) ist in der Zwischenablage.", "The checksum (SHA-256) is on the clipboard."), InfoSeverity.Success);
            }
        };
        _deleteButton.Click += async (_, _) => await RemoveAsync();
        Content = PageLayout.List(T("Verlauf", "History"),
            T("Was auf diesem Computer geschrieben, gesichert und formatiert wurde – mit Ergebnis und Prüfsumme. Der Verlauf bleibt auf diesem Gerät.",
                "What was written, backed up and formatted on this computer – with result and checksum. The history stays on this device."),
            _toolbar, _message, _table, new ActionBar { Children = { _againButton, _copyButton, _deleteButton } }, _count);
        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind == EntityKind.History)
            {
                Ui.Post(Load);
            }
        };
        Load();
    }

    public DataTable Table => _table;

    public ListToolbar Toolbar => _toolbar;

    public void Refresh() => Load();

    private void Load()
    {
        _entries = HistoryService.List();
        Show();
    }

    private void Show()
    {
        IEnumerable<HistoryEntry> shown = _entries.Where(entry => _toolbar.Matches(entry.ImageName, entry.DriveName, entry.ProfileName, entry.Message));
        shown = _toolbar.FilterIndex switch
        {
            1 => shown.Where(entry => entry.Kind == JobKind.Write),
            2 => shown.Where(entry => entry.Kind == JobKind.Backup),
            3 => shown.Where(entry => entry.Kind == JobKind.Format),
            4 => shown.Where(entry => !entry.Success),
            _ => shown,
        };
        shown = _toolbar.SortIndex switch
        {
            1 => shown.OrderBy(entry => entry.UpdateDate),
            2 => shown.OrderBy(entry => entry.DriveName, StringComparer.CurrentCultureIgnoreCase),
            _ => shown.OrderByDescending(entry => entry.UpdateDate),
        };
        var list = shown.ToList();
        _table.Items = list.Cast<object>().ToList();
        _count.Text = list.Count == _entries.Count ? Texts.Count(_entries.Count, T("Eintrag", "entry"), T("Einträge", "entries")) : F("{0} von {1} Einträgen", "{0} of {1} entries", list.Count, _entries.Count);
        UpdateActions();
    }

    private HistoryEntry? Selected() => _table.SelectedItems.Count == 1 ? _table.SelectedItem as HistoryEntry : null;

    private void UpdateActions()
    {
        var entry = Selected();
        _againButton.IsEnabled = entry is not null && entry.Kind != JobKind.Format && File.Exists(entry.ImagePath) && !FlashService.IsBusy;
        _copyButton.IsEnabled = entry is { Sha256.Length: > 0 };
        _deleteButton.IsEnabled = _table.SelectedItems.Count > 0;
    }

    private async Task RemoveAsync()
    {
        var entries = _table.SelectedItems.OfType<HistoryEntry>().ToList();
        if (entries.Count == 0 || !await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Aus dem Verlauf entfernen?", "Remove from the history?"),
                F("{0} verschwinden aus dem Verlauf. Images und Sicherungen bleiben als Dateien.", "{0} will be removed from the history. Images and backups stay as files.", EntryCount(entries.Count)),
                T("Entfernen", "Remove"), isDestructive: true))
        {
            return;
        }

        foreach (var entry in entries)
        {
            HistoryService.Delete(entry.Id);
        }

        _message.Show(F("{0} entfernt.", "{0} removed.", EntryCount(entries.Count)), InfoSeverity.Success);
    }

    /// <summary>"1 Eintrag", "3 Einträge".</summary>
    private static string EntryCount(int count) => Texts.Count(count, T("Eintrag", "entry"), T("Einträge", "entries"));

    private static string What(HistoryEntry entry) => entry.Kind switch
    {
        JobKind.Format => $"{Core.Imaging.FlashEngine.FileSystemName(entry.FileSystem)} · {entry.Message}",
        _ => $"{entry.ImageName}{(entry.ProfileName.Length > 0 ? F(" · Profil {0}", " · Profile {0}", entry.ProfileName) : "")}",
    };

    /// <summary>A state as dot and word (never colour alone).</summary>
    private sealed class StateWord : StackPanel
    {
        public StateWord(string word, string token)
        {
            Orientation = Orientation.Horizontal;
            Spacing = 8;
            var dot = new Avalonia.Controls.Shapes.Ellipse { Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center };
            dot.Use(Avalonia.Controls.Shapes.Shape.FillProperty, token);
            Children.Add(dot);
            Children.Add(new TextBlock { Text = word, VerticalAlignment = VerticalAlignment.Center });
        }
    }
}
