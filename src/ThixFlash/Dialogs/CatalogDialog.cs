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
/// "Images herunterladen": the tabs of the catalog (catalog/images.json: Windows | Linux | Server &amp; NAS | Werkzeuge | Raspberry Pi), each a list
/// with folders. A product shows its versions under the list once chosen – read from its source, the newest first and preselected
/// ("Neueste: 9.3-1"). The chosen version goes to the write page: it downloads the image – or, for Windows, opens Microsoft's page and waits for
/// the browser's download. Enter or a double click takes an entry, "Zurück" goes up a folder, Esc closes.
/// </summary>
public sealed class CatalogDialog : MatWindow
{
    private readonly TabControl _tabs = new();
    private readonly List<CatalogSection> _sections = [];
    private readonly Dictionary<string, CatalogList> _lists = [];
    private readonly InfoBar _message = new();
    private readonly Button _choose = PageLayout.Primary("download", T("Herunterladen und wählen", "Download and choose"));
    private readonly Button _back = PageLayout.Button("back", T("Zurück", "Back"));
    private readonly ComboBox _version = new() { MinWidth = 300, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _versionDetails = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _versionRow = new() { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), ColumnSpacing = 12, Margin = new Thickness(0, 12, 0, 0), IsVisible = false };
    private readonly Dictionary<CatalogEntry, IReadOnlyList<CatalogEntry>> _versions = new(ReferenceEqualityComparer.Instance);
    private CancellationTokenSource? _resolving;
    private CatalogEntry? _chosen;

