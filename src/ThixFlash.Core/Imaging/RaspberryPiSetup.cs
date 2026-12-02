using System.Text;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Imaging;

/// <summary>How a Raspberry Pi system takes its first-boot setup.</summary>
internal enum PiSetupStyle
{
    /// <summary>Raspberry Pi OS up to Bookworm: a script run once by systemd (firstrun.sh named in cmdline.txt).</summary>
    FirstRunScript = 0,

    /// <summary>Raspberry Pi OS from Trixie on, Ubuntu and others with cloud-init: user-data and network-config in the boot partition.</summary>
    CloudInit = 1,
}

/// <summary>The system found on the card: its os-release (VERSION_CODENAME, VERSION_ID, ID) when the root partition could be read.</summary>
internal sealed record PiSystem(string Id, string Codename, int Version)
{
    public static readonly PiSystem Unknown = new("", "", 0);

    /// <summary>
    /// Debian 13 (Trixie) and later, Ubuntu and anything unknown with cloud-init take user-data; Raspberry Pi OS 11/12 (Bullseye, Bookworm) and
    /// older take the script.
    /// </summary>
    public PiSetupStyle Style => Id is "debian" or "raspbian" && Version is > 0 and < 13 ? PiSetupStyle.FirstRunScript
        : Id.Length == 0 && Codename is "bookworm" or "bullseye" or "buster" ? PiSetupStyle.FirstRunScript
        : PiSetupStyle.CloudInit;

    /// <summary>Where the boot partition is mounted in the running system: /boot/firmware from Bookworm on, /boot before.</summary>
    public string BootFolder => Version is > 0 and < 12 || Codename is "bullseye" or "buster" ? "/boot" : "/boot/firmware";

    public static PiSystem FromOsRelease(string text)
    {
        var values = text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('=', 2))
            .Where(parts => parts.Length == 2)
            .ToDictionary(parts => parts[0].Trim(), parts => parts[1].Trim().Trim('"'), StringComparer.Ordinal);
        var version = int.TryParse(values.GetValueOrDefault("VERSION_ID")?.Split('.')[0], out var number) ? number : 0;
        return new PiSystem(values.GetValueOrDefault("ID") ?? "", values.GetValueOrDefault("VERSION_CODENAME") ?? "", version);
    }
}

/// <summary>
/// The files of the Raspberry Pi setup (hostname, user with password hash, SSH, Wi-Fi, time zone, keyboard): for the script style firstrun.sh and
/// the addition to cmdline.txt; for cloud-init user-data and network-config. Values go into the script single-quoted, into YAML double-quoted.
/// </summary>
internal static class RaspberryPiSetup
{
    public const string CmdlineAddition = " systemd.run={0}/firstrun.sh systemd.run_success_action=reboot systemd.unit=kernel-command-line.target";

    /// <summary>The files for the boot partition (name → text, LF line ends) and what cmdline.txt gets added (empty: nothing).</summary>
    public static (Dictionary<string, string> Files, string CmdlineAddition) Build(RaspberryPiJobSetup setup, PiSystem system)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        if (system.Style == PiSetupStyle.FirstRunScript)
        {
            files["firstrun.sh"] = FirstRunScript(setup, system.BootFolder);
            return (files, string.Format(System.Globalization.CultureInfo.InvariantCulture, CmdlineAddition, system.BootFolder));
        }

        files["user-data"] = UserData(setup);
        if (setup.WifiName.Length > 0)
        {
            files["network-config"] = NetworkConfig(setup);
        }

        if (setup.EnableSsh)
        {
            files["ssh"] = "";
        }

