using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Imaging;

/// <summary>
/// An Unraid stick as Unraid's USB Creator makes it: the files of the release zip on FAT32 named UNRAID (Unraid finds its boot stick by that
/// name), the name of the server in config/ident.cfg and its address in config/network.cfg. UEFI starts it from EFI/boot (an older zip calls
/// the folder "EFI-": it becomes "EFI"). The BIOS boot sector is left to the person (make_bootable on the stick) – the creator does not install
/// it either, and ThixFlash runs no program out of a download.
/// </summary>
internal static partial class UnraidSetup
{
    /// <summary>The volume name Unraid looks for.</summary>
    public const string VolumeLabel = "UNRAID";

    /// <summary>A release zip of Unraid: the kernel and root at the top, with make_bootable or the syslinux configuration.</summary>
    public static bool IsUnraid(ZipArchive zip)
    {
        var names = zip.Entries.Select(entry => Clean(entry.FullName)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return names.Contains("bzimage") && names.Contains("bzroot")
               && (names.Contains("make_bootable.bat") || names.Contains("syslinux/syslinux.cfg") || names.Contains("EFI/boot/syslinux.cfg") || names.Contains("EFI-/boot/syslinux.cfg"));
    }

    /// <summary>"7.4.1" from changes.txt ("# Version 7.4.1 2026-11-20"), else from the file name ("unRAIDServer-7.4.1-x86_64.zip"); empty: neither says.</summary>
    public static string VersionOf(ZipArchive zip, string fileName)
    {
        var changes = zip.Entries.FirstOrDefault(entry => string.Equals(Clean(entry.FullName), "changes.txt", StringComparison.OrdinalIgnoreCase));
        if (changes is not null && changes.Length < 1024 * 1024)
        {
            using var reader = new StreamReader(changes.Open(), Encoding.UTF8);
            for (var line = 0; line < 5 && reader.ReadLine() is { } text; line++)
            {
                if (ChangesVersion().Match(text) is { Success: true } match)
                {
                    return match.Groups[1].Value;
                }
            }
        }

        return FileVersion().Match(fileName) is { Success: true } named ? named.Groups[1].Value : "";
    }

    /// <summary>A path of the zip with "/" and without a leading one ("EFI/boot/bootx64.efi").</summary>
    public static string Clean(string entryName) => entryName.Replace('\\', '/').TrimStart('/');

    /// <summary>A path that stays inside the stick (no "..", no drive, no empty part).</summary>
    public static bool IsSafe(string path) =>
        path.Length > 0 && !path.Contains(':') && path.Split('/').All(part => part.Length > 0 && part != "." && part != "..");

    /// <summary>Where a file of the zip goes: "EFI-/…" becomes "EFI/…" (UEFI start on) when the zip has no EFI folder of its own.</summary>
    public static string TargetPath(string path, bool zipHasEfi) =>
        zipHasEfi ? path
        : string.Equals(path, "EFI-", StringComparison.OrdinalIgnoreCase) ? "EFI"
        : path.StartsWith("EFI-/", StringComparison.OrdinalIgnoreCase) ? "EFI/" + path[5..]
        : path;

    public static bool HasEfiFolder(ZipArchive zip) => zip.Entries.Any(entry => Clean(entry.FullName).StartsWith("EFI/", StringComparison.OrdinalIgnoreCase));

    /// <summary>The configuration file with the setup in it – or null when the file is not one the setup changes (or there is no setup).</summary>
    public static string? Patch(string path, string text, UnraidOptions? options)
    {
        if (options is null || options.IsEmpty)
        {
            return null;
        }

        if (string.Equals(path, "config/ident.cfg", StringComparison.OrdinalIgnoreCase) && options.ServerName.Trim().Length > 0)
        {
            return SetKey(text, "NAME", options.ServerName.Trim());
        }

        if (string.Equals(path, "config/network.cfg", StringComparison.OrdinalIgnoreCase) && options.UseStaticAddress)
        {
            var result = SetKey(text, "USE_DHCP", "no");
            result = SetKey(result, "IPADDR", options.IpAddress.Trim());
            result = SetKey(result, "NETMASK", options.Netmask.Trim());
            result = SetKey(result, "GATEWAY", options.Gateway.Trim());
            return SetKey(result, "DNS_SERVER1", options.DnsServer.Trim());
        }

        return null;
    }

    /// <summary>KEY="value" in an Unraid cfg file: an existing line is replaced in place, else it is added (with the line end the file uses).</summary>
    public static string SetKey(string text, string key, string value)
    {
        var line = $"{key}=\"{value.Replace("\"", "", StringComparison.Ordinal)}\"";
        var existing = new Regex($"^{Regex.Escape(key)}=.*?(?=\r?$)", RegexOptions.Multiline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        if (existing.IsMatch(text))
        {
            return existing.Replace(text, line.Replace("$", "$$", StringComparison.Ordinal), 1);
        }

        var end = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var separator = text.Length > 0 && !text.EndsWith('\n') ? end : "";
        return text + separator + line + end;
    }

    /// <summary>
    /// The release checks itself: "bzimage.sha256" holds the SHA-256 of "bzimage" (also bzroot, bzmodules, bzfirmware, memtest). Returns the
    /// first file whose copy differs from its checksum (null: all right). <paramref name="hashes"/> are those of the copied files by their path.
    /// </summary>
    public static string? FirstBroken(IEnumerable<(string Path, string Text)> checksumFiles, IReadOnlyDictionary<string, string> hashes)
    {
        foreach (var (path, text) in checksumFiles)
        {
            var file = path[..^".sha256".Length];
            if (!hashes.TryGetValue(file, out var actual) || Sha256Token().Match(text) is not { Success: true } expected)
            {
                continue;
            }

            if (!string.Equals(expected.Value, actual, StringComparison.OrdinalIgnoreCase))
            {
                return file;
            }
        }

        return null;
    }

    /// <summary>
    /// The name of an Unraid server: letters, digits, "-" and "." – at most 15 characters (a NetBIOS name), not starting or ending with "-" or ".".
    /// </summary>
    public static bool IsServerName(string name) => ServerName().IsMatch(name);

    /// <summary>An IPv4 address written in full ("192.168.1.10").</summary>
    public static bool IsIpv4(string text) =>
        IPAddress.TryParse(text.Trim(), out var address) && address.AddressFamily == AddressFamily.InterNetwork && text.Trim().Split('.').Length == 4;

    /// <summary>A netmask: ones, then zeros ("255.255.255.0"), not 0.0.0.0.</summary>
    public static bool IsNetmask(string text)
    {
        if (!IsIpv4(text))
        {
            return false;
        }

        var bytes = IPAddress.Parse(text.Trim()).GetAddressBytes();
        var bits = (uint)bytes[0] << 24 | (uint)bytes[1] << 16 | (uint)bytes[2] << 8 | bytes[3];
        return bits != 0 && (~bits & (~bits + 1)) == 0;
    }

    [GeneratedRegex(@"^#\s*Version\s+(\d+(?:\.\d+)+\S*)", RegexOptions.IgnoreCase)]
    private static partial Regex ChangesVersion();

    [GeneratedRegex(@"unRAIDServer-(\d+(?:\.\d+)+[^-_]*)", RegexOptions.IgnoreCase)]
    private static partial Regex FileVersion();

    [GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9.-]{0,13}[A-Za-z0-9])?$")]
    private static partial Regex ServerName();

    [GeneratedRegex(@"\b[0-9a-fA-F]{64}\b")]
    private static partial Regex Sha256Token();
}
