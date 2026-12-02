using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixFlash.Controls;
using ThixFlash.Core.Business;
using ThixFlash.Core.Models;

namespace ThixFlash.Dialogs;

/// <summary>
/// The systems for the Raspberry Pi (the catalog of the Raspberry Pi Imager): a list with folders ("Raspberry Pi OS (other)", …), the chosen one
/// is downloaded by the write page. Enter or a double click takes an entry, "Zurück" goes up a folder, Esc closes.
/// </summary>
public sealed class CatalogDialog : MatWindow
{
    private readonly ListBox _list = new();
    private readonly TextBlock _path = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly InfoBar _message = new();
    private readonly Button _choose = PageLayout.Primary("download", "Herunterladen und wählen");
    private readonly Button _back = PageLayout.Button("back", "Zurück");
    private readonly Stack<(string Name, IReadOnlyList<CatalogEntry> Entries)> _folders = new();
    private CatalogEntry? _chosen;

    private CatalogDialog()
    {
        Title = "Raspberry Pi OS und mehr";
        Width = 720;
        Height = 620;
        MinWidth = 520;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Mat.Surface");
        _list.Theme = Ui.Theme("MatList");
        _list.ItemContainerTheme = Ui.Theme("MatCardRow");
        AutomationProperties.SetName(_list, "Systeme");
        _path.Themed("MatText.Muted");
        _list.SelectionChanged += (_, _) => UpdateButtons();
        _list.DoubleTapped += (_, _) => Take();
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Take();
            }
        };
        _choose.Click += (_, _) => Take();
        _back.Click += (_, _) => GoUp();
        var close = new Button { Content = new IconLabel { Icon = "x", Text = "Abbrechen" }, IsCancel = true };
        close.Click += (_, _) => Close();

        var heading = new TextBlock { Text = "System für den Raspberry Pi", FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold };
        var intro = new TextBlock
        {
            Text = "Die Liste des Raspberry Pi Imagers (downloads.raspberrypi.com). Das Image wird in deinen Download-Ordner geladen; seine Prüfsumme prüft ThixFlash beim Schreiben.",
            TextWrapping = TextWrapping.Wrap,
        }.Themed("MatText.Muted");
        var top = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 12), Children = { heading, intro, _path, _message } };
        var actions = new ActionBar { Children = { _choose, _back, close }, Margin = new Thickness(0, 12, 0, 0) };
        var layout = new DockPanel { Margin = new Thickness(24, 22) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(actions, Dock.Bottom);
        layout.Children.AddRange([top, actions, _list]);
        Content = layout;
        UpdateButtons();
    }

    public ListBox List => _list;

    /// <summary>Shows the catalog; the entry chosen (null: closed without one).</summary>
    public static async Task<CatalogEntry?> ChooseAsync(Window owner)
    {
        var dialog = new CatalogDialog();
        dialog.Opened += async (_, _) => await dialog.LoadAsync();
        await dialog.ShowDialog(owner);
        return dialog._chosen;
    }

    internal async Task LoadAsync()
    {
        _message.Show("Der Katalog wird geladen …", InfoSeverity.Info);
        try
        {
            var entries = await CatalogService.LoadAsync();
            _message.Hide();
            Show("Alle Systeme", entries);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    internal void Show(string name, IReadOnlyList<CatalogEntry> entries)
    {
        _folders.Push((name, entries));
        Fill();
    }

    private void Fill()
    {
        var (_, entries) = _folders.Peek();
        _path.Text = string.Join(" › ", _folders.Reverse().Select(folder => folder.Name));
        _list.ItemsSource = entries.Select(entry => new ListBoxItem { Content = Row(entry), Tag = entry }).ToList();
        _list.SelectedIndex = entries.Count > 0 ? 0 : -1;
        UpdateButtons();
        _list.Focus();
    }

    private static Control Row(CatalogEntry entry)
    {
        var details = entry.IsFolder ? "Ordner"
            : string.Join(" · ", new[]
            {
                entry.ReleaseDate,
                entry.DownloadSize > 0 ? $"Download {Ui.FormatSize(entry.DownloadSize)}" : "",
                entry.ImageSize > 0 ? $"entpackt {Ui.FormatSize(entry.ImageSize)}" : "",
                entry.SupportsSetup ? "Einrichtung möglich" : "",
            }.Where(part => part.Length > 0));
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = entry.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        if (entry.Description.Length > 0)
        {
            text.Children.Add(new TextBlock { Text = entry.Description, TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsSm }.Themed("MatText.Muted"));
        }

        text.Children.Add(new TextBlock { Text = details, FontSize = MatTokens.Type.FsXs }.Themed("MatText.Faint"));
        var icon = new MatIcon { Icon = entry.IsFolder ? "folder" : "download", Size = 18, VerticalAlignment = VerticalAlignment.Top };
        icon.Use(MatIcon.ForegroundProperty, "Mat.AccentText");
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12 };
        row.Children.Add(icon);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        return row;
    }

    private CatalogEntry? Selected => (_list.SelectedItem as ListBoxItem)?.Tag as CatalogEntry;

    private async void Take()
    {
        if (Selected is not { } entry)
        {
            return;
        }

        if (!entry.IsFolder)
        {
            _chosen = entry;
            Close();
            return;
        }

        try
        {
            _message.Hide();
            Show(entry.Name, await CatalogService.LoadFolderAsync(entry));
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private void GoUp()
    {
        if (_folders.Count > 1)
        {
            _folders.Pop();
            Fill();
        }
    }

    private void UpdateButtons()
    {
        _back.IsEnabled = _folders.Count > 1;
        _choose.IsEnabled = Selected is not null;
        if (_choose.Content is IconLabel label)
        {
            label.Text = Selected?.IsFolder == true ? "Öffnen" : "Herunterladen und wählen";
        }
    }
}