        return (files, "");
    }

    /// <summary>cmdline.txt with the addition (one line; an earlier addition is replaced).</summary>
    public static string ExtendCmdline(string cmdline, string addition)
    {
        var line = cmdline.Replace("\r", "", StringComparison.Ordinal).Split('\n')[0].TrimEnd();
        var earlier = line.IndexOf(" systemd.run=", StringComparison.Ordinal);
        if (earlier >= 0)
        {
            line = line[..earlier];
        }

        return line + addition + "\n";
    }

    internal static string FirstRunScript(RaspberryPiJobSetup setup, string bootFolder)
    {
        var script = new StringBuilder();
        script.Append("#!/bin/bash\n\nset +e\n\n");
        script.Append("# Written by ThixFlash: the setup of this card, run once at the first start.\n");
        script.Append("CUSTOM=/usr/lib/raspberrypi-sys-mods/imager_custom\n");
        script.Append("FIRSTUSER=`getent passwd 1000 | cut -d: -f1`\n");
        script.Append("FIRSTUSERHOME=`getent passwd 1000 | cut -d: -f6`\n\n");

        if (setup.HostName.Length > 0)
        {
            var host = Quote(setup.HostName);
            script.Append("CURRENT_HOSTNAME=`cat /etc/hostname | tr -d \" \\t\\n\\r\"`\n");
            script.Append($"if [ -f $CUSTOM ]; then\n   $CUSTOM set_hostname {host}\nelse\n");
            script.Append($"   echo {host} >/etc/hostname\n");
            script.Append($"   sed -i \"s/127.0.1.1.*$CURRENT_HOSTNAME/127.0.1.1\\t\"{host}\"/g\" /etc/hosts\nfi\n\n");
        }

        if (setup.UserName.Length > 0 && setup.PasswordHash.Length > 0)
        {
            var user = Quote(setup.UserName);
            var hash = Quote(setup.PasswordHash);
            script.Append("if [ -f /usr/lib/userconf-pi/userconf ]; then\n");
            script.Append($"   /usr/lib/userconf-pi/userconf {user} {hash}\nelse\n");
            script.Append($"   echo \"$FIRSTUSER:\"{hash} | chpasswd -e\n");
            script.Append($"   if [ \"$FIRSTUSER\" != {user} ]; then\n");
            script.Append($"      usermod -l {user} \"$FIRSTUSER\"\n      usermod -m -d \"/home/\"{user} {user}\n      groupmod -n {user} \"$FIRSTUSER\"\n");
            script.Append("      FIRSTUSERHOME=\"/home/\"" + user + "\n   fi\nfi\n");
            script.Append($"FIRSTUSER={user}\n\n");
        }

        if (setup.EnableSsh)
        {
            var keys = setup.SshPublicKeys.Replace("\r", "", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (keys.Length > 0)
            {
                script.Append("install -o \"$FIRSTUSER\" -m 700 -d \"$FIRSTUSERHOME/.ssh\"\n");
                script.Append("cat > \"$FIRSTUSERHOME/.ssh/authorized_keys\" <<'THIXFLASH_KEYS'\n");
                foreach (var key in keys)
                {
                    script.Append(key).Append('\n');
                }

                script.Append("THIXFLASH_KEYS\n");
                script.Append("chown \"$FIRSTUSER:$FIRSTUSER\" \"$FIRSTUSERHOME/.ssh/authorized_keys\"\nchmod 600 \"$FIRSTUSERHOME/.ssh/authorized_keys\"\n");
            }

            if (setup.SshKeysOnly)
            {
                script.Append("echo 'PasswordAuthentication no' >>/etc/ssh/sshd_config\n");
            }

            script.Append("if [ -f $CUSTOM ]; then\n   $CUSTOM enable_ssh\nelse\n   systemctl enable ssh\nfi\n\n");
        }

        if (setup.WifiName.Length > 0)
        {
            var ssid = Quote(setup.WifiName);
            var key = Quote(setup.WifiKey);
            var country = Quote(setup.WifiCountry.Length > 0 ? setup.WifiCountry : "DE");
            script.Append($"if [ -f $CUSTOM ]; then\n   $CUSTOM set_wlan {(setup.WifiHidden ? "-h " : "")}{ssid} {key} {country}\nelse\n");
            script.Append("cat >/etc/wpa_supplicant/wpa_supplicant.conf <<'THIXFLASH_WLAN'\n");
            script.Append($"country={setup.WifiCountry}\nctrl_interface=DIR=/var/run/wpa_supplicant GROUP=netdev\nap_scan=1\n\nupdate_config=1\nnetwork={{\n");
            if (setup.WifiHidden)
            {
                script.Append("\tscan_ssid=1\n");
            }

            script.Append($"\tssid=\"{setup.WifiName.Replace("\"", "", StringComparison.Ordinal)}\"\n\tpsk={setup.WifiKey}\n}}\nTHIXFLASH_WLAN\n");
            script.Append("   chmod 600 /etc/wpa_supplicant/wpa_supplicant.conf\n   rfkill unblock wifi\n");
            script.Append("   for filename in /var/lib/systemd/rfkill/*:wlan ; do\n       echo 0 > $filename\n   done\nfi\n\n");
        }

        if (setup.KeyboardLayout.Length > 0 || setup.TimeZone.Length > 0)
        {
            script.Append("if [ -f $CUSTOM ]; then\n");
            if (setup.KeyboardLayout.Length > 0)
            {
                script.Append($"   $CUSTOM set_keymap {Quote(setup.KeyboardLayout)}\n");
            }

            if (setup.TimeZone.Length > 0)
            {
                script.Append($"   $CUSTOM set_timezone {Quote(setup.TimeZone)}\n");
            }

            script.Append("else\n");
            if (setup.TimeZone.Length > 0)
            {
                script.Append($"   rm -f /etc/localtime\n   echo {Quote(setup.TimeZone)} >/etc/timezone\n   dpkg-reconfigure -f noninteractive tzdata\n");
            }

            if (setup.KeyboardLayout.Length > 0)
            {
                script.Append($"   cat >/etc/default/keyboard <<'THIXFLASH_KEYBOARD'\nXKBMODEL=\"pc105\"\nXKBLAYOUT=\"{setup.KeyboardLayout}\"\nXKBVARIANT=\"\"\nXKBOPTIONS=\"\"\nTHIXFLASH_KEYBOARD\n");
                script.Append("   dpkg-reconfigure -f noninteractive keyboard-configuration\n");
            }

            script.Append("fi\n\n");
        }

        script.Append($"rm -f {bootFolder}/firstrun.sh\n");
        script.Append($"sed -i 's| systemd.run.*||g' {bootFolder}/cmdline.txt\n");
        script.Append("exit 0\n");
        return script.ToString();
    }

    internal static string UserData(RaspberryPiJobSetup setup)
    {
        var yaml = new StringBuilder("#cloud-config\n# Written by ThixFlash: the setup of this card at the first start.\n");
        if (setup.HostName.Length > 0)
        {
            yaml.Append($"hostname: {Yaml(setup.HostName)}\nmanage_etc_hosts: true\n");
        }

        if (setup.TimeZone.Length > 0)
        {
            yaml.Append($"timezone: {Yaml(setup.TimeZone)}\n");
        }

        if (setup.KeyboardLayout.Length > 0)
        {
            yaml.Append($"keyboard:\n  model: pc105\n  layout: {Yaml(setup.KeyboardLayout)}\n");
        }

        var keys = setup.SshPublicKeys.Replace("\r", "", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (setup.UserName.Length > 0)
        {
            yaml.Append("users:\n");
            yaml.Append($"  - name: {Yaml(setup.UserName)}\n");
            yaml.Append("    groups: users,adm,dialout,audio,netdev,video,plugdev,cdrom,games,input,gpio,spi,i2c,render,sudo\n");
            yaml.Append("    shell: /bin/bash\n");
            yaml.Append("    sudo: ALL=(ALL) NOPASSWD:ALL\n");
            if (setup.PasswordHash.Length > 0)
            {
                yaml.Append($"    lock_passwd: false\n    passwd: {Yaml(setup.PasswordHash)}\n");
            }

            if (setup.EnableSsh && keys.Length > 0)
            {
                yaml.Append("    ssh_authorized_keys:\n");
                foreach (var key in keys)
                {
                    yaml.Append($"      - {Yaml(key)}\n");
                }
            }
        }

        if (setup.EnableSsh)
        {
            yaml.Append("enable_ssh: true\n");
            yaml.Append($"ssh_pwauth: {(setup.SshKeysOnly ? "false" : "true")}\n");
        }

        return yaml.ToString();
    }

    internal static string NetworkConfig(RaspberryPiJobSetup setup)
    {
        var yaml = new StringBuilder("network:\n  version: 2\n  wifis:\n    renderer: NetworkManager\n    wlan0:\n      dhcp4: true\n      optional: true\n");
        if (setup.WifiCountry.Length > 0)
        {
            yaml.Append($"      regulatory-domain: {Yaml(setup.WifiCountry)}\n");
        }

        yaml.Append($"      access-points:\n        {Yaml(setup.WifiName)}:\n          password: {Yaml(setup.WifiKey)}\n");
        if (setup.WifiHidden)
        {
            yaml.Append("          hidden: true\n");
        }

        return yaml.ToString();
    }

    /// <summary>A value for bash in single quotes ('it'"'"'s').</summary>
    internal static string Quote(string value) => "'" + value.Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'";

    /// <summary>A value for YAML in double quotes.</summary>
    internal static string Yaml(string value) => "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}