    internal CatalogDialog()
    {
        Title = T("Images herunterladen", "Download images");
        Width = 780;
        Height = 700;
        MinWidth = 580;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Mat.Surface");
        _tabs.SelectionChanged += async (_, e) =>
        {
            // the lists and the version box inside send their SelectionChanged up through the tabs too
            if (ReferenceEquals(e.Source, _tabs) && Current is { } list)
            {
                UpdateSelection();
                await ShowSectionAsync(list.SectionId);
            }
        };
        _choose.Click += (_, _) => Take();
        _back.Click += (_, _) => GoUp();
        var close = new Button { Content = new IconLabel { Icon = "x", Text = T("Abbrechen", "Cancel") }, IsCancel = true };
        close.Click += (_, _) => Close();

        AutomationProperties.SetName(_version, T("Version", "Version"));
        _version.SelectionChanged += (_, _) =>
        {
            ShowVersionDetails();
            UpdateButtons();
        };
        _versionDetails.Themed("MatText.Muted");
        var versionLabel = new TextBlock { Text = T("Version", "Version"), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_version, 1);
        Grid.SetColumn(_versionDetails, 2);
        _versionRow.Children.AddRange([versionLabel, _version, _versionDetails]);

        var heading = new TextBlock { Text = T("Images herunterladen", "Download images"), FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold };
        var intro = new TextBlock
        {
            Text = T("Immer die neuesten Versionen, direkt von den Projekten: ThixFlash lädt sie in deinen Download-Ordner und prüft ihre Prüfsumme. "
                + "Windows lädst du auf der Seite von Microsoft im Browser herunter – ThixFlash nimmt das ISO, sobald es im Download-Ordner liegt.",
                "Always the latest versions, straight from the projects: ThixFlash downloads them into your download folder and checks their checksum. "
                + "You download Windows on Microsoft’s page in the browser – ThixFlash takes the ISO as soon as it is in the download folder."),
            TextWrapping = TextWrapping.Wrap,
        }.Themed("MatText.Muted");
        var top = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 8), Children = { heading, intro, _message } };
        var actions = new ActionBar { Children = { _choose, _back, close }, Margin = new Thickness(0, 14, 0, 0) };
        var layout = new DockPanel { Margin = new Thickness(24, 22) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(actions, Dock.Bottom);
        DockPanel.SetDock(_versionRow, Dock.Bottom);
        layout.Children.AddRange([top, actions, _versionRow, _tabs]);
        Content = layout;
        UpdateButtons();
    }

    public TabControl Tabs => _tabs;

    /// <summary>"Herunterladen und wählen", "Öffnen" or "Im Browser herunterladen" – by the entry selected.</summary>
    public Button ChooseButton => _choose;

    /// <summary>The versions of the product selected (Neueste first).</summary>
    public ComboBox VersionBox => _version;

    /// <summary>Visible while a product is selected.</summary>
    public Grid VersionRow => _versionRow;

    /// <summary>The tabs of the catalog, by their ids.</summary>
    public IReadOnlyList<string> SectionIds => [.. _sections.Select(section => section.Id)];

    /// <summary>The reading of the versions of the product selected (done when none is read).</summary>
    internal Task Resolving { get; private set; } = Task.CompletedTask;

    public CatalogList ListOf(string sectionId) => _lists[sectionId];

    /// <summary>The version chosen of the product selected.</summary>
    public CatalogEntry? SelectedVersion => Current?.Selected is { IsProduct: true } ? (_version.SelectedItem as ComboBoxItem)?.Tag as CatalogEntry : null;

    /// <summary>Shows the dialog on its first tab; the entry chosen (null: closed without one).</summary>
    public static async Task<CatalogEntry?> ChooseAsync(Window owner)
    {
        var dialog = new CatalogDialog();
        dialog.Opened += async (_, _) => await dialog.LoadAsync();
        await dialog.ShowDialog(owner);
        return dialog._chosen;
    }

    private CatalogList? Current => (_tabs.SelectedItem as TabItem)?.Content as CatalogList;

    /// <summary>Reads the tabs of the catalog (once) and switches to one (the first when none is named).</summary>
    internal async Task LoadAsync(string? sectionId = null)
    {
        if (_sections.Count == 0)
        {
            _message.Show(T("Der Katalog wird geladen …", "Loading the catalog …"), InfoSeverity.Info);
            try
            {
                _sections.AddRange(await CatalogService.LoadSectionsAsync());
                _message.Hide();
            }
            catch (BusinessException exception)
            {
                _message.Show(exception.Message, InfoSeverity.Error);
                return;
            }

            var tabs = new List<TabItem>();
            foreach (var section in _sections)
            {
                var list = new CatalogList(section.Id, section.Name, $"Images: {section.Name}");
                list.SelectionChanged += UpdateSelection;
                list.Activated += Take;
                _lists[section.Id] = list;
                tabs.Add(new TabItem { Header = section.Name, Content = list });
            }

            _tabs.ItemsSource = tabs;
        }

        var id = sectionId ?? _sections.FirstOrDefault()?.Id;
        if (id is null || !_lists.TryGetValue(id, out var target))
        {
            return;
        }

        if (!ReferenceEquals(Current, target))
        {
            _tabs.SelectedItem = _tabs.Items.OfType<TabItem>().First(tab => ReferenceEquals(tab.Content, target));
        }

        await ShowSectionAsync(id);
    }

    /// <summary>Loads the entries of a tab the first time it is shown.</summary>
    private async Task ShowSectionAsync(string sectionId)
    {
        var list = _lists[sectionId];
        if (list.HasEntries || list.IsLoading)
        {
            return;
        }

        list.IsLoading = true;
        try
        {
            var entries = await CatalogService.LoadAsync(_sections.First(section => section.Id == sectionId));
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
            UpdateSelection();
        }
    }

    /// <summary>Opens a folder of the tab in front.</summary>
    internal async Task OpenAsync(CatalogEntry folder)
    {
        if (Current is not { } list)
        {
            return;
        }

        _message.Show(F("{0} wird geladen …", "Loading {0} …", folder.Name), InfoSeverity.Info);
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

    /// <summary>Another entry (or tab): a product shows its versions – read once, then kept while the dialog is open.</summary>
    private void UpdateSelection()
    {
        var selected = Current?.Selected;
        _versionRow.IsVisible = selected?.IsProduct == true;
        if (selected is not { IsProduct: true } product)
        {
            UpdateButtons();
            return;
        }

        if (_versions.TryGetValue(product, out var known))
        {
            FillVersions(known);
            return;
        }

        Resolving = ResolveAsync(product);
    }

    private async Task ResolveAsync(CatalogEntry product)
    {
        _resolving?.Cancel();
        var resolving = _resolving = new CancellationTokenSource();
        _version.ItemsSource = null;
        _version.IsEnabled = false;
        _versionDetails.Text = T("Die Versionen werden gelesen …", "Reading the versions …");
        UpdateButtons();
        try
        {
            var versions = await CatalogService.VersionsAsync(product, resolving.Token);
            _versions[product] = versions;
            if (ReferenceEquals(Current?.Selected, product))
            {
                FillVersions(versions);
            }
        }
        catch (OperationCanceledException)
        {
            // another entry was chosen meanwhile
        }
        catch (BusinessException exception)
        {
            if (ReferenceEquals(Current?.Selected, product))
            {
                _versionDetails.Text = exception.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(_resolving, resolving))
            {
                _resolving = null;
            }

            resolving.Dispose();
            UpdateButtons();
        }
    }

    private void FillVersions(IReadOnlyList<CatalogEntry> versions)
    {
        _version.ItemsSource = versions.Select(version => new ComboBoxItem { Content = version.IsNewest ? F("Neueste: {0}", "Latest: {0}", version.Version) : version.Version, Tag = version }).ToList();
        _version.SelectedIndex = versions.Count > 0 ? 0 : -1;
        _version.IsEnabled = versions.Count > 1;
        ShowVersionDetails();
        UpdateButtons();
    }

    /// <summary>"ubuntu-26.04.1-desktop-amd64.iso · 6,0 GB · mit Prüfsumme".</summary>
    private void ShowVersionDetails()
    {
        if (SelectedVersion is not { } version)
        {
            return;
        }

        _versionDetails.Text = string.Join(" · ", new[]
        {
            version.FileName,
            version.DownloadSize > 0 ? Ui.FormatSize(version.DownloadSize) : "",
            version.HasChecksum ? T("mit Prüfsumme", "with checksum") : T("ohne Prüfsumme", "without checksum"),
        }.Where(part => part.Length > 0));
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

        if (entry.IsProduct)
        {
            if (SelectedVersion is not { } version)
            {
                return;
            }

            entry = version;
        }

        _chosen = entry;
        Close();
    }

    private void GoUp()
    {
        Current?.GoUp();
        _message.Hide();
        UpdateSelection();
    }

    private void UpdateButtons()
    {
        var selected = Current?.Selected;
        _back.IsEnabled = Current?.CanGoUp == true;
        _choose.IsEnabled = selected is not null && (!selected.IsProduct || SelectedVersion is not null);
        if (_choose.Content is IconLabel label)
        {
            (label.Icon, label.Text) = selected switch
            {
                { IsFolder: true } => ("folder-open", T("Öffnen", "Open")),
                { IsBrowserDownload: true } => ("external", T("Im Browser herunterladen", "Download in the browser")),
                _ => ("download", T("Herunterladen und wählen", "Download and choose")),
            };
        }
    }
}

