using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Business;

/// <summary>
/// The profiles: a stick "as I always make it" (image, way of writing, Windows options, Raspberry Pi setup, own files) – list, create, change,
/// delete, and the request a profile becomes on the write page. Synced through the cloud; what belongs to this device stays here: the image
/// file and own files of this computer (AppSettings) and the passwords of the Raspberry Pi setup (SecretService).
/// </summary>
public static class ProfileService
{
    public const int MaxNameLength = 80;

    /// <summary>Small files are carried in the profile (and so reach every device), up to this size each.</summary>
    public const long MaxEmbeddedFileSize = 256 * 1024;

    /// <summary>All files carried in one profile together (the cloud takes 2 MB per item).</summary>
    public const long MaxEmbeddedTotal = 1024 * 1024;

    public static IReadOnlyList<Profile> List() => FlashStore.Load<Profile>().Select(WithDeviceData).ToList();

    public static Profile? Get(Guid id) => FlashStore.Find<Profile>(id) is { } profile ? WithDeviceData(profile) : null;

    public static Profile Create(ProfileInput input)
    {
        var checkedInput = Validate(input, null);
        var now = AppClock.Stamp();
        var profile = Apply(new Profile { CreateDate = now }, checkedInput) with { UpdateDate = now };
        FlashStore.Save(profile);
        SaveDeviceData(profile.Id, checkedInput);
        DataEvents.Raise(EntityKind.Profile, profile.Id);
        return Get(profile.Id)!;
    }

    public static Profile Update(Guid id, ProfileInput input)
    {
        var existing = FlashStore.Find<Profile>(id) ?? throw new BusinessException(T("Dieses Profil gibt es nicht mehr.", "This profile no longer exists."));
        var checkedInput = Validate(input, id);
        var profile = Apply(existing, checkedInput) with { UpdateDate = AppClock.Stamp() };
        FlashStore.Save(profile);
        SaveDeviceData(id, checkedInput);
        DataEvents.Raise(EntityKind.Profile, id);
        return Get(id)!;
    }

    public static void Delete(Guid id)
    {
        if (FlashStore.Find<Profile>(id) is null)
        {
            throw new BusinessException(T("Dieses Profil gibt es nicht mehr.", "This profile no longer exists."));
        }

        FlashStore.Delete(EntityKind.Profile, id, AppClock.Stamp(), keepTombstone: true);
        ForgetDeviceData(id);
        DataEvents.Raise(EntityKind.Profile, id);
    }

    /// <summary>A copy under a new name ("… (Kopie)").</summary>
    public static Profile Duplicate(Guid id)
    {
        var profile = Get(id) ?? throw new BusinessException(T("Dieses Profil gibt es nicht mehr.", "This profile no longer exists."));
        var name = F("{0} (Kopie)", "{0} (copy)", profile.Name);
        for (var number = 2; List().Any(other => string.Equals(other.Name, name, StringComparison.CurrentCultureIgnoreCase)); number++)
        {
            name = F("{0} (Kopie {1})", "{0} (copy {1})", profile.Name, number);
        }

        return Create(ToInput(profile) with { Name = name });
    }

    /// <summary>The input of the form for a profile (with its passwords of this device).</summary>
    public static ProfileInput ToInput(Profile profile) => new()
    {
        Name = profile.Name,
        Description = profile.Description,
        ImagePath = profile.ImagePath,
        ImageUrl = profile.ImageUrl,
        Mode = profile.Mode,
        Scheme = profile.Scheme,
        VolumeLabel = profile.VolumeLabel,
        Verify = profile.Verify,
        Eject = profile.Eject,
        BiosBoot = profile.BiosBoot,
        Windows = profile.Windows,
        RaspberryPi = profile.RaspberryPi,
        Unraid = profile.Unraid,
        EmbeddedFiles = profile.EmbeddedFiles,
        LocalFiles = profile.LocalFiles,
    };

    /// <summary>The files of the profile on this device: the carried ones and those of this computer.</summary>
    public static IReadOnlyList<InjectedFile> FilesOf(Profile profile) => profile.EmbeddedFiles.Concat(profile.LocalFiles).ToList();

    /// <summary>
    /// A file or folder of this computer for a profile: a small file is carried in the profile (every device has it), anything larger stays a
    /// path of this computer.
    /// </summary>
    public static InjectedFile FileFor(string sourcePath, string targetFolder)
    {
        var folder = targetFolder.Replace('\\', '/').Trim('/');
        var name = Path.GetFileName(sourcePath.TrimEnd('\\', '/'));
        var target = folder.Length > 0 ? $"{folder}/{name}" : name;
        if (File.Exists(sourcePath) && new FileInfo(sourcePath).Length <= MaxEmbeddedFileSize)
        {
            return new InjectedFile { TargetPath = target, ContentBase64 = Convert.ToBase64String(File.ReadAllBytes(sourcePath)) };
        }

        if (!File.Exists(sourcePath) && !Directory.Exists(sourcePath))
        {
            throw new BusinessException(F("„{0}“ gibt es nicht.", "“{0}” does not exist.", sourcePath), "Files");
        }

        return new InjectedFile { TargetPath = target, SourcePath = Path.GetFullPath(sourcePath) };
    }

