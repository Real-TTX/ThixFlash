using System.Text.Json;
using ThixFlash.Core.Business;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;

namespace ThixFlash.Tests;

/// <summary>
/// The sync with MatCloud's general sync against <see cref="FakeCloud"/>: two computers (two data folders and computer names) that keep their
/// profiles the same – new, changed, deleted – while the passwords of a Raspberry Pi setup, the image paths and the own files of a computer stay
/// on it, and the history never leaves it; the sign-in with a password and in the browser.
/// </summary>
public sealed class SyncTests : IDisposable
{
    private const string Server = "https://cloud.example.test";

    private readonly TestData _data = new();
    private readonly FakeCloud _cloud = new();
    private readonly Device _anna;
    private readonly Device _laptop;

    public SyncTests()
    {
        CloudClient.HandlerForTests = () => _cloud;
        _anna = new Device(Path.Combine(_data.Folder, "anna-pc"), "ANNA-PC");
        _laptop = new Device(Path.Combine(_data.Folder, "laptop"), "LAPTOP");
    }

    public void Dispose()
    {
        AppInfo.Pin(null);
        _data.Dispose();
    }

    [Fact]
    public async Task Two_computers_share_profiles_but_never_a_password_a_path_of_this_computer_or_the_history()
    {
        _anna.Use();
        var image = Path.Combine(_data.Folder, "raspios.img");
        File.WriteAllBytes(image, new byte[4096]);
        var local = Path.Combine(_data.Folder, "big-driver.bin");
        File.WriteAllBytes(local, new byte[400 * 1024]);
        var profile = ProfileService.Create(new ProfileInput
        {
            Name = "Raspberry Pi – Wohnzimmer",
            ImagePath = image,
            RaspberryPi = new RaspberryPiOptions
            {
                IsEnabled = true, HostName = "wohnzimmer", UserName = "anna", Password = "pi-geheim-123", WifiName = "Zuhause", WifiPassword = "wlan-geheim-456", WifiCountry = "DE",
            },
            EmbeddedFiles = [new InjectedFile { TargetPath = "notes/readme.txt", ContentBase64 = Convert.ToBase64String("hallo"u8.ToArray()) }],
            LocalFiles = [new InjectedFile { TargetPath = "big-driver.bin", SourcePath = local }],
        });
        Assert.Equal("pi-geheim-123", ProfileService.Get(profile.Id)!.RaspberryPi.Password);
        await _anna.ConnectAsync();
        await _anna.SyncAsync();

        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();
        var seen = Assert.Single(ProfileService.List());
        Assert.Equal("Raspberry Pi – Wohnzimmer", seen.Name);
        Assert.Equal("wohnzimmer", seen.RaspberryPi.HostName);
        Assert.Equal("raspios.img", seen.ImageName);
        Assert.Equal("notes/readme.txt", Assert.Single(seen.EmbeddedFiles).TargetPath);

        // what belongs to the first computer stayed there: the passwords, the path of the image, the own file of that computer
        Assert.Equal("", seen.RaspberryPi.Password);
        Assert.Equal("", seen.RaspberryPi.WifiPassword);
        Assert.Equal("", seen.ImagePath);
        Assert.Empty(seen.LocalFiles);
        Assert.DoesNotContain(_cloud.Items.Values, item => item.Data?.Contains("geheim", StringComparison.Ordinal) == true);
        Assert.DoesNotContain(_cloud.Items.Values, item => item.Data?.Contains(_data.Folder.Replace("\\", "\\\\", StringComparison.Ordinal), StringComparison.Ordinal) == true);

        // changed on the laptop, seen on the first computer – with its own password and path still there
        ProfileService.Update(seen.Id, ProfileService.ToInput(seen) with { Description = "neu vom Laptop" });
        await _laptop.SyncAsync();
        await _anna.SyncAsync();
        var back = Assert.Single(ProfileService.List());
        Assert.Equal("neu vom Laptop", back.Description);
        Assert.Equal("pi-geheim-123", back.RaspberryPi.Password);
        Assert.Equal(image, back.ImagePath);

        // deleted on the first computer, gone on the laptop
        ProfileService.Delete(back.Id);
        await _anna.SyncAsync();
        await _laptop.SyncAsync();
        Assert.Empty(ProfileService.List());
        Assert.DoesNotContain(_cloud.Items.Values, item => item.Collection == "history");
    }

    [Fact]
    public async Task The_items_in_the_cloud_are_the_records_as_json_in_their_collection()
    {
        _anna.Use();
        var profile = ProfileService.Create(new ProfileInput
        {
            Name = "Windows 11",
            Mode = WriteMode.Files,
            Windows = new WindowsSetupOptions { RemoveHardwareChecks = true, LocalAccountName = "Anna" },
        });
        await _anna.ConnectAsync();
        await _anna.SyncAsync();
        var item = Assert.Single(_cloud.Items.Values, candidate => candidate.Collection == "profiles");
        Assert.Equal(profile.Id.ToString("D"), item.Key);
        using var json = JsonDocument.Parse(item.Data!);
        Assert.Equal("Files", json.RootElement.GetProperty("mode").GetString());
        Assert.True(json.RootElement.GetProperty("windows").GetProperty("removeHardwareChecks").GetBoolean());
        Assert.Equal("Anna", json.RootElement.GetProperty("windows").GetProperty("localAccountName").GetString());
        Assert.False(json.RootElement.TryGetProperty("syncState", out _));
        Assert.False(json.RootElement.TryGetProperty("imagePath", out _));
        Assert.False(json.RootElement.GetProperty("raspberryPi").TryGetProperty("password", out _));
    }

    [Fact]
    public async Task Signing_in_in_the_browser_waits_for_the_code_to_be_confirmed()
    {
        _anna.Use();
        var codes = new List<string>();
        var opened = new List<string>();
        var task = SyncService.ConnectInBrowserAsync(Server, "ANNA-PC", start => codes.Add(start.Code), opened.Add);
        while (codes.Count == 0)
        {
            await Task.Delay(10);
        }

        _cloud.Approve(codes[0]);
        Assert.True(await task);
        Assert.True(SettingsService.Get().Cloud.IsConnected);
        Assert.Single(opened);
        await SyncService.DisconnectAsync();
        Assert.False(SettingsService.Get().Cloud.IsConnected);
    }

    [Fact]
    public async Task A_wrong_password_shows_at_its_field()
    {
        _anna.Use();
        var error = await Assert.ThrowsAsync<BusinessException>(() => SyncService.ConnectAsync(Server, FakeCloud.UserName, "falsch", "ANNA-PC"));
        Assert.Equal("Password", error.Field);
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableCloud");
        await Assert.ThrowsAsync<BusinessException>(() => SyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "ANNA-PC"));
    }

    /// <summary>One computer: its own data folder and name. <see cref="Use"/> switches the process over to it.</summary>
    private sealed class Device(string folder, string name)
    {
        public void Use()
        {
            SyncService.Stop();
            FlashStore.Close();
            AppPaths.UseDirectoryForTests(folder);
            Directory.CreateDirectory(folder);
            SettingsStore.Reset();
            AppInfo.Pin("1.0.0", "release", 1, name);
        }

        public async Task ConnectAsync()
        {
            Use();
            await SyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, name);
            SyncService.Stop(); // the tests sync step by step
        }

        public async Task SyncAsync()
        {
            Use();
            await SyncService.SyncOnceAsync();
        }
    }
}