/// <summary>The list of one tab of "Images herunterladen": the folder it is in (above the list when it is not the top) and its entries.</summary>
public sealed class CatalogList : DockPanel
{
    private readonly TextBlock _path = new() { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 10, 0, 8) };
    private readonly Stack<(string Name, IReadOnlyList<CatalogEntry> Entries)> _folders = new();

    public CatalogList(string sectionId, string rootName, string accessibleName)
    {
        SectionId = sectionId;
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

    public string SectionId { get; }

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

    /// <summary>"x64 · die 3 neuesten Versionen" – what is known before the source is read.</summary>
    private static string Details(CatalogEntry entry)
    {
        if (entry.IsFolder)
        {
            return entry.Description.Length > 0 ? "" : T("Ordner", "Folder");
        }

        var host = entry.IsBrowserDownload && Uri.TryCreate(entry.PageUrl, UriKind.Absolute, out var page) ? page.Host : "";
        return string.Join(" · ", new[]
        {
            entry.Architecture,
            entry.ReleaseDate,
            entry.IsProduct ? entry.VersionCount > 1 ? F("die {0} neuesten Versionen", "the {0} latest versions", entry.VersionCount) : T("die neueste Version", "the latest version") : "",
            entry.DownloadSize > 0 ? F("Download {0}", "Download {0}", Ui.FormatSize(entry.DownloadSize)) : "",
            entry.ImageSize > 0 && entry.ImageSize != entry.DownloadSize ? F("entpackt {0}", "unpacked {0}", Ui.FormatSize(entry.ImageSize)) : "",
            host.Length > 0 ? F("im Browser auf {0}", "in the browser on {0}", host) : "",
            !entry.IsProduct && entry.HasChecksum ? T("mit Prüfsumme", "with checksum") : "",
            entry.SupportsSetup ? T("Einrichtung möglich", "Setup possible") : "",
        }.Where(part => part.Length > 0));
    }
}
