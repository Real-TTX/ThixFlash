using System.Globalization;
using System.Text;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Imaging;

/// <summary>
/// The files of the Raspberry Pi setup in the boot partition, as the Raspberry Pi Imager writes them: firstrun.sh, run once by systemd (Raspberry Pi
/// OS up to Bookworm), or user-data, network-config and meta-data of cloud-init (Raspberry Pi OS from Trixie on, Ubuntu Server). Values go into the
/// script single-quoted, into YAML double-quoted.
/// </summary>
internal static class RaspberryPiSetup
{
    /// <summary>
    /// "/boot" for every release, as the Imager does: up to Bullseye the partition is mounted there, from Bookworm on the initramfs of Raspberry Pi OS
    /// (imager_fixup) looks for exactly this text and moves it to /boot/firmware.
    /// </summary>
    public const string RunScript = " systemd.run=/boot/firstrun.sh systemd.run_success_action=reboot systemd.unit=kernel-command-line.target";

    private const string Custom = "/usr/lib/raspberrypi-sys-mods/imager_custom";

    /// <summary>The kernel parameters ThixFlash and the Imager add: an earlier setup of the same card is replaced, not added to.</summary>
    private static readonly string[] OwnParameters = ["systemd.run=", "systemd.run_success_action=", "systemd.unit=kernel-command-line.target", "ds=nocloud", "cfg80211.ieee80211_regdom="];

    /// <summary>The files for the boot partition (name → text, LF line ends) and what cmdline.txt gets added.</summary>
    public static (Dictionary<string, string> Files, string CmdlineAddition) Build(RaspberryPiJobSetup setup)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        var addition = setup.WifiName.Length > 0 && setup.WifiCountry.Length > 0 ? $" cfg80211.ieee80211_regdom={setup.WifiCountry}" : "";
        if (setup.Format == PiSetupFormat.Script)
        {
            files["firstrun.sh"] = FirstRunScript(setup);
            return (files, addition + RunScript);
        }

        // a new instance for every card: cloud-init then takes the setup, and knows it again after a restart
        var instance = "thixflash-" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        files["meta-data"] = $"instance-id: {instance}\n";
        files["user-data"] = UserData(setup);
        if (setup.WifiName.Length > 0)
        {
            files["network-config"] = NetworkConfig(setup);
        }

