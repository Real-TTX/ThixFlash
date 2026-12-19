using ThixFlash.Core.Infrastructure;

namespace ThixFlash.Core.Business;

/// <summary>
/// The secrets of this device (the passwords of Raspberry Pi setups: of the profiles and of the last card): kept where only this user can read them (Windows DPAPI in
/// settings.json, macOS Keychain) and never in a record, the cloud or a log.
/// </summary>
internal static class SecretService
{
    public static void Save(string key, string secret)
    {
        var protectedValue = TokenStore.Save(key, secret);
        SettingsService.UpdateSecrets(secrets => new Dictionary<string, string>(secrets) { [key] = protectedValue });
    }

    /// <summary>Saves a secret; an empty one is forgotten.</summary>
    public static void SaveOrForget(string key, string secret)
    {
        if (secret.Length > 0)
        {
            Save(key, secret);
        }
        else
        {
            Forget(key);
        }
    }

    public static string? Read(string key) =>
        SettingsService.Get().ProtectedSecrets.TryGetValue(key, out var protectedValue) ? TokenStore.Read(key, protectedValue) : null;

    public static bool Has(string key) => SettingsService.Get().ProtectedSecrets.ContainsKey(key);

    public static void Forget(string key)
    {
        if (!Has(key))
        {
            return;
        }

        TokenStore.Delete(key);
        SettingsService.UpdateSecrets(secrets =>
        {
            var copy = new Dictionary<string, string>(secrets);
            copy.Remove(key);
            return copy;
        });
    }
}
