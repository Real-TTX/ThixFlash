using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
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
/// "Stick erstellen" – as simple as Rufus, in three cards: the image (a file, dropped onto the page, a recent one or a Raspberry Pi system from
/// the catalog), the drive, the options (tabs Allgemein | Windows | Raspberry Pi | Dateien – only those that apply to the image), then
/// "Schreiben". A profile fills everything at once; "Als Profil speichern" keeps it. Restoring a backup is writing its image.
/// </summary>
public sealed class WritePage : UserControl, IFlashPage
{
    private readonly ComboBox _profile = new() { MinWidth = 220 };
    private readonly InfoBar _message = new();
    private readonly InfoBar _result = new();

    // the image
    private readonly MatIcon _imageIcon = new() { Icon = "image", Size = 30, VerticalAlignment = VerticalAlignment.Top };
    private readonly TextBlock _imageTitle = new() { FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsLg, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _imageDetails = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _chooseImage = PageLayout.Primary("folder-open", T("Image wählen …", "Choose image …"));
    private readonly Button _catalog = PageLayout.Button("download", T("Images herunterladen …", "Download images …"));
    private readonly ComboBox _recent = new() { MinWidth = 200, PlaceholderText = T("Zuletzt verwendet", "Recently used") };
    private readonly ProgressBar _download = new() { Maximum = 1, Height = 6, IsVisible = false, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button _setUpPi = PageLayout.Button("settings", T("Einrichten: Benutzer, WLAN, SSH …", "Set up: user, Wi-Fi, SSH …"));
    private readonly ScrollViewer _scroller = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    private readonly Button _cancelDownload = PageLayout.Button("x", T("Download abbrechen", "Cancel download"));
    private readonly MatFormField _imageField;

    // the drive
    private readonly ComboBox _drive = new() { MinWidth = 420, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _driveHint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _driveWarning = new() { TextWrapping = TextWrapping.Wrap };
    private readonly MatFormField _driveField;

    // the options
    private readonly Border _optionsCard;
    private readonly TabControl _tabs = new();
    private readonly TabItem _generalTab;
    private readonly TabItem _windowsTab;
    private readonly TabItem _piTab;
    private readonly TabItem _unraidTab;
    private readonly TabItem _filesTab;
    private readonly ComboBox _mode = new() { MinWidth = 340 };
    private readonly TextBlock _modeHint = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, -4, 0, 10) };
    private readonly MatFormField _modeField;
    private readonly ComboBox _scheme = new() { MinWidth = 340, ItemsSource = new[] { Texts.SchemeName(PartitionScheme.Gpt), Texts.SchemeName(PartitionScheme.Mbr) } };
    private readonly MatFormField _schemeField;
    private readonly ComboBox _edition = new() { MinWidth = 340 };
    private readonly MatFormField _editionField;
    private readonly TextBox _label = FormFields.TextBox(T("Name des Laufwerks", "Drive name"));
    private readonly MatFormField _labelField;
    private readonly CheckBox _bios = FormFields.Check(T("Auch auf älteren PCs mit BIOS starten (Bootsektor, nur unter Windows)", "Also start on older PCs with BIOS (boot sector, Windows only)"));
    private readonly CheckBox _verify = FormFields.Check(T("Nach dem Schreiben prüfen", "Verify after writing"));
    private readonly CheckBox _eject = FormFields.Check(T("Danach auswerfen", "Eject when done"));
    private readonly WindowsOptionsEditor _windows = new();
    private readonly RaspberryPiEditor _pi = new();
    private readonly UnraidEditor _unraid = new();
    private readonly FilesEditor _files = new(forProfile: false);

    private readonly JobPanel _job = new(JobKind.Write);
    private readonly Button _write = PageLayout.Primary("rocket", T("Schreiben", "Write"));
    private readonly Button _saveProfile = PageLayout.Button("save", T("Als Profil speichern", "Save as profile"));
    private readonly ActionBar _actions;

    private ImageInfo? _image;
    private string _expectedSha256 = "";
    private string _catalogInitFormat = "";
    private string? _pendingDrive;
    private CancellationTokenSource? _downloading;

    /// <summary>Waiting for the browser's download of an image (Windows from Microsoft's page); choosing an image ends it.</summary>
    private CancellationTokenSource? _browserWait;
    private bool _filling;
    private int _inspection;

    public WritePage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        AutomationProperties.SetName(_profile, T("Profil", "Profile"));
        AutomationProperties.SetName(_drive, T("Laufwerk", "Drive"));
        AutomationProperties.SetName(_mode, T("Schreibweise", "Write mode"));
        AutomationProperties.SetName(_scheme, T("Partitionsschema", "Partition scheme"));
        AutomationProperties.SetName(_edition, T("Windows-Edition", "Windows edition"));
        AutomationProperties.SetName(_label, T("Name des Laufwerks", "Drive name"));
        AutomationProperties.SetName(_recent, T("Zuletzt verwendete Images", "Recently used images"));
        _imageIcon.Use(MatIcon.ForegroundProperty, "Mat.AccentText");
        _imageDetails.Themed("MatText.Muted");
        _driveHint.Themed("MatText.Muted");
        _driveWarning.Use(TextBlock.ForegroundProperty, "Mat.WarningText");
        _modeHint.Themed("MatText.Muted");
        _download.Themed("MatProgress");
        _cancelDownload.IsVisible = false;
        _cancelDownload.Click += (_, _) =>
        {
            _downloading?.Cancel();
            _browserWait?.Cancel();
        };

        // ---- card 1: the image
        _chooseImage.Click += async (_, _) => await ChooseImageAsync();
        _setUpPi.Click += (_, _) => ShowPiSetup();
        _catalog.Click += async (_, _) => await ChooseFromCatalogAsync();
        _catalog.IsVisible = !AccessPolicy.AreDownloadsDisabled;
        _recent.SelectionChanged += async (_, _) =>
        {
            if (!_filling && _recent.SelectedItem is string path)
            {
                await SetImageAsync(path);
            }
        };
        var imageText = new StackPanel { Spacing = 3, Children = { _imageTitle, _imageDetails } };
        var imageRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 14, Margin = new Thickness(0, 0, 0, 12) };
        imageRow.Children.Add(_imageIcon);
        Grid.SetColumn(imageText, 1);
        imageRow.Children.Add(imageText);
        _imageField = FormFields.Field("", new StackPanel
        {
            Children =
            {
                imageRow,
                new ActionBar { Children = { _chooseImage, _catalog, _setUpPi, _cancelDownload } },
                _download,
            },
        }, "Image");
        var recentRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 4, 0, 0), Children = { _recent } };

        // ---- card 2: the drive
        _drive.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<TargetDrive>((drive, _) => drive is null ? new Panel() : DriveRow(drive), supportsRecycling: false);
        _drive.SelectionChanged += (_, _) =>
        {
            UpdateDriveWarning();
            UpdateActions();
        };
        _driveField = FormFields.Field("", _drive, "Drive");

        // ---- card 3: the options
        _mode.SelectionChanged += (_, _) =>
        {
            if (!_filling)
            {
                UpdateOptions();
            }
        };
        _scheme.SelectionChanged += (_, _) => UpdateOptions();
        _modeField = FormFields.Field(T("Schreibweise", "Write mode"), _mode, "Mode");
        _schemeField = FormFields.Field(T("Partitionsschema", "Partition scheme"), _scheme, "Scheme", T("GPT startet auf jedem PC mit UEFI und jedem Intel-Mac; MBR auch auf alten BIOS-PCs.", "GPT starts on every PC with UEFI and every Intel Mac; MBR also on old BIOS PCs."));
        _editionField = FormFields.Field(T("Edition", "Edition"), _edition, "WindowsEdition");
        _labelField = FormFields.Field(T("Name des Laufwerks", "Drive name"), _label, "VolumeLabel", T("Höchstens 11 Zeichen (FAT32).", "At most 11 characters (FAT32)."));
        var general = FormFields.Column(_modeField, _modeHint, _schemeField, _editionField, _labelField, _bios, _verify, _eject);
        _generalTab = PageLayout.Tab(T("Allgemein", "General"), general, scroll: false);
        _windowsTab = PageLayout.Tab("Windows", _windows, scroll: false);
        _piTab = PageLayout.Tab("Raspberry Pi", _pi, scroll: false);
        _unraidTab = PageLayout.Tab("Unraid", _unraid, scroll: false);
        _filesTab = PageLayout.Tab(T("Eigene Dateien", "Custom files"), _files, scroll: false);
        _tabs.ItemsSource = new[] { _generalTab, _windowsTab, _piTab, _unraidTab, _filesTab };
        _optionsCard = Card("3", T("Optionen", "Options"), _tabs);
        _optionsCard.IsVisible = false;

        // ---- actions
        _write.Click += async (_, _) => await WriteAsync();
        _saveProfile.Click += (_, _) => SaveAsProfile();
        _actions = new ActionBar { Children = { _write, _saveProfile } };
        _job.Ended += (_, outcome) => ShowOutcome(outcome);
        _job.Margin = new Thickness(0, 0, 0, 14);

        _profile.SelectionChanged += (_, _) =>
        {
            if (!_filling && _profile.SelectedItem is ProfileChoice { Profile: { } profile })
            {
                _ = ApplyProfileAsync(profile);
            }
        };

        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        titleRow.Children.Add(new StackPanel
        {
            Spacing = 4,
            Margin = new Thickness(0, 0, 24, 0),
            Children =
            {
                new TextBlock { Text = T("Stick erstellen", "Create stick") }.Themed("MatText.PageTitle"),
                new TextBlock
                {
                    Text = T("Ein Image auf einen USB-Stick, eine SD-Karte oder ein externes Laufwerk: Windows- und Linux-Installer, Raspberry Pi, jedes .img – auch gepackt.",
                        "An image onto a USB stick, an SD card or an external drive: Windows and Linux installers, Raspberry Pi, any .img – packed too."),
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 640,
                    HorizontalAlignment = HorizontalAlignment.Left,
                }.Themed("MatText.Muted"),
            },
        });
        var profileBox = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Top, Children = { new TextBlock { Text = T("Profil", "Profile") }.Themed("MatText.FieldLabel"), _profile } };
        Grid.SetColumn(profileBox, 1);
        titleRow.Children.Add(profileBox);

        var column = new StackPanel
        {
            Margin = PageLayout.PageMargin,
            MaxWidth = 900,
            HorizontalAlignment = HorizontalAlignment.Left,
            Spacing = 14,
            Children =
            {
                titleRow,
                _message,
                Card("1", T("Image", "Image"), new StackPanel { Children = { _imageField, recentRow } }),
                Card("2", T("Laufwerk", "Drive"), new StackPanel { Spacing = 8, Children = { _driveField, _driveHint, _driveWarning } }),
                _optionsCard,
                _job,
                _result,
                _actions,
            },
        };
        _message.Margin = new Thickness(0);
        _result.Margin = new Thickness(0);
        _scroller.Content = column;
        Content = _scroller;

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            if (e.DataTransfer.TryGetFile()?.TryGetLocalPath() is { } path)
            {
                await SetImageAsync(path);
            }
        });

        DriveService.Changed += (_, _) => Ui.Post(FillDrives);
        SettingsService.Changed += (_, _) => Ui.Post(FillDrives);
        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind == EntityKind.Profile)
            {
                Ui.Post(FillProfiles);
            }
        };
        FlashService.Started += (_, _) => Ui.Post(UpdateActions);
        FlashService.Finished += (_, _) => Ui.Post(UpdateActions);

        var settings = SettingsService.Get();
        _verify.IsChecked = settings.VerifyAfterWriting;
        _eject.IsChecked = settings.EjectWhenDone;
        _scheme.SelectedIndex = (int)settings.DefaultScheme;
        _pi.Load(RaspberryPiService.Suggested());
        ShowImage();
        FillProfiles();
        FillRecent();
        FillDrives();
        UpdateActions();
    }

    // ---- for the window and the tests ---------------------------------------------------------------------------------

    public ImageInfo? Image => _image;

    public ComboBox DriveBox => _drive;

    public ComboBox ModeBox => _mode;

    public ComboBox SchemeBox => _scheme;

    public ComboBox ProfileBox => _profile;

    public TabControl Tabs => _tabs;

    public TabItem GeneralTab => _generalTab;

    public TabItem WindowsTab => _windowsTab;

    public TabItem RaspberryPiTab => _piTab;

    public TabItem UnraidTab => _unraidTab;

    public TabItem FilesTab => _filesTab;

    public Border OptionsCard => _optionsCard;

    public WindowsOptionsEditor WindowsEditor => _windows;

    public RaspberryPiEditor RaspberryPiEditor => _pi;

    public UnraidEditor UnraidEditor => _unraid;

    public FilesEditor FilesEditor => _files;

    public CheckBox VerifyCheck => _verify;

    public TextBox LabelBox => _label;

    public Button WriteButton => _write;

    public Button SaveProfileButton => _saveProfile;

    public InfoBar Message => _message;

    public InfoBar Result => _result;

    public JobPanel Job => _job;

    public string DriveHint => _driveHint.Text ?? "";

    public string DriveWarning => _driveWarning.Text ?? "";

    public Button SetUpPiButton => _setUpPi;

    /// <summary>To the setup of the Raspberry Pi: its tab, with the options at the top of the window (they start below the drive).</summary>
    public void ShowPiSetup()
    {
        _tabs.SelectedItem = _piTab;
        if (_scroller.Content is Control column && _optionsCard.TranslatePoint(default, column) is { } top)
        {
            _scroller.Offset = new Vector(0, top.Y);
        }
    }

    /// <summary>The page was shown (again): the drives are asked for at once.</summary>
    public void Refresh()
    {
        _ = Task.Run(DriveService.Refresh);
        FillRecent();
    }

    /// <summary>Chooses a drive when it is there (tray, drives page).</summary>
    public void SelectDrive(string id)
    {
        _pendingDrive = id;
        FillDrives();
    }

    /// <summary>Takes an image file: looks into it and shows what it is and what can be done with it.</summary>
    public async Task SetImageAsync(string path, string expectedSha256 = "", string catalogInitFormat = "")
    {
        // an image chosen while the browser downloads: ThixFlash no longer waits for that one
        if (_browserWait is { } waiting)
        {
            _browserWait = null;
            waiting.Cancel();
        }

        var number = ++_inspection;
        _message.Hide();
        _result.Hide();
        FormErrors.ShowError(this, null, "");
        _imageTitle.Text = Path.GetFileName(path);
        _imageDetails.Text = T("Wird untersucht …", "Inspecting …");
        try
        {
            var image = await ImageService.InspectAsync(path);
            if (number != _inspection)
            {
                return;
            }

            _image = ImageService.WithCatalogFormat(image, catalogInitFormat);
            _expectedSha256 = expectedSha256;
            _catalogInitFormat = catalogInitFormat;
            SettingsService.RememberImage(path);
            FillRecent();
        }
        catch (BusinessException exception)
        {
            if (number != _inspection)
            {
                return;
            }

            _image = null;
            FormErrors.ShowError(this, "Image", exception.Message);
        }

        ShowImage();

        // what most people come for with this image: its setup is in front, not behind a tab
        if (_piTab.IsVisible && _image?.PiSetup != PiSetupFormat.None)
        {
            _tabs.SelectedItem = _piTab;
        }
    }

    /// <summary>Fills everything from a profile (its image when it is on this computer).</summary>
    public async Task ApplyProfileAsync(Profile profile)
    {
        _filling = true;
        try
        {
            _profile.SelectedItem = _profile.ItemsSource?.OfType<ProfileChoice>().FirstOrDefault(choice => choice.Profile?.Id == profile.Id);
            _scheme.SelectedIndex = (int)profile.Scheme;
            _label.Text = profile.VolumeLabel;
            _bios.IsChecked = profile.BiosBoot;
            _verify.IsChecked = profile.Verify;
            _eject.IsChecked = profile.Eject;
            _windows.Load(profile.Windows);
            _pi.Load(profile.RaspberryPi.IsEnabled ? profile.RaspberryPi : RaspberryPiService.Suggested() with { IsEnabled = false });
            _unraid.Load(profile.Unraid);
            _files.Load(ProfileService.FilesOf(profile));
        }
        finally
        {
            _filling = false;
        }

        if (profile.ImagePath.Length > 0 && File.Exists(profile.ImagePath))
        {
            await SetImageAsync(profile.ImagePath);
        }
        else if (profile.ImageName.Length > 0)
        {
            _message.Show(profile.ImageUrl.Length > 0
                ? F("Das Image „{0}“ des Profils ist auf diesem Computer nicht da – lade es unter {1} herunter und wähle es.",
                    "The profile’s image “{0}” is not on this computer – download it from {1} and choose it.", profile.ImageName, profile.ImageUrl)
                : F("Das Image „{0}“ des Profils ist auf diesem Computer nicht da – bitte wählen.",
                    "The profile’s image “{0}” is not on this computer – please choose it.", profile.ImageName), InfoSeverity.Warning);
        }

        if (profile.Mode is { } mode && _image is not null && _image.Modes.Contains(mode))
        {
            _mode.SelectedIndex = _image.Modes.ToList().IndexOf(mode);
        }

        UpdateOptions();
    }

    /// <summary>What the page would send (tests read it).</summary>
    public WriteRequest ReadRequest() => new()
    {
        DriveId = (_drive.SelectedItem as TargetDrive)?.Id ?? "",
        ImagePath = _image?.Path ?? "",
        Mode = SelectedMode,
        Scheme = (PartitionScheme)Math.Max(0, _scheme.SelectedIndex),
        VolumeLabel = (_label.Text ?? "").Trim(),
        Verify = _verify.IsChecked == true,
        Eject = _eject.IsChecked == true,
        BiosBoot = _bios.IsVisible && _bios.IsChecked == true,
        Windows = _windowsTab.IsVisible ? _windows.Read() : new WindowsSetupOptions(),
        WindowsEdition = (_edition.SelectedItem as EditionChoice)?.Edition.Index ?? 1,
        RaspberryPi = _piTab.IsVisible ? _pi.Read() : new RaspberryPiOptions(),
        Unraid = _unraidTab.IsVisible ? _unraid.Read() : new UnraidOptions(),
        Files = _filesTab.IsVisible ? _files.Files : [],
        ProfileName = (_profile.SelectedItem as ProfileChoice)?.Profile?.Name ?? "",
        ExpectedSha256 = _expectedSha256,
        CatalogInitFormat = _catalogInitFormat,
    };

    /// <summary>Checks, asks, writes.</summary>
    public async Task WriteAsync(bool confirmed = false)
    {
        _message.Hide();
        _result.Hide();
        FormErrors.ShowError(this, null, "");
        FlashJob job;
        var request = ReadRequest();
        try
        {
            job = FlashService.PrepareWrite(request);
        }
        catch (BusinessException exception)
        {
            PageLayout.ShowError(this, _tabs, _message, exception);
            return;
        }

        var drive = _drive.SelectedItem as TargetDrive;
        if (!confirmed && !await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Laufwerk überschreiben?", "Overwrite drive?"),
                F("Alles auf „{0}“ ({1}) wird gelöscht und durch „{2}“ ersetzt.", "Everything on “{0}” ({1}) is deleted and replaced by “{2}”.",
                    drive?.Name, Ui.FormatSize(job.DriveSize) + (drive?.MountPoints is { Length: > 0 } points ? ", " + points : ""), Path.GetFileName(job.ImagePath)),
                T("Löschen und schreiben", "Delete and write"), isDestructive: true))
        {
            return;
        }

        if (_piTab.IsVisible && _image?.PiSetup != PiSetupFormat.None)
        {
            RaspberryPiService.Remember(request.RaspberryPi);
        }

        try
        {
            await FlashService.RunAsync(job);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    // ---- the image ----------------------------------------------------------------------------------------------------

    private async Task ChooseImageAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Image wählen", "Choose image"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(T("Images (ISO, IMG, gepackt)", "Images (ISO, IMG, packed)")) { Patterns = ImageService.Patterns.ToList() },
                new FilePickerFileType(T("Alle Dateien", "All files")) { Patterns = ["*"] },
            ],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
        {
            await SetImageAsync(path);
        }
    }

    private async Task ChooseFromCatalogAsync()
    {
        if (Ui.WindowOf(this) is not { } window || _downloading is not null)
        {
            return;
        }

        if (await CatalogDialog.ChooseAsync(window) is { } entry)
        {
            await TakeFromCatalogAsync(entry);
        }
    }

    /// <summary>
    /// Takes an entry of "Images herunterladen": downloads its image and chooses it – or, for a download in the browser (Windows), opens the page
    /// and waits until the browser has saved the ISO into a download folder.
    /// </summary>
    internal async Task TakeFromCatalogAsync(CatalogEntry entry)
    {
        if (_downloading is not null || _browserWait is not null)
        {
            return;
        }

        if (entry.IsBrowserDownload)
        {
            await WaitForBrowserAsync(entry);
            return;
        }

        var downloading = _downloading = new CancellationTokenSource();
        _download.IsVisible = _cancelDownload.IsVisible = true;
        _chooseImage.IsEnabled = _catalog.IsEnabled = false;
        _imageTitle.Text = entry.Name;
        _imageDetails.Text = T("Wird heruntergeladen …", "Downloading …");
        try
        {
            var path = await CatalogService.DownloadAsync(entry, new Progress<(long Done, long Total)>(step =>
            {
                _download.Value = step.Total > 0 ? (double)step.Done / step.Total : 0;
                _imageDetails.Text = step.Total > 0
                    ? F("Wird heruntergeladen … {0} von {1}", "Downloading … {0} of {1}", Ui.FormatSize(step.Done), Ui.FormatSize(step.Total))
                    : T("Wird heruntergeladen …", "Downloading …");
            }), downloading.Token);
            await SetImageAsync(path, entry.ImageSha256, entry.InitFormat);
            if (_image?.IsUnraid == true)
            {
                _tabs.SelectedItem = _unraidTab;
            }
        }
        catch (OperationCanceledException)
        {
            ShowImage();
        }
        catch (BusinessException exception)
        {
            ShowImage();
            FormErrors.ShowError(this, "Image", exception.Message);
        }
        finally
        {
            _downloading = null;
            downloading.Dispose();
            _download.IsVisible = _cancelDownload.IsVisible = false;
            _chooseImage.IsEnabled = _catalog.IsEnabled = true;
        }
    }

    /// <summary>Opens the page in the browser and takes the ISO once the browser has saved it ("Image wählen …" or a drop end the waiting).</summary>
    private async Task WaitForBrowserAsync(CatalogEntry entry)
    {
        var waiting = _browserWait = new CancellationTokenSource();
        var since = DateTime.UtcNow;
        var folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(CatalogService.BrowserFolders()[0]));
        _download.IsIndeterminate = true;
        _download.IsVisible = _cancelDownload.IsVisible = true;
        _catalog.IsEnabled = false;
        ((IconLabel)_cancelDownload.Content!).Text = T("Nicht mehr warten", "Stop waiting");
        _imageIcon.Icon = "external";
        _imageTitle.Text = entry.Name;
        _imageDetails.Text = F("Die Seite von Microsoft ist im Browser offen: Sprache wählen und das ISO herunterladen. ThixFlash nimmt es, sobald es fertig im Ordner „{0}“ liegt – oder wähle es selbst mit „Image wählen …“.",
            "Microsoft’s page is open in the browser: choose a language and download the ISO. ThixFlash takes it as soon as it is finished in the folder “{0}” – or choose it yourself with “Choose image …”.", folder);
        UpdateActions();
        Ui.OpenExternal(entry.PageUrl);
        string? path = null;
        try
        {
            path = await CatalogService.WaitForBrowserDownloadAsync(entry, since, waiting.Token);
        }
        catch (OperationCanceledException)
        {
            // "Nicht mehr warten" shows the image of before; a chosen image shows itself
            if (ReferenceEquals(_browserWait, waiting))
            {
                ShowImage();
            }
        }
        finally
        {
            if (ReferenceEquals(_browserWait, waiting))
            {
                _browserWait = null;
            }

            waiting.Dispose();
            _download.IsIndeterminate = false;
            _download.IsVisible = _cancelDownload.IsVisible = false;
            ((IconLabel)_cancelDownload.Content!).Text = T("Download abbrechen", "Cancel download");
            _catalog.IsEnabled = true;
            UpdateActions();
        }

        if (path is not null)
        {
            await SetImageAsync(path);
        }
    }

    private void ShowImage()
    {
        if (_image is not { } image)
        {
            _imageIcon.Icon = "image";
            _imageTitle.Text = T("Kein Image gewählt", "No image chosen");
            _imageDetails.Text = T("Wähle ein Image oder ziehe es hierher: ISO, IMG, RAW – auch gepackt als .xz, .gz, .zip, .bz2, .zst.",
                "Choose an image or drag it here: ISO, IMG, RAW – also packed as .xz, .gz, .zip, .bz2, .zst.");
            _optionsCard.IsVisible = false;
            _setUpPi.IsVisible = false;
            UpdateActions();
            return;
        }

        _imageIcon.Icon = Texts.FlavorIcon(image.Flavor);
        _imageTitle.Text = image.Title.Length > 0 ? image.Title : image.FileName;
        var parts = new List<string> { image.FileName };
        parts.Add(image.Kind switch
        {
            ImageKind.Iso => image.IsHybrid ? "ISO (hybrid)" : "ISO",
            ImageKind.Archive => T("Dateien im ZIP", "Files in a ZIP"),
            _ => T("Disk-Image", "Disk image"),
        });
        if (image.Compression != ImageCompression.None)
        {
            parts.Add(image.Kind == ImageKind.Archive
                ? Ui.FormatSize(image.FileSize) + T(" gepackt", " packed")
                : F("gepackt ({0}, {1})", "packed ({0}, {1})", Texts.CompressionName(image.Compression), Ui.FormatSize(image.FileSize)));
        }

        parts.Add(image.ContentSize is { } size ? Ui.FormatSize(size) : T("Größe erst beim Entpacken bekannt", "Size known only when unpacking"));
        if (image.Kind == ImageKind.Archive)
        {
            parts.Add("UEFI");
        }
        else if (image.Kind == ImageKind.Iso)
        {
            parts.Add(image.HasEfiBoot && image.HasBiosBoot ? "UEFI + BIOS" : image.HasEfiBoot ? "UEFI" : image.HasBiosBoot ? "BIOS" : T("nicht startfähig?", "not bootable?"));
        }

        if (image.Editions.Count > 0)
        {
            parts.Add(Texts.Count(image.Editions.Count, T("Edition", "edition"), T("Editionen", "editions")));
        }

        _imageDetails.Text = string.Join(" · ", parts);

        _filling = true;
        try
        {
            _mode.ItemsSource = image.Modes.Select(ImageService.ModeName).ToList();
            _mode.SelectedIndex = 0;
            _edition.ItemsSource = image.Editions.Select(edition => new EditionChoice(edition)).ToList();
            _edition.SelectedIndex = image.Editions.ToList().FindIndex(edition => edition.Name.Contains("Pro", StringComparison.OrdinalIgnoreCase)) is var pro and >= 0 ? pro : 0;
            if ((_label.Text ?? "").Length == 0 && image.Label.Length > 0)
            {
                _label.Text = Core.Imaging.FlashEngine.VolumeLabel(image.Label, null);
            }
        }
        finally
        {
            _filling = false;
        }

        _windows.IsWindows11 = image.IsWindows11;
        _optionsCard.IsVisible = true;
        UpdateOptions();
    }

    private WriteMode SelectedMode => _image is { } image && _mode.SelectedIndex >= 0 && _mode.SelectedIndex < image.Modes.Count ? image.Modes[_mode.SelectedIndex] : WriteMode.Raw;

    /// <summary>Shows only what applies to the image and the chosen way of writing.</summary>
    private void UpdateOptions()
    {
        if (_image is not { } image)
        {
            return;
        }

        var mode = SelectedMode;
        var files = mode == WriteMode.Files;
        var toGo = mode == WriteMode.WindowsToGo;
        _modeField.IsVisible = image.Modes.Count > 1;
        _modeHint.Text = ImageService.ModeHint(mode, image);

        // Unraid: always MBR and the name UNRAID (Unraid finds its stick by it)
        _schemeField.IsVisible = (files || toGo) && !image.IsUnraid;
        _labelField.IsVisible = (files || toGo) && !image.IsUnraid;
        _editionField.IsVisible = toGo && image.Editions.Count > 0;
        _bios.IsVisible = files && image.IsWindows && OperatingSystem.IsWindows() && _scheme.SelectedIndex == (int)PartitionScheme.Mbr;
        _verify.IsVisible = !toGo;
        _windowsTab.IsVisible = image.IsWindows && (files || toGo);
        _piTab.IsVisible = mode == WriteMode.Raw && (image.Flavor == ImageFlavor.RaspberryPi || image.PiSetup != PiSetupFormat.None);
        _pi.Format = image.PiSetup;
        _setUpPi.IsVisible = _piTab.IsVisible && image.PiSetup != PiSetupFormat.None;
        _unraidTab.IsVisible = image.IsUnraid;
        _filesTab.IsVisible = files || (mode == WriteMode.Raw && image.HasFatPartition);
        if (_tabs.SelectedItem is TabItem { IsVisible: false } || _tabs.SelectedItem is null)
        {
            _tabs.SelectedItem = _generalTab;
        }

        UpdateActions();
    }

    // ---- the drives -----------------------------------------------------------------------------------------------

    private void FillDrives()
    {
        var chosen = _pendingDrive ?? (_drive.SelectedItem as TargetDrive)?.Id;
        var drives = DriveService.Offered;
        _drive.ItemsSource = drives;
        var match = drives.FirstOrDefault(drive => drive.Id == chosen) ?? (drives.Count == 1 ? drives[0] : null);
        _drive.SelectedItem = match;
        if (match is not null && match.Id == _pendingDrive)
        {
            _pendingDrive = null;
        }

        _drive.PlaceholderText = drives.Count == 0 ? T("Kein Laufwerk gefunden", "No drive found") : T("Laufwerk wählen", "Choose a drive");
        _driveHint.Text = drives.Count == 0 ? Texts.DriveHint(DriveService.HiddenExternalDisks) : "";
        _driveHint.IsVisible = drives.Count == 0;
        UpdateDriveWarning();
        UpdateActions();
    }

    private void UpdateDriveWarning()
    {
        if (_drive.SelectedItem is not TargetDrive drive)
        {
            _driveWarning.IsVisible = false;
            return;
        }

        _driveWarning.IsVisible = true;
        _driveWarning.Text = AccessGuard.WhyNotWritable(drive)
                             ?? (drive.Labels.Length > 0
                                 ? F("Alles auf diesem Laufwerk wird gelöscht (jetzt: {0}).", "Everything on this drive is deleted (now: {0}).", drive.Labels)
                                 : T("Alles auf diesem Laufwerk wird gelöscht.", "Everything on this drive is deleted."));
    }

    private static Control DriveRow(TargetDrive drive)
    {
        var icon = new MatIcon { Icon = Texts.DriveIcon(drive), Size = 18, VerticalAlignment = VerticalAlignment.Center };
        icon.Use(MatIcon.ForegroundProperty, "Mat.AccentText");
        var details = string.Join(" · ", new[] { Texts.DriveKind(drive), Ui.FormatSize(drive.Size), drive.MountPoints, drive.Labels }.Where(part => part.Length > 0));
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children =
            {
                icon,
                new StackPanel
                {
                    Spacing = 1,
                    Children =
                    {
                        new TextBlock { Text = drive.Name, FontWeight = FontWeight.SemiBold },
                        new TextBlock { Text = details, FontSize = MatTokens.Type.FsXs }.Themed("MatText.Muted"),
                    },
                },
            },
        };
    }

    // ---- profiles and the rest -------------------------------------------------------------------------------------

    private void FillProfiles()
    {
        _filling = true;
        try
        {
            var chosen = (_profile.SelectedItem as ProfileChoice)?.Profile?.Id;
            var choices = new List<ProfileChoice> { new(null) };
            choices.AddRange(ProfileService.List().Select(profile => new ProfileChoice(profile)));
            _profile.ItemsSource = choices;
            _profile.SelectedItem = choices.FirstOrDefault(choice => choice.Profile?.Id == chosen) ?? choices[0];
        }
        finally
        {
            _filling = false;
        }
    }

    private void FillRecent()
    {
        _filling = true;
        try
        {
            var recent = SettingsService.RecentImages();
            _recent.ItemsSource = recent;
            _recent.SelectedItem = null;
            _recent.IsVisible = recent.Count > 0;
            _recent.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((path, _) =>
                new TextBlock { Text = path is null ? "" : Path.GetFileName(path), TextTrimming = TextTrimming.CharacterEllipsis }, supportsRecycling: false);
        }
        finally
        {
            _filling = false;
        }
    }

    private void UpdateActions()
    {
        var busy = FlashService.IsBusy;
        _write.IsEnabled = !busy && _image is not null && _drive.SelectedItem is TargetDrive && AccessGuard.CanWrite && _downloading is null && _browserWait is null;
        _saveProfile.IsEnabled = _image is not null;
        _chooseImage.IsEnabled = !busy && _downloading is null;
        _drive.IsEnabled = !busy;
        _optionsCard.IsEnabled = !busy;
        _actions.IsVisible = !_job.IsRunning;
    }

    private void SaveAsProfile()
    {
        var request = ReadRequest();
        var name = _image is { } image ? (image.Title.Length > 0 ? image.Title : image.FileName) : T("Neues Profil", "New profile");
        var input = new ProfileInput
        {
            Name = name,
            ImagePath = request.ImagePath,
            Mode = request.Mode,
            Scheme = request.Scheme,
            VolumeLabel = request.VolumeLabel,
            Verify = request.Verify,
            Eject = request.Eject,
            BiosBoot = request.BiosBoot,
            Windows = request.Windows,
            RaspberryPi = request.RaspberryPi,
            Unraid = request.Unraid,
            LocalFiles = request.Files.Where(file => !file.IsEmbedded).ToList(),
            EmbeddedFiles = request.Files.Where(file => file.IsEmbedded).ToList(),
        };
        if (Ui.WindowOf(this) is MainWindow window)
        {
            window.ShowNewProfile(input);
        }
    }

    private void ShowOutcome(JobOutcome outcome)
    {
        var result = outcome.Result;
        var text = result.Message + (result.Sha256.Length > 0 ? $"\nSHA-256: {result.Sha256}" : "");
        _result.Show(result.Success ? F("Fertig: {0}", "Done: {0}", text) : result.Cancelled ? text : F("Fehlgeschlagen: {0}", "Failed: {0}", text),
            result.Success ? InfoSeverity.Success : result.Cancelled ? InfoSeverity.Warning : InfoSeverity.Error);
        UpdateActions();
    }

    /// <summary>A numbered card of the page (UI rule: cards keep their distance).</summary>
    private static Border Card(string number, string title, Control content)
    {
        var badge = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            Child = new TextBlock { Text = number, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold },
        };
        badge.Use(BackgroundProperty, "Mat.AccentSoft");
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(0, 0, 0, 12),
            Children = { badge, new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.SectionTitle") },
        };
        return new Border { Child = new StackPanel { Children = { header, content } } }.Themed("MatCard");
    }

    /// <summary>An entry of the profile choice ("Kein Profil" or a profile).</summary>
    public sealed record ProfileChoice(Profile? Profile)
    {
        public override string ToString() => Profile?.Name ?? T("Kein Profil", "No profile");
    }

    /// <summary>An entry of the edition choice.</summary>
    public sealed record EditionChoice(WindowsEdition Edition)
    {
        public override string ToString() => Edition.Size > 0 ? $"{Edition.Name} ({Ui.FormatSize(Edition.Size)})" : Edition.Name;
    }
}
