using System.Globalization;
using System.Xml.Linq;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Imaging;

/// <summary>
/// The autounattend.xml of the Windows options (like Rufus' "Windows User Experience"): Windows Setup finds it at the root of the stick and
/// answers its questions with it. Only what was chosen goes in; for both amd64 and arm64 (Setup takes the components of its own architecture).
/// </summary>
internal static class WindowsUnattend
{
    private static readonly XNamespace Unattend = "urn:schemas-microsoft-com:unattend";
    private static readonly XNamespace Wcm = "http://schemas.microsoft.com/WMIConfig/2002/State";
    private static readonly string[] Architectures = ["amd64", "arm64"];

    /// <summary>The XML for the setup stick (with the windowsPE pass) or for an applied Windows (Windows To Go: Windows\Panther\unattend.xml).</summary>
    public static string Build(WindowsSetupOptions options, bool forInstalledWindows = false)
    {
        var root = new XElement(Unattend + "unattend", new XAttribute(XNamespace.Xmlns + "wcm", Wcm));
        if (!forInstalledWindows && (options.RemoveHardwareChecks || options.SkipLicenseQuestion))
        {
            root.Add(Pass("windowsPE", Architectures.Select(architecture => WindowsPeSetup(options, architecture))));
        }

        var specialize = SpecializeCommands(options);
        if (specialize.Count > 0)
        {
            root.Add(Pass("specialize", Architectures.Select(architecture => Component("Microsoft-Windows-Deployment", architecture,
                new XElement(Unattend + "RunSynchronous", specialize.Select((command, index) => RunCommand("RunSynchronousCommand", index + 1, command, "Path")))))));
        }

        var oobe = Architectures.SelectMany(architecture => OobeComponents(options, architecture)).ToList();
        if (oobe.Count > 0)
        {
            root.Add(Pass("oobeSystem", oobe));
        }

        return new XDocument(new XDeclaration("1.0", "utf-8", null), root).Declaration + Environment.NewLine + root;
    }

    /// <summary>Language, keyboard and time zone of this computer (Windows names; on a Mac the time zone is translated).</summary>
    public static WindowsSetupOptions WithRegionalSettingsOfThisComputer(WindowsSetupOptions options)
    {
        if (!options.UseRegionalSettings)
        {
            return options;
        }

        var culture = CultureInfo.CurrentCulture;
        var keyboard = culture.KeyboardLayoutId > 0 ? culture.KeyboardLayoutId : culture.LCID;
        var zone = TimeZoneInfo.Local.Id;
        if (!OperatingSystem.IsWindows() && TimeZoneInfo.TryConvertIanaIdToWindowsId(zone, out var windowsZone))
        {
            zone = windowsZone;
        }

        return options with
        {
            Locale = culture.Name.Length > 0 ? culture.Name : "en-US",
            InputLocale = $"{keyboard:x4}:{keyboard:x8}",
            TimeZone = zone,
        };
    }

    private static XElement WindowsPeSetup(WindowsSetupOptions options, string architecture)
    {
        var component = Component("Microsoft-Windows-Setup", architecture);
        if (options.SkipLicenseQuestion)
        {
            component.Add(new XElement(Unattend + "UserData", new XElement(Unattend + "AcceptEula", "true")));
        }

        if (options.RemoveHardwareChecks)
        {
            string[] checks = ["BypassTPMCheck", "BypassSecureBootCheck", "BypassRAMCheck"];
            component.Add(new XElement(Unattend + "RunSynchronous", checks.Select((check, index) =>
                RunCommand("RunSynchronousCommand", index + 1, $@"reg add HKLM\SYSTEM\Setup\LabConfig /v {check} /t REG_DWORD /d 1 /f", "Path"))));
        }

        return component;
    }

    private static List<string> SpecializeCommands(WindowsSetupOptions options)
    {
        var commands = new List<string>();
        if (options.AllowLocalAccount)
        {
            commands.Add(@"reg add HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\OOBE /v BypassNRO /t REG_DWORD /d 1 /f");
        }

        if (options.DisableBitLocker)
        {
            commands.Add(@"reg add HKLM\SYSTEM\CurrentControlSet\Control\BitLocker /v PreventDeviceEncryption /t REG_DWORD /d 1 /f");
        }

        return commands;
    }

    private static IEnumerable<XElement> OobeComponents(WindowsSetupOptions options, string architecture)
    {
        if (options.UseRegionalSettings && options.Locale.Length > 0)
        {
            yield return Component("Microsoft-Windows-International-Core", architecture,
                new XElement(Unattend + "InputLocale", options.InputLocale.Length > 0 ? options.InputLocale : options.Locale),
                new XElement(Unattend + "SystemLocale", options.Locale),
                new XElement(Unattend + "UILanguage", options.Locale),
                new XElement(Unattend + "UserLocale", options.Locale));
        }

        var shell = Component("Microsoft-Windows-Shell-Setup", architecture);
        if (options.UseRegionalSettings && options.TimeZone.Length > 0)
        {
            shell.Add(new XElement(Unattend + "TimeZone", options.TimeZone));
        }

        var oobe = new XElement(Unattend + "OOBE");
        if (options.DisableDataCollection)
        {
            oobe.Add(new XElement(Unattend + "ProtectYourPC", "3"));
        }

        if (options.SkipLicenseQuestion)
        {
            oobe.Add(new XElement(Unattend + "HideEULAPage", "true"));
        }

        var account = options.LocalAccountName.Trim();
        if (options.AllowLocalAccount || account.Length > 0)
        {
            oobe.Add(new XElement(Unattend + "HideOnlineAccountScreens", "true"));
        }

        if (oobe.HasElements)
        {
            shell.Add(oobe);
        }

        if (account.Length > 0)
        {
            // no password: Windows asks for one at the first sign-in ("Password" alone, UTF-16 + base64, is the empty password)
            shell.Add(new XElement(Unattend + "UserAccounts", new XElement(Unattend + "LocalAccounts",
                new XElement(Unattend + "LocalAccount", new XAttribute(Wcm + "action", "add"),
                    new XElement(Unattend + "Name", account),
                    new XElement(Unattend + "DisplayName", account),
                    new XElement(Unattend + "Group", "Administrators;Power Users"),
                    new XElement(Unattend + "Password",
                        new XElement(Unattend + "Value", "UABhAHMAcwB3AG8AcgBkAA=="),
                        new XElement(Unattend + "PlainText", "false"))))));
            shell.Add(new XElement(Unattend + "FirstLogonCommands",
                RunCommand("SynchronousCommand", 1, $"net user \"{account}\" /logonpasswordchg:yes", "CommandLine"),
                RunCommand("SynchronousCommand", 2, "net accounts /maxpwage:unlimited", "CommandLine")));
        }

        if (shell.HasElements)
        {
            yield return shell;
        }
    }

    private static XElement Pass(string name, IEnumerable<XElement> components) =>
        new(Unattend + "settings", new XAttribute("pass", name), components);

    private static XElement Component(string name, string architecture, params object[] content) =>
        new(Unattend + "component",
            new XAttribute("name", name),
            new XAttribute("processorArchitecture", architecture),
            new XAttribute("publicKeyToken", "31bf3856ad364e35"),
            new XAttribute("language", "neutral"),
            new XAttribute("versionScope", "nonSxS"),
            content);

    private static XElement RunCommand(string element, int order, string command, string commandElement) =>
        new(Unattend + element, new XAttribute(Wcm + "action", "add"),
            new XElement(Unattend + "Order", order),
            new XElement(Unattend + commandElement, command));
}
