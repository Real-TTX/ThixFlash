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
/// "Images herunterladen": the tabs Windows | Linux | Raspberry Pi, each a list with folders (a distribution, "Raspberry Pi OS (other)" …). The
/// chosen entry goes to the write page: it downloads the image – or, for Windows, opens Microsoft's page and waits for the browser's download.
/// Enter or a double click takes an entry, "Zurück" goes up a folder, Esc closes.
/// </summary>
public sealed class CatalogDialog : MatWindow
{
    private readonly TabControl _tabs = new();
    private readonly Dictionary<CatalogSection, CatalogList> _lists = [];
    private readonly InfoBar _message = new();
    private readonly Button _choose = PageLayout.Primary("download", "Herunterladen und wählen");
    private readonly Button _back = PageLayout.Button("back", "Zurück");
    private CatalogEntry? _chosen;

    internal CatalogDialog()
    {
        Title = "Images herunterladen";
        Width = 760;
        Height = 660;
        MinWidth = 560;
        MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Mat.Surface");
        var tabs = new List<TabItem>();
        foreach (var (section, header, name) in new[]
                 {
                     (CatalogSection.Windows, "Windows", "Windows-Images"),
                     (CatalogSection.Linux, "Linux", "Linux-Images"),
                     (CatalogSection.RaspberryPi, "Raspberry Pi", "Systeme für den Raspberry Pi"),
                 })
        {
            var list = new CatalogList(section, header, name);
            list.SelectionChanged += UpdateButtons;
            list.Activated += Take;
            _lists[section] = list;
            tabs.Add(new TabItem { Header = header, Content = list, Tag = section });
        }

        _tabs.ItemsSource = tabs;
        _tabs.SelectionChanged += async (_, e) =>
        {
            // the lists inside send their SelectionChanged up through the tabs too
            if (ReferenceEquals(e.Source, _tabs) && Current is { } list)
            {
                UpdateButtons();
                await LoadAsync(list.Section);
            }
        };
        _choose.Click += (_, _) => Take();
        _back.Click += (_, _) => GoUp();
        var close = new Button { Content = new IconLabel { Icon = "x", Text = "Abbrechen" }, IsCancel = true };
        close.Click += (_, _) => Close();

        var heading = new TextBlock { Text = "Images herunterladen", FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold };
        var intro = new TextBlock
        {
            Text = "Windows lädst du auf der Seite von Microsoft im Browser herunter (Sprache wählen, herunterladen) – ThixFlash nimmt das ISO, sobald es im "
                + "Download-Ordner liegt. Linux und die Systeme für den Raspberry Pi lädt ThixFlash selbst dorthin und prüft ihre Prüfsumme.",
            TextWrapping = TextWrapping.Wrap,
        }.Themed("MatText.Muted");
        var top = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 8), Children = { heading, intro, _message } };
        var actions = new ActionBar { Children = { _choose, _back, close }, Margin = new Thickness(0, 12, 0, 0) };
        var layout = new DockPanel { Margin = new Thickness(24, 22) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(actions, Dock.Bottom);
        layout.Children.AddRange([top, actions, _tabs]);
        Content = layout;
        UpdateButtons();
    }

    public TabControl Tabs => _tabs;

    /// <summary>"Herunterladen und wählen", "Öffnen" or "Im Browser herunterladen" – by the entry selected.</summary>
    public Button ChooseButton => _choose;

    public CatalogList ListOf(CatalogSection section) => _lists[section];

    /// <summary>Shows the dialog on the Windows tab; the entry chosen (null: closed without one).</summary>
    public static async Task<CatalogEntry?> ChooseAsync(Window owner)
    {
        var dialog = new CatalogDialog();
        dialog.Opened += async (_, _) => await dialog.LoadAsync(CatalogSection.Windows);
        await dialog.ShowDialog(owner);
        return dialog._chosen;
    }

    private CatalogList? Current => (_tabs.SelectedItem as TabItem)?.Content as CatalogList;

    /// <summary>Switches to a tab and loads its list the first time.</summary>
    internal async Task LoadAsync(CatalogSection section)
    {
        var list = _lists[section];
        if (!ReferenceEquals(Current, list))
        {
            _tabs.SelectedItem = _tabs.Items.OfType<TabItem>().First(tab => ReferenceEquals(tab.Content, list));
        }

        if (list.HasEntries || list.IsLoading)
        {
            return;
        }

        list.IsLoading = true;
        _message.Show("Die Liste wird geladen …", InfoSeverity.Info);
        try
        {
            var entries = await CatalogService.LoadAsync(section);
            _message.Hide();
            list.Show(list.RootName, entries);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            list.IsLoading = false;
            UpdateButtons();
        }
    }

    /// <summary>Opens a folder of the tab in front.</summary>
    internal async Task OpenAsync(CatalogEntry folder)
    {
        if (Current is not { } list)
        {
            return;
        }

        _message.Show($"{folder.Name} wird geladen …", InfoSeverity.Info);
        try
        {
            var entries = await CatalogService.LoadFolderAsync(folder);
            _message.Hide();
            list.Show(folder.Name, entries);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private async void Take()
    {
        if (Current?.Selected is not { } entry)
        {
            return;
        }

        if (entry.IsFolder)
        {
            await OpenAsync(entry);
            return;
        }

        _chosen = entry;
        Close();
    }

    private void GoUp()
    {
        Current?.GoUp();
        _message.Hide();
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var selected = Current?.Selected;
        _back.IsEnabled = Current?.CanGoUp == true;
        _choose.IsEnabled = selected is not null;
        if (_choose.Content is IconLabel label)
        {
            (label.Icon, label.Text) = selected switch
            {
                { IsFolder: true } => ("folder-open", "Öffnen"),
                { IsBrowserDownload: true } => ("external", "Im Browser herunterladen"),
                _ => ("download", "Herunterladen und wählen"),
            };
        }
    }
}

/// <summary>The list of one tab of "Images herunterladen": the folder it is in (above the list when it is not the top) and its entries.</summary>
public sealed class CatalogList : DockPanel
{
    private readonly TextBlock _path = new() { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 10, 0, 8) };
    private readonly Stack<(string Name, IReadOnlyList<CatalogEntry> Entries)> _folders = new();

    public CatalogList(CatalogSection section, string rootName, string accessibleName)
    {
        Section = section;
        RootName = rootName;
        List.Theme = Ui.Theme("MatList");
        List.ItemContainerTheme = Ui.Theme("MatCardRow");
        List.Margin = new Thickness(0, 8, 0, 0);
        AutomationProperties.SetName(List, accessibleName);
        _path.Themed("MatText.Muted");
        _path.IsVisible = false;
        List.SelectionChanged += (_, _) => SelectionChanged?.Invoke();
        List.DoubleTapped += (_, _) => Activated?.Invoke();
        List.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Activated?.Invoke();
            }
        };
        SetDock(_path, Dock.Top);
        Children.Add(_path);
        Children.Add(List);
    }

    public event Action? SelectionChanged;

    /// <summary>Enter or a double click on an entry.</summary>
    public event Action? Activated;

    public CatalogSection Section { get; }

    public string RootName { get; }

    public ListBox List { get; } = new();

    public bool HasEntries => _folders.Count > 0;

    internal bool IsLoading { get; set; }

    public bool CanGoUp => _folders.Count > 1;

    public CatalogEntry? Selected => (List.SelectedItem as ListBoxItem)?.Tag as CatalogEntry;

    /// <summary>The entries shown (of the folder in front).</summary>
    public IReadOnlyList<CatalogEntry> Entries => _folders.Count > 0 ? _folders.Peek().Entries : [];

    public void Show(string name, IReadOnlyList<CatalogEntry> entries)
    {
        _folders.Push((name, entries));
        Fill();
    }

    public void GoUp()
    {
        if (_folders.Count > 1)
        {
            _folders.Pop();
            Fill();
        }
    }

    /// <summary>Selects the entry of that name.</summary>
    public void Select(string name) =>
        List.SelectedItem = List.Items.OfType<ListBoxItem>().FirstOrDefault(item => (item.Tag as CatalogEntry)?.Name == name);

    private void Fill()
    {
        var (_, entries) = _folders.Peek();
        _path.Text = string.Join(" › ", _folders.Reverse().Select(folder => folder.Name));
        _path.IsVisible = CanGoUp;
        List.ItemsSource = entries.Select(entry => new ListBoxItem { Content = Row(entry), Tag = entry }).ToList();
        List.SelectedIndex = entries.Count > 0 ? 0 : -1;
        SelectionChanged?.Invoke();
        List.Focus();
    }

    private static Control Row(CatalogEntry entry)
    {
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = entry.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        if (entry.Description.Length > 0)
        {
            text.Children.Add(new TextBlock { Text = entry.Description, TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsSm }.Themed("MatText.Muted"));
        }

        var details = Details(entry);
        if (details.Length > 0)
        {
            text.Children.Add(new TextBlock { Text = details, FontSize = MatTokens.Type.FsXs, TextWrapping = TextWrapping.Wrap }.Themed("MatText.Faint"));
        }

        var icon = new MatIcon
        {
            Icon = entry.IsFolder ? "folder" : entry.IsBrowserDownload ? "external" : "download",
            Size = 18,
            VerticalAlignment = VerticalAlignment.Top,
        };
        icon.Use(MatIcon.ForegroundProperty, "Mat.AccentText");
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12 };
        row.Children.Add(icon);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        return row;
    }

    /// <summary>"x64 · Download 5,9 GB · Prüfsumme bekannt" – what is known before the download.</summary>
    private static string Details(CatalogEntry entry)
    {
        if (entry.IsFolder)
        {
            return entry.Description.Length > 0 ? "" : "Ordner";
        }

        var host = entry.IsBrowserDownload && Uri.TryCreate(entry.PageUrl, UriKind.Absolute, out var page) ? page.Host : "";
        return string.Join(" · ", new[]
        {
            entry.Architecture,
            entry.ReleaseDate,
            entry.DownloadSize > 0 ? $"Download {Ui.FormatSize(entry.DownloadSize)}" : "",
            entry.ImageSize > 0 && entry.ImageSize != entry.DownloadSize ? $"entpackt {Ui.FormatSize(entry.ImageSize)}" : "",
            host.Length > 0 ? $"im Browser auf {host}" : "",
            entry.DownloadSha256.Length > 0 || entry.ImageSha256.Length > 0 ? "mit Prüfsumme" : "",
            entry.SupportsSetup ? "Einrichtung möglich" : "",
        }.Where(part => part.Length > 0));
    }
}