    /// <summary>The device data of a profile go (it was deleted here or in the cloud).</summary>
    internal static void ForgetDeviceData(Guid id)
    {
        var key = id.ToString("D");
        SettingsService.UpdateProfilePaths(
            images => images.Where(pair => pair.Key != key).ToDictionary(),
            files => files.Where(pair => pair.Key != key).ToDictionary());
        SecretService.Forget(SecretKey(id, "pi-password"));
        SecretService.Forget(SecretKey(id, "wifi-password"));
    }

    internal static string SecretKey(Guid id, string what) => $"profile:{id:D}:{what}";

    private static ProfileInput Validate(ProfileInput input, Guid? id)
    {
        var name = input.Name.Trim();
        if (name.Length == 0)
        {
            throw new BusinessException(T("Bitte einen Namen für das Profil angeben.", "Please enter a name for the profile."), "ProfileName");
        }

        if (name.Length > MaxNameLength)
        {
            throw new BusinessException(F("Der Name ist zu lang (höchstens {0} Zeichen).", "The name is too long (at most {0} characters).", MaxNameLength), "ProfileName");
        }

        if (List().Any(other => other.Id != id && string.Equals(other.Name, name, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new BusinessException(F("Ein Profil „{0}“ gibt es schon.", "A profile “{0}” already exists.", name), "ProfileName");
        }

        if (input.ImagePath.Trim().Length > 0 && !File.Exists(input.ImagePath))
        {
            throw new BusinessException(T("Die Image-Datei gibt es nicht.", "The image file does not exist."), "Image");
        }

        var url = input.ImageUrl.Trim();
        if (url.Length > 0 && !(Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"))
        {
            throw new BusinessException(T("Das ist keine Web-Adresse (https://…).", "This is not a web address (https://…)."), "ImageUrl");
        }

        if (input.Mode is { } mode && !Enum.IsDefined(mode) || !Enum.IsDefined(input.Scheme))
        {
            throw new BusinessException(T("Diese Auswahl gibt es nicht.", "This choice does not exist."), "Mode");
        }

        FlashService.CheckLocalAccount(input.Windows.LocalAccountName);
        FlashService.CheckRaspberryPi(input.RaspberryPi, requirePasswords: false);
        var unraid = FlashService.CheckUnraid(input.Unraid) ?? new UnraidOptions();
        var embedded = input.EmbeddedFiles.Sum(file => file.ContentBase64.Length * 3L / 4);
        if (embedded > MaxEmbeddedTotal)
        {
            throw new BusinessException(F("Die im Profil gespeicherten Dateien sind zusammen zu groß (höchstens {0} KB).", "The files saved in the profile are too large together (at most {0} KB).", MaxEmbeddedTotal / 1024), "Files");
        }

        FlashService.CheckFiles(input.LocalFiles);
        return input with
        {
            Name = name,
            Description = input.Description.Trim(),
            ImagePath = input.ImagePath.Trim().Length > 0 ? Path.GetFullPath(input.ImagePath.Trim()) : "",
            ImageUrl = url,
            VolumeLabel = input.VolumeLabel.Trim(),
            Windows = input.Windows with { LocalAccountName = input.Windows.LocalAccountName.Trim(), Locale = "", InputLocale = "", TimeZone = "" },
            Unraid = unraid,
        };
    }

    private static Profile Apply(Profile profile, ProfileInput input) => profile with
    {
        Name = input.Name,
        Description = input.Description,
        ImageName = input.ImagePath.Length > 0 ? Path.GetFileName(input.ImagePath) : profile.ImageName,
        ImageUrl = input.ImageUrl,
        Mode = input.Mode,
        Scheme = input.Scheme,
        VolumeLabel = input.VolumeLabel,
        Verify = input.Verify,
        Eject = input.Eject,
        BiosBoot = input.BiosBoot,
        Windows = input.Windows,
        RaspberryPi = input.RaspberryPi with { Password = "", WifiPassword = "" },
        Unraid = input.Unraid,
        EmbeddedFiles = input.EmbeddedFiles,
    };

    private static void SaveDeviceData(Guid id, ProfileInput input)
    {
        var key = id.ToString("D");
        SettingsService.UpdateProfilePaths(
            images =>
            {
                var copy = new Dictionary<string, string>(images);
                if (input.ImagePath.Length > 0)
                {
                    copy[key] = input.ImagePath;
                }
                else
                {
                    copy.Remove(key);
                }

                return copy;
            },
            files => new Dictionary<string, IReadOnlyList<InjectedFile>>(files) { [key] = input.LocalFiles });
        SaveSecret(SecretKey(id, "pi-password"), input.RaspberryPi.Password);
        SaveSecret(SecretKey(id, "wifi-password"), input.RaspberryPi.WifiPassword);
    }

    private static void SaveSecret(string key, string value)
    {
        if (value.Length > 0)
        {
            SecretService.Save(key, value);
        }
        else
        {
            SecretService.Forget(key);
        }
    }

    private static Profile WithDeviceData(Profile profile)
    {
        var settings = SettingsService.Get();
        var key = profile.Id.ToString("D");
        return profile with
        {
            ImagePath = settings.ProfileImages.GetValueOrDefault(key) ?? "",
            LocalFiles = settings.ProfileFiles.GetValueOrDefault(key) ?? [],
            RaspberryPi = profile.RaspberryPi with
            {
                Password = SecretService.Read(SecretKey(profile.Id, "pi-password")) ?? "",
                WifiPassword = SecretService.Read(SecretKey(profile.Id, "wifi-password")) ?? "",
            },
        };
    }
}