        return (files, $"{addition} ds=nocloud;i={instance}");
    }

    /// <summary>cmdline.txt with the addition (one line; the parameters of an earlier setup are replaced).</summary>
    public static string ExtendCmdline(string cmdline, string addition)
    {
        var line = cmdline.Replace("\r", "", StringComparison.Ordinal).Split('\n')[0];
        var kept = line.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(parameter => !OwnParameters.Any(own => parameter.StartsWith(own, StringComparison.Ordinal)));
        return string.Join(' ', kept) + addition + "\n";
    }

    internal static string FirstRunScript(RaspberryPiJobSetup setup)
    {
        var script = new StringBuilder();
        void Line(string text) => script.Append(text).Append('\n');

        Line("#!/bin/bash");
        Line("");
        Line("set +e");
        Line("");
        Line("# Written by ThixFlash: the setup of this card, run once at the first start.");
        Line($"CUSTOM={Custom}");
        Line("FIRSTUSER=$(getent passwd 1000 | cut -d: -f1)");
        Line("FIRSTUSERHOME=$(getent passwd 1000 | cut -d: -f6)");
        Line("");

        if (setup.HostName.Length > 0)
        {
            Line($"NEW_HOSTNAME={Quote(setup.HostName)}");
            Line("CURRENT_HOSTNAME=$(tr -d ' \\t\\n\\r' </etc/hostname)");
            Line("if [ -f $CUSTOM ]; then");
            Line("   $CUSTOM set_hostname \"$NEW_HOSTNAME\"");
            Line("else");
            Line("   echo \"$NEW_HOSTNAME\" >/etc/hostname");
            Line("   sed -i \"s/127.0.1.1.*$CURRENT_HOSTNAME/127.0.1.1\\t$NEW_HOSTNAME/g\" /etc/hosts");
            Line("fi");
            Line("");
        }

        // SSH before the user: the keys go into the home of the first user, which moves along when that user gets the new name
        if (setup.EnableSsh)
        {
            var keys = Keys(setup);
            Line("if [ -f $CUSTOM ]; then");
            Line("   $CUSTOM enable_ssh" + (setup.SshKeysOnly ? " -k" : "") + string.Concat(keys.Select(key => " " + Quote(key))));
            Line("else");
            if (keys.Count > 0)
            {
                Line("   install -o \"$FIRSTUSER\" -m 700 -d \"$FIRSTUSERHOME/.ssh\"");
                Line("   printf '%s\\n'" + string.Concat(keys.Select(key => " " + Quote(key))) + " >\"$FIRSTUSERHOME/.ssh/authorized_keys\"");
                Line("   chown \"$FIRSTUSER:$FIRSTUSER\" \"$FIRSTUSERHOME/.ssh/authorized_keys\"");
                Line("   chmod 600 \"$FIRSTUSERHOME/.ssh/authorized_keys\"");
            }

            if (setup.SshKeysOnly)
            {
                Line("   echo 'PasswordAuthentication no' >>/etc/ssh/sshd_config");
            }

            Line("   systemctl enable ssh");
            Line("fi");
            Line("");
        }

        if (setup.UserName.Length > 0)
        {
            Line($"NEW_USER={Quote(setup.UserName)}");
            Line($"NEW_PASS={Quote(setup.PasswordHash)}");
            Line("if [ -f /usr/lib/userconf-pi/userconf ]; then");
            Line("   /usr/lib/userconf-pi/userconf \"$NEW_USER\" \"$NEW_PASS\"");
            Line("else");
            Line("   echo \"$FIRSTUSER:$NEW_PASS\" | chpasswd -e");
            Line("   if [ \"$FIRSTUSER\" != \"$NEW_USER\" ]; then");
            Line("      usermod -l \"$NEW_USER\" \"$FIRSTUSER\"");
            Line("      usermod -m -d \"/home/$NEW_USER\" \"$NEW_USER\"");
            Line("      groupmod -n \"$NEW_USER\" \"$FIRSTUSER\"");
            Line("      if grep -q '^autologin-user=' /etc/lightdm/lightdm.conf; then");
            Line("         sed -i \"s/^autologin-user=.*/autologin-user=$NEW_USER/\" /etc/lightdm/lightdm.conf");
            Line("      fi");
            Line("      if [ -f /etc/systemd/system/getty@tty1.service.d/autologin.conf ]; then");
            Line("         sed -i \"s/$FIRSTUSER/$NEW_USER/\" /etc/systemd/system/getty@tty1.service.d/autologin.conf");
            Line("      fi");
            Line("      if [ -f /etc/sudoers.d/010_pi-nopasswd ]; then");
            Line("         sed -i \"s/^$FIRSTUSER /$NEW_USER /\" /etc/sudoers.d/010_pi-nopasswd");
            Line("      fi");
            Line("   fi");
            Line("fi");
            if (setup.PasswordlessSudo)
            {
                Line(SudoersCommand(setup.UserName));
            }

            Line("");
        }

        if (setup.WifiName.Length > 0)
        {
            AddWifi(Line, setup);
        }

        if (setup.KeyboardLayout.Length > 0 || setup.TimeZone.Length > 0)
        {
            Line("if [ -f $CUSTOM ]; then");
            if (setup.KeyboardLayout.Length > 0)
            {
                Line($"   $CUSTOM set_keymap {Quote(setup.KeyboardLayout)}");
            }

            if (setup.TimeZone.Length > 0)
            {
                Line($"   $CUSTOM set_timezone {Quote(setup.TimeZone)}");
            }

            Line("else");
            if (setup.TimeZone.Length > 0)
            {
                Line("   rm -f /etc/localtime");
                Line($"   echo {Quote(setup.TimeZone)} >/etc/timezone");
                Line("   dpkg-reconfigure -f noninteractive tzdata");
            }

            if (setup.KeyboardLayout.Length > 0)
            {
                Line("   cat >/etc/default/keyboard <<'THIXFLASH_KEYBOARD'");
                Line($"XKBMODEL=\"pc105\"\nXKBLAYOUT=\"{setup.KeyboardLayout}\"\nXKBVARIANT=\"\"\nXKBOPTIONS=\"\"\nTHIXFLASH_KEYBOARD");
                Line("   dpkg-reconfigure -f noninteractive keyboard-configuration");
            }

            Line("fi");
            Line("");
        }

        if (setup.EnableI2c)
        {
            Line("raspi-config nonint do_i2c 0");
        }

        if (setup.EnableSpi)
        {
            Line("raspi-config nonint do_spi 0");
        }

        if (setup.EnableOneWire)
        {
            Line("raspi-config nonint do_onewire 0");
        }

        if (setup.Serial != PiSerial.Unchanged)
        {
            Line($"raspi-config nonint do_serial_cons {(setup.Serial == PiSerial.Hardware ? 1 : 0)}");
            Line($"raspi-config nonint do_serial_hw {(setup.Serial == PiSerial.Console ? "$(raspi-config nonint is_pifive && echo 1 || echo 0)" : "0")}");
        }

        // imager_fixup cuts the script at this line and writes its own end for /boot/firmware: keep the words as they are
        Line("rm -f /boot/firstrun.sh");
        Line("sed -i 's| systemd.run.*||g' /boot/cmdline.txt");
        Line("exit 0");
        return script.ToString();
    }

    private static void AddWifi(Action<string> line, RaspberryPiJobSetup setup)
    {
        // "-p": a password, not the key computed from it
        var isPassword = setup.WifiSecurity == PiWifiSecurity.Wpa3Only;
        line("if [ -f $CUSTOM ]; then");
        line($"   $CUSTOM set_wlan{(setup.WifiHidden ? " -h" : "")}{(isPassword ? " -p" : "")} {Quote(setup.WifiName)} {Quote(setup.WifiKey)} {Quote(setup.WifiCountry)}");
        if (isPassword)
        {
            line("   sed -i 's/^key-mgmt=wpa-psk$/key-mgmt=sae/' /etc/NetworkManager/system-connections/preconfigured.nmconnection");
        }

        line("else");
        line("   cat >/etc/wpa_supplicant/wpa_supplicant.conf <<'THIXFLASH_WLAN'");
        line($"country={setup.WifiCountry}\nctrl_interface=DIR=/var/run/wpa_supplicant GROUP=netdev\nap_scan=1\nupdate_config=1\nnetwork={{");
        if (setup.WifiHidden)
        {
            line("\tscan_ssid=1");
        }

        // the name as hex digits: no character of it can end the value
        line($"\tssid={Convert.ToHexStringLower(Encoding.UTF8.GetBytes(setup.WifiName))}");
        line(setup.WifiSecurity switch
        {
            PiWifiSecurity.Open => "\tkey_mgmt=NONE",
            PiWifiSecurity.Wpa3Only => $"\tkey_mgmt=SAE\n\tsae_password=\"{setup.WifiKey}\"\n\tieee80211w=2",
            _ => $"\tkey_mgmt=WPA-PSK\n\tpsk={setup.WifiKey}",
        });
        line("}\nTHIXFLASH_WLAN");
        line("   chmod 600 /etc/wpa_supplicant/wpa_supplicant.conf");
        line("   rfkill unblock wifi");
        line("   for filename in /var/lib/systemd/rfkill/*:wlan; do");
        line("      echo 0 >\"$filename\"");
        line("   done");
        line("fi");
        line("");
    }

    internal static string UserData(RaspberryPiJobSetup setup)
    {
        var yaml = new StringBuilder();
        void Line(string text) => yaml.Append(text).Append('\n');

        var isPiOs = setup.Format == PiSetupFormat.CloudInitPi;
        Line("#cloud-config");
        Line("# Written by ThixFlash: the setup of this card at the first start.");
        Line("manage_resolv_conf: false");
        if (setup.HostName.Length > 0)
        {
            Line($"hostname: {Yaml(setup.HostName)}");
            Line("manage_etc_hosts: true");
            if (!isPiOs)
            {
                // name.local: Raspberry Pi OS brings avahi along; the clock of a Pi is wrong until the network is there
                Line("packages:\n  - avahi-daemon");
                Line("apt:\n  preserve_sources_list: true\n  conf: |\n    Acquire {\n      Check-Date \"false\";\n    };");
            }
        }

        if (setup.TimeZone.Length > 0)
        {
            Line($"timezone: {Yaml(setup.TimeZone)}");
        }

        if (setup.KeyboardLayout.Length > 0)
        {
            Line($"keyboard:\n  model: pc105\n  layout: {Yaml(setup.KeyboardLayout)}");
        }

        if (setup.UserName.Length > 0)
        {
            // "user", not "users": the first user of the system gets this name and keeps its groups (sudo, gpio, video …)
            Line($"user:\n  name: {Yaml(setup.UserName)}\n  shell: /bin/bash");
            if (setup.PasswordHash.Length > 0)
            {
                Line($"  lock_passwd: false\n  passwd: {Yaml(setup.PasswordHash)}");
            }

            var keys = setup.EnableSsh ? Keys(setup) : [];
            if (keys.Count > 0)
            {
                Line("  ssh_authorized_keys:");
                foreach (var key in keys)
                {
                    Line($"    - {Yaml(key)}");
                }
            }

            // null, not left out: the first user of the system would otherwise bring its sudo without a password along
            Line(setup.PasswordlessSudo ? "  sudo: ALL=(ALL) NOPASSWD:ALL" : "  sudo: null");
        }

        if (setup.EnableSsh)
        {
            Line($"ssh_pwauth: {(setup.SshKeysOnly ? "false" : "true")}");
        }

        if (isPiOs)
        {
            AddInterfaces(Line, setup);
        }

        var commands = new List<string>();
        if (setup.EnableSsh)
        {
            // cloud-init sets SSH up but does not start it, and Raspberry Pi OS ships it turned off
            commands.Add("systemctl enable --now ssh");
        }

        if (setup.PasswordlessSudo && setup.UserName.Length > 0)
        {
            commands.Add(SudoersCommand(setup.UserName));
        }

        if (isPiOs && setup.ConnectToken.Length > 0 && setup.UserName.Length > 0)
        {
            commands.Add(ConnectCommands(setup.UserName, setup.ConnectToken));
        }

        if (commands.Count > 0)
        {
            Line("runcmd:");
            foreach (var command in commands)
            {
                Line($"  - [ sh, -c, {Yaml(command)} ]");
            }
        }

        return yaml.ToString();
    }

    private static void AddInterfaces(Action<string> line, RaspberryPiJobSetup setup)
    {
        var interfaces = new List<string>();
        if (setup.EnableI2c)
        {
            interfaces.Add("    i2c: true");
        }

        if (setup.EnableSpi)
        {
            interfaces.Add("    spi: true");
        }

        if (setup.EnableOneWire)
        {
            interfaces.Add("    onewire: true");
        }

        if (setup.Serial != PiSerial.Unchanged)
        {
            interfaces.Add($"    serial:\n      console: {(setup.Serial == PiSerial.Hardware ? "false" : "true")}\n      hardware: {(setup.Serial == PiSerial.Console ? "false" : "true")}");
        }

        if (interfaces.Count == 0 && !setup.EnableUsbGadget)
        {
            return;
        }

        line("rpi:");
        if (setup.EnableUsbGadget)
        {
            line("  enable_usb_gadget: true");
        }

        if (interfaces.Count > 0)
        {
            line("  interfaces:");
            interfaces.ForEach(line);
        }
    }

    internal static string NetworkConfig(RaspberryPiJobSetup setup)
    {
        var yaml = new StringBuilder();

        // eth0 too: this file replaces the one of the system, the cable must go on working. No renderer: Raspberry Pi OS has NetworkManager, Ubuntu networkd
        yaml.Append("network:\n  version: 2\n  ethernets:\n    eth0:\n      dhcp4: true\n      dhcp6: true\n      optional: true\n");
        yaml.Append("  wifis:\n    wlan0:\n      dhcp4: true\n      optional: true\n");
        if (setup.WifiCountry.Length > 0)
        {
            yaml.Append($"      regulatory-domain: {Yaml(setup.WifiCountry)}\n");
        }

        yaml.Append($"      access-points:\n        {Yaml(setup.WifiName)}:\n");
        if (setup.WifiHidden)
        {
            yaml.Append("          hidden: true\n");
        }

        yaml.Append(setup.WifiSecurity switch
        {
            PiWifiSecurity.Open => "          auth:\n            key-management: none\n",
            PiWifiSecurity.Wpa3Only => $"          auth:\n            key-management: sae\n            password: {Yaml(setup.WifiKey)}\n",
            _ => $"          password: {Yaml(setup.WifiKey)}\n",
        });
        return yaml.ToString();
    }

    private static string SudoersCommand(string user)
    {
        var file = Quote($"/etc/sudoers.d/010_{user}-nopasswd");
        return $"echo {Quote(user + " ALL=(ALL) NOPASSWD:ALL")} >{file} && chmod 0440 {file}";
    }

    /// <summary>Raspberry Pi Connect: the key into the home of the user, its services on for that user, also without anybody signed in.</summary>
    private static string ConnectCommands(string user, string token) => string.Join('\n',
    [
        $"U={Quote(user)}",
        "H=$(getent passwd \"$U\" | cut -d: -f6)",
        "C=\"$H/.config/com.raspberrypi.connect\"",
        "S=\"$H/.config/systemd/user\"",
        "install -o \"$U\" -g \"$U\" -m 700 -d \"$H/.config\" \"$C\" \"$H/.config/systemd\" \"$S\" \"$S/default.target.wants\" \"$S/rpi-connect.service.wants\"",
        $"printf '%s\\n' {Quote(token)} >\"$C/auth.key\"",
        "chown \"$U:$U\" \"$C/auth.key\"",
        "chmod 600 \"$C/auth.key\"",
        "ln -sf /usr/lib/systemd/user/rpi-connect.service \"$S/default.target.wants/\"",
        "ln -sf /usr/lib/systemd/user/rpi-connect-signin.path /usr/lib/systemd/user/rpi-connect-wayvnc.service \"$S/rpi-connect.service.wants/\"",
        "chown -hR \"$U:$U\" \"$S\"",
        "loginctl enable-linger \"$U\"",
        "sleep 2",
        "systemctl --quiet --user --machine=\"$U@.host\" daemon-reload",
        "systemctl --quiet --user --machine=\"$U@.host\" start rpi-connect.service rpi-connect-signin.path rpi-connect-wayvnc.service",
        "true",
    ]);

    private static List<string> Keys(RaspberryPiJobSetup setup) =>
        [.. setup.SshPublicKeys.Replace("\r", "", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>A value for the shell in single quotes ('it'"'"'s').</summary>
    internal static string Quote(string value) => "'" + value.Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'";

    /// <summary>A value for YAML in double quotes.</summary>
    internal static string Yaml(string value) => "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal) + "\"";
}
