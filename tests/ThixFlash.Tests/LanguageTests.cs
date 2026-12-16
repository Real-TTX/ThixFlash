using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MatDesktop;
using ThixFlash.Core.Business;
using ThixFlash.Core.Models;
using ThixFlash.Pages;

namespace ThixFlash.Tests;

/// <summary>
/// ThixFlash in English (MatDesign docs/LANGUAGES.md, section 6): every page, tab and form of the main window and every tab of "Download images", opened with the sample data,
/// shows no German text: no ä, ö, ü or ß and none of the German words of <see cref="GermanWord"/>. The texts read are what a person reads or hears: the text of a text block, the
/// content and header of a control, a watermark, a tooltip, the name for a screen reader, the title, description, label and hint of MatDesktop's rows and fields. Data stays as it
/// is (<see cref="IsData"/>): the sample files, drives and volume labels, and the catalog (catalog/images.json is German: its names and descriptions are the repository's).
/// The tests run one after the other (TestData: no parallel tests), so switching the language of the process here touches no other test.
/// </summary>
public sealed partial class LanguageTests : IDisposable
{
    private const long MiB = 1024 * 1024;

    /// <summary>Texts that are German on purpose: the name of a language in itself.</summary>
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal) { "Deutsch" };

    private readonly TestData _data;

    public LanguageTests()
    {
        // English before the test data, so what the fresh data folder makes is made in the language of the program
        App.ApplyLanguage("en");
        _data = new TestData();
    }

    public void Dispose()
    {
        App.ApplyLanguage("de");
        _data.Dispose();
    }

    [GeneratedRegex(@"[äöüÄÖÜß]|\b(?:und|oder|nicht|kein|keine|keinen|mit|ohne|für|bei|auf|von|vom|zum|zur|der|die|das|den|dem|des|ist|sind|wird|werden|alle|Laufwerk|Laufwerke|Sicherung|Sicherungen|Profil|Verlauf|Schreiben|Stick erstellen|Formatieren|Prüfen|Auswerfen|Eigene|Datei|Dateien|Ordner|Einstellungen|Allgemein|Erweitert|Speichern|Zurück|Abbrechen|Neu|Bearbeiten|Suchen|Strg|Uhr|Anmelden|Trennen|Verbinden|Verbindungen?|Bitte|Images herunterladen|Neueste|Benutzer|Zeitzone|Tastatur|Konto)\b")]
    private static partial Regex GermanWord();

    [AvaloniaFact]
    public void Every_page_form_and_download_tab_speak_english()
    {
        Assert.False(MatLanguage.IsGerman);
        SampleData.Create();
        _data.Drives.AddRange(SampleData.Drives);
        _data.AddDrive("SanDisk", 600 * MiB);
        CatalogService.FetchForTests = SampleCatalog.Fetch;
        var data = DataTexts();
        var found = new SortedSet<string>(StringComparer.Ordinal);

        void Look(TopLevel top, string where, bool longer = false)
        {
            Settle(top, longer);
            foreach (var text in TextsOf(top))
            {
                if (!Allowed.Contains(text) && !IsData(text, data) && GermanWord().IsMatch(text))
                {
                    found.Add($"{where}: {text}");
                }
            }
        }

        var window = new MainWindow { Width = 1180, Height = 820 };
        window.ShowFromTray();
        Look(window, "Write", longer: true);

        // the write page with every kind of image and every tab that applies to it
        var write = window.WritePage;
        foreach (var image in new[] { SampleData.WindowsIso, SampleData.PiImage, SampleData.UnraidArchive, SampleData.LinuxIso })
        {
            Wait(window, write.SetImageAsync(SampleData.PathOf(image)));
            write.SelectDrive(SampleData.Drives[0].Id);
            if (image == SampleData.WindowsIso)
            {
                // a text of the core library made on another thread (the image is read in the background)
                Settle(window, false);
                Assert.Contains("Windows 11 – Installer", TextsOf(window));
            }

            if (image == SampleData.PiImage)
            {
                write.RaspberryPiEditor.Load(new RaspberryPiOptions { IsEnabled = true, HostName = "wohnzimmer", UserName = "anna", EnableSsh = true, WifiName = "Zuhause" });
            }

            foreach (var tab in new[] { write.GeneralTab, write.WindowsTab, write.RaspberryPiTab, write.UnraidTab, write.FilesTab }.Where(tab => tab.IsVisible))
            {
                write.Tabs.SelectedItem = tab;
                Look(window, $"Write, {image}, {tab.Header}");
            }
        }

        write.Tabs.SelectedItem = write.GeneralTab;
        window.ShowBackups();
        Look(window, "Backups", longer: true);
        window.ShowBackups(newBackup: true, driveId: SampleData.Drives[1].Id);
        Look(window, "Backup form", longer: true);
        window.BackupsPage.ShowList();

        window.ShowProfiles();
        Look(window, "Profiles", longer: true);
        foreach (var profile in ProfileService.List())
        {
            window.ProfilesPage.ShowEdit(profile);
            Look(window, $"Profile {profile.Name}");
            foreach (var tab in window.GetVisualDescendants().OfType<TabControl>().SelectMany(tabs => tabs.Items.OfType<TabItem>().Where(tab => tab.IsVisible).Select(tab => (tabs, tab))).ToList())
            {
                tab.tabs.SelectedItem = tab.tab;
                Look(window, $"Profile {profile.Name}, {tab.tab.Header}");
            }

            window.ProfilesPage.ShowList();
        }

        window.ShowNewProfile(new ProfileInput());
        Look(window, "New profile");
        window.ProfilesPage.ShowList();

        window.ShowDrives();
        Look(window, "Drives", longer: true);
        window.DrivesPage.ShowFormat(SampleData.Drives[0]);
        Look(window, "Format");
        window.DrivesPage.ShowList();

        window.ShowHistory();
        Look(window, "History", longer: true);

        foreach (var tab in new[] { SettingsPage.GeneralTab, SettingsPage.WritingTab, SettingsPage.CloudTab, SettingsPage.UpdatesTab })
        {
            window.ShowSettings(tab);
            Look(window, $"Settings, {tab}");
        }

        window.SettingsPage.Tabs.SelectedItem = window.SettingsPage.Tabs.Items.OfType<TabItem>().Last();
        Look(window, "Settings, advanced");

        window.ShowAbout();
        Look(window, "About");
        window.IsExiting = true;
        window.Close();

        // "Download images": every tab, Ubuntu opened with its versions
        var dialog = new Dialogs.CatalogDialog();
        dialog.Show();
        Wait(dialog, dialog.LoadAsync());
        foreach (var section in dialog.SectionIds)
        {
            Wait(dialog, dialog.LoadAsync(section));
            Wait(dialog, dialog.Resolving);
            Look(dialog, $"Download images, {section}", longer: true);
        }

        Wait(dialog, dialog.LoadAsync("linux"));
        Wait(dialog, dialog.OpenAsync(dialog.ListOf("linux").Entries.First(entry => entry.Name == "Ubuntu")));
        Wait(dialog, dialog.Resolving);
        Look(dialog, "Download images, Ubuntu", longer: true);

        // no reading of versions may outlive the test: it would write into the catalog cache of the next test's data folder
        for (var round = 0; round < 5; round++)
        {
            Wait(dialog, dialog.Resolving);
            Settle(dialog, true);
        }

        dialog.Close();
        Settle(dialog, true);

        Assert.True(found.Count == 0, "German texts in the English program:\n" + string.Join("\n", found));
    }

    [AvaloniaFact]
    public void The_setting_row_offers_the_system_deutsch_and_english_in_english()
    {
        var page = new SettingsPage();
        var row = page.FindControl<MatLanguageRow>("LanguageRow")!;
        Assert.Equal(["Deutsch", "English"], row.Choice.Items.OfType<MatLanguageChoice>().Skip(1).Select(choice => choice.Label));
        Assert.StartsWith("Like the system", row.Choice.Items.OfType<MatLanguageChoice>().First().Label, StringComparison.Ordinal);
    }

    /// <summary>
    /// The data the pictures show: the sample files, the drives and their volume labels, the profiles' own values (host, user, Wi-Fi) and every text of the catalog
    /// (catalog/images.json and the sample answers of its sources) – not texts of the program.
    /// </summary>
    private HashSet<string> DataTexts()
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        void Add(string? part)
        {
            if (string.IsNullOrWhiteSpace(part))
            {
                return;
            }

            words.Add(part.Trim());
            foreach (var piece in part.Split('/', '\\', ' ', '.', '-', '_', '(', ')', ',', ':', '–', '„', '“', '"'))
            {
                if (piece.Length > 2)
                {
                    words.Add(piece);
                }
            }
        }

        void AddJson(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.String:
                    Add(element.GetString());
                    break;
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                    {
                        AddJson(property.Value);
                    }

                    break;
                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray())
                    {
                        AddJson(item);
                    }

                    break;
            }
        }

        using (var catalog = JsonDocument.Parse(CatalogFile.Embedded(), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }))
        {
            AddJson(catalog.RootElement);
        }

        foreach (var answer in SampleCatalog.Texts.Values)
        {
            foreach (var line in answer.Split('\n'))
            {
                Add(line);
            }
        }

        foreach (var name in new[] { SampleData.WindowsIso, SampleData.LinuxIso, SampleData.PiImage, SampleData.UnraidArchive, "Wohnzimmer-Pi-2026-11-27.img.gz" })
        {
            Add(name);
        }

        foreach (var drive in _data.Drives)
        {
            Add(drive.Model);
            foreach (var volume in drive.Volumes)
            {
                Add(volume.Label);
            }
        }

        foreach (var profile in ProfileService.List())
        {
            Add(profile.RaspberryPi.HostName);
            Add(profile.RaspberryPi.UserName);
            Add(profile.RaspberryPi.WifiName);
            Add(profile.Windows.LocalAccountName);
        }

        return words;
    }

    private static bool IsData(string text, HashSet<string> data) =>
        data.Contains(text) || GermanWord().Matches(text).All(match => data.Any(word => word.Contains(match.Value, StringComparison.Ordinal) && text.Contains(word, StringComparison.Ordinal)));

    private static void Wait(TopLevel top, Task task)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!task.IsCompleted && watch.Elapsed < TimeSpan.FromMinutes(1))
        {
            Settle(top, false);
        }

        task.GetAwaiter().GetResult();
        Settle(top, false);
    }

    private static void Settle(TopLevel top, bool longer)
    {
        for (var round = 0; round < (longer ? 30 : 8); round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(longer ? 30 : 15);
        }

        Dispatcher.UIThread.RunJobs();
        top.UpdateLayout();
    }

    /// <summary>What a person reads or hears in a window, as it is drawn now.</summary>
    private static IEnumerable<string> TextsOf(TopLevel top)
    {
        var controls = top.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible)
            .Concat(top.GetLogicalDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible))
            .Distinct();
        foreach (var control in controls)
        {
            foreach (var text in TextsOf(control))
            {
                if (!string.IsNullOrWhiteSpace(text))
                {
                    yield return text.Trim();
                }
            }
        }
    }

    private static IEnumerable<string?> TextsOf(Control control)
    {
        yield return AutomationProperties.GetName(control);
        yield return ToolTip.GetTip(control) as string;
        switch (control)
        {
            case TextBlock block:
                yield return block.Text;
                break;
            case TextBox box:
                yield return box.Watermark;
                break;
            case MatSettingRow row:
                yield return row.Title;
                yield return row.Description;
                break;
            case MatFormField field:
                yield return field.Label;
                yield return field.Hint;
                break;
            case Avalonia.Controls.Primitives.HeaderedContentControl headered:
                yield return headered.Header as string;
                yield return headered.Content as string;
                break;
            case ContentControl content:
                yield return content.Content as string;
                break;
        }
    }
}
