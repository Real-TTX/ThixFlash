using MatCloud.Contract;
using ThixFlash.Core.Business;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;
using ThixFlash.Core.Platform;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ThixFlash.Tests;

/// <summary>
/// The test process never sees the person's data folder (%LocalAppData%\ThixFlash, ~/Library/Application Support/ThixFlash): from the
/// moment the assembly loads – before any test, also those without <see cref="TestData"/> – and between the tests the data folder is
/// <see cref="Outside"/>. Work that ends after its test (an image the write page inspected and then remembers) lands there, not in the
/// person's settings.json. The variable also covers a program a test starts.
/// </summary>
internal static class TestSandbox
{
    public static readonly string Outside = Path.Combine(Path.GetTempPath(), "thixflash-tests", "outside-" + Environment.ProcessId);

    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Initialize()
    {
        Directory.CreateDirectory(Outside);
        Environment.SetEnvironmentVariable(AppPaths.DataDirectoryVariable, Outside);
        AppPaths.UseDirectoryForTests(Outside);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                Directory.Delete(Outside, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        };
    }
}

/// <summary>
/// Every test gets its own data folder, drives that are image files (no real drive is ever listed or written), a token store in memory and no
/// machine policies. Nothing a test does touches real drives, settings, the Keychain or the registry, no file is opened, shown or moved to the trash by the
/// system (<see cref="FileSystemActions.ForTests"/>), and no address or folder opens (<see cref="Ui.OpenExternalForTests"/>).
/// </summary>
internal sealed class TestData : IDisposable
{
    public TestData()
    {
        UiTestApp.BeginTest();
        Folder = Path.Combine(Path.GetTempPath(), "thixflash-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        FlashStore.Close();
        AppPaths.UseDirectoryForTests(Folder);
        SettingsStore.Reset();
        TokenStore.UseMemoryForTests(true);
        CloudHandoff.Folder = Path.Combine(Folder, "handoff"); // never the sign-in a real MatLauncher left
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        CloudClient.HandlerForTests = null;
        Ui.OpenExternalForTests = _ => { }; // never a real browser or folder
        FileSystemActions.ForTests = (action, path) => Actions.Add((action, path));
        SyncService.ResetForTests();
        // never the real diskutil, diskpart, dism or PowerShell: every program answers "done"; the drives are the ones a test gives
        ProcessRunner.ForTests = (_, _) => new ProcessResult(0, "", "");
        DriveService.ListForTests = () => Drives;
        DriveService.Refresh();
        CatalogService.FetchForTests = null;
        CatalogService.DownloadForTests = null;
        CatalogService.BrowserFoldersForTests = null;
        CatalogService.BrowserPollInterval = TimeSpan.FromSeconds(2);
        RaspberryPiService.KeyFolderForTests = Path.Combine(Folder, "no-keys"); // never the SSH keys of the person
    }

    public string Folder { get; }

    /// <summary>The drives of the test (image files in the data folder; add with <see cref="AddDrive"/>).</summary>
    public List<TargetDrive> Drives { get; } = [];

    /// <summary>An image file standing in for a stick of the given size (created when first written).</summary>
    public TargetDrive AddDrive(string name, long size, bool removable = true)
    {
        var drive = new TargetDrive { Id = Path.Combine(Folder, name + ".img"), Model = name, Size = size, IsFile = true, IsRemovable = removable, Bus = DriveBus.Usb };
        Drives.Add(drive);
        DriveService.Refresh();
        return drive;
    }

    /// <summary>What the system would have done (open, reveal, trash, delete) with which path.</summary>
    public List<(string Action, string Path)> Actions { get; } = [];

    public void Dispose()
    {
        try
        {
            UiTestApp.CloseWindows();
        }
        finally
        {
            Restore();
        }
    }

    private void Restore()
    {
        SyncService.Stop();
        ProcessRunner.ForTests = null;
        DriveService.ListForTests = null;
        CatalogService.FetchForTests = null;
        CatalogService.DownloadForTests = null;
        CatalogService.BrowserFoldersForTests = null;
        CatalogService.BrowserPollInterval = TimeSpan.FromSeconds(2);
        FlashStore.Close();
        CloudClient.HandlerForTests = null;
        Ui.OpenExternalForTests = null;
        FileSystemActions.ForTests = null;
        AccessPolicy.UsePolicyReaderForTests(null);
        TokenStore.UseMemoryForTests(false);
        CloudHandoff.Folder = CloudHandoff.DefaultFolder();
        SettingsStore.Reset();
        AppPaths.UseDirectoryForTests(TestSandbox.Outside); // never null: that is the person's folder
        AppClock.Pin(null);
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
