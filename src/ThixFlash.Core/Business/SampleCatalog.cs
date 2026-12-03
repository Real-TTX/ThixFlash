using System.Security.Cryptography;
using System.Text;

namespace ThixFlash.Core.Business;

/// <summary>
/// "Images herunterladen" without network, for the snapshots, the self test and the tests: the catalog of the repository (the built-in one) and
/// short excerpts of what the sources answer – of every kind: the meta-release of Ubuntu and its checksums, Linux Mint's mirror and checksums,
/// Proxmox' SHA256SUMS, the listing of TrueNAS with a .sha256, OPNsense's checksums in BSD style, the GitHub releases of ShredOS, releases.json
/// of Fedora, Tails' latest.json, the list of the Raspberry Pi Imager. Every other address is unreachable.
/// </summary>
internal static class SampleCatalog
{
    public static string Fetch(string url)
    {
        if (url.StartsWith("https://raw.githubusercontent.com/Real-TTX/ThixFlash/", StringComparison.Ordinal) && url.EndsWith("/catalog/images.json", StringComparison.Ordinal))
        {
            return CatalogFile.Embedded();
        }

        return Texts.TryGetValue(url, out var text) ? text : throw new HttpRequestException($"{url} is not part of the sample catalog.");
    }

    /// <summary>A SHA-256 that looks like one (the same for the same number).</summary>
    public static string Sha(int number) => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes($"thixflash-sample-{number}")));

    public static readonly IReadOnlyDictionary<string, string> Texts = new Dictionary<string, string>
    {
        ["https://changelogs.ubuntu.com/meta-release"] = """
            Dist: jammy
            Name: Jammy Jellyfish
            Version: 22.04.5 LTS
            Date: Thu, 21 April 2022 22:04:00 UTC
            Supported: 1
            Description: This is the 22.04.5 LTS release

            Dist: noble
            Name: Noble Numbat
            Version: 24.04.3 LTS
            Date: Thu, 25 April 2024 15:26:00 UTC
            Supported: 1
            Description: This is the 24.04.3 LTS release

            Dist: questing
            Name: Questing Quokka
            Version: 25.10
            Date: Thu, 09 October 2025 00:25:10 UTC
            Supported: 0
            Description: This is the 25.10 release

            Dist: resolute
            Name: Resolute Raccoon
            Version: 26.04.1 LTS
            Date: Thu, 23 April 2026 00:26:04 UTC
            Supported: 1
            Description: This is the 26.04.1 LTS release
            """,
        ["https://releases.ubuntu.com/resolute/SHA256SUMS"] = $"""
            {Sha(1)} *ubuntu-26.04-desktop-amd64.iso
            {Sha(2)} *ubuntu-26.04-live-server-amd64.iso
            {Sha(3)} *ubuntu-26.04-wsl-amd64.wsl
            {Sha(4)} *ubuntu-26.04.1-desktop-amd64.iso
            {Sha(5)} *ubuntu-26.04.1-live-server-amd64.iso
            """,
        ["https://releases.ubuntu.com/noble/SHA256SUMS"] = $"""
            {Sha(6)} *ubuntu-24.04.2-desktop-amd64.iso
            {Sha(7)} *ubuntu-24.04.3-desktop-amd64.iso
            {Sha(8)} *ubuntu-24.04.3-live-server-amd64.iso
            """,
        ["https://mirrors.edge.kernel.org/linuxmint/stable/"] = """
            <html><head><title>Index of /linuxmint/stable/</title></head><body><pre><a href="../">../</a>
            <a href="21.3/">21.3/</a>                                              10-Jan-2024 13:20       -
            <a href="22/">22/</a>                                                  23-Jul-2024 12:42       -
            <a href="22.2/">22.2/</a>                                              04-Sep-2025 09:31       -
            <a href="22.3/">22.3/</a>                                              08-Jan-2026 11:02       -
            </pre></body></html>
            """,
        ["https://mirrors.edge.kernel.org/linuxmint/stable/22.3/sha256sum.txt"] = $"""
            {Sha(10)} *linuxmint-22.3-cinnamon-64bit.iso
            {Sha(11)} *linuxmint-22.3-cinnamon-64bit-edge.iso
            {Sha(12)} *linuxmint-22.3-mate-64bit.iso
            {Sha(13)} *linuxmint-22.3-xfce-64bit.iso
            """,
        ["https://mirrors.edge.kernel.org/linuxmint/stable/22.2/sha256sum.txt"] = $"""
            {Sha(14)} *linuxmint-22.2-cinnamon-64bit.iso
            {Sha(15)} *linuxmint-22.2-mate-64bit.iso
            {Sha(16)} *linuxmint-22.2-xfce-64bit.iso
            """,
        ["https://enterprise.proxmox.com/iso/SHA256SUMS"] = $"""
            {Sha(20)}  proxmox-backup-server_4.1-1.iso
            {Sha(21)}  proxmox-backup-server_4.0-1.iso
            {Sha(22)}  proxmox-mail-gateway_9.0-1.iso
            {Sha(23)}  proxmox-ve_9.1-1.iso
            {Sha(24)}  proxmox-ve_9.2-1-arm64.iso
            {Sha(25)}  proxmox-ve_9.2-1.iso
            {Sha(26)}  proxmox-ve_9.3-1-arm64.iso
            {Sha(27)}  proxmox-ve_9.3-1.iso
            {Sha(28)}  proxmox-ve_8.4-1.iso
            """,
        ["https://download.sys.truenas.net/"] = """
            <html><body><ul>
            <li><a href="TrueNAS-26-BETA/26.0.0-BETA.1/TrueNAS-26.0.0-BETA.1.iso">TrueNAS-26.0.0-BETA.1.iso</a></li>
            <li><a href="TrueNAS-SCALE-Goldeye/25.10.7/TrueNAS-SCALE-25.10.7.iso">TrueNAS-SCALE-25.10.7.iso</a></li>
            <li><a href="TrueNAS-SCALE-Goldeye/25.10.8/TrueNAS-SCALE-25.10.8.iso">TrueNAS-SCALE-25.10.8.iso</a></li>
            <li><a href="TrueNAS-SCALE-Goldeye/25.10.8/TrueNAS-SCALE-25.10.8.iso.sha256">TrueNAS-SCALE-25.10.8.iso.sha256</a></li>
            <li><a href="TrueNAS-SCALE-Fangtooth/25.04.2.6/TrueNAS-SCALE-25.04.2.6.iso">TrueNAS-SCALE-25.04.2.6.iso</a></li>
            <li><a href="TrueNAS-SCALE-Fangtooth/25.04.1/TrueNAS-SCALE-25.04.1.iso">TrueNAS-SCALE-25.04.1.iso</a></li>
            <li><a href="TrueNAS-SCALE-ElectricEel/24.10.2.4/TrueNAS-SCALE-24.10.2.4.iso">TrueNAS-SCALE-24.10.2.4.iso</a></li>
            <li><a href="TrueNAS-SCALE-Dragonfish/24.04.2.5/TrueNAS-SCALE-24.04.2.5.iso">TrueNAS-SCALE-24.04.2.5.iso</a></li>
            </ul></body></html>
            """,
        ["https://download.sys.truenas.net/TrueNAS-SCALE-Goldeye/25.10.8/TrueNAS-SCALE-25.10.8.iso.sha256"] = Sha(30),
        ["https://pkg.opnsense.org/releases/"] = """
            <html><body><pre><a href="../">../</a>
            <a href="25.7/">25.7/</a>
            <a href="26.1/">26.1/</a>
            <a href="26.7/">26.7/</a>
            </pre></body></html>
            """,
        // the folder of a release holds its newest point release (26.1 → 26.1.6) with its checksums
        ["https://pkg.opnsense.org/releases/26.7/"] = """
            <html><body><pre><a href="OPNsense-26.7-checksums-amd64.sha256">OPNsense-26.7-checksums-amd64.sha256</a>
            <a href="OPNsense-26.7-dvd-amd64.iso.bz2">OPNsense-26.7-dvd-amd64.iso.bz2</a>
            <a href="OPNsense-26.7-vga-amd64.img.bz2">OPNsense-26.7-vga-amd64.img.bz2</a>
            <a href="OPNsense-26.7-vga-amd64.img.sig">OPNsense-26.7-vga-amd64.img.sig</a>
            </pre></body></html>
            """,
        ["https://pkg.opnsense.org/releases/26.1/"] = """
            <html><body><pre><a href="OPNsense-26.1.6-checksums-amd64.sha256">OPNsense-26.1.6-checksums-amd64.sha256</a>
            <a href="OPNsense-26.1.6-vga-amd64.img.bz2">OPNsense-26.1.6-vga-amd64.img.bz2</a>
            </pre></body></html>
            """,
        ["https://pkg.opnsense.org/releases/26.7/OPNsense-26.7-checksums-amd64.sha256"] = $"""
            SHA256 (OPNsense-26.7-dvd-amd64.iso.bz2) = {Sha(40)}
            SHA256 (OPNsense-26.7-nano-amd64.img.bz2) = {Sha(41)}
            SHA256 (OPNsense-26.7-vga-amd64.img.bz2) = {Sha(42)}
            """,
        ["https://pkg.opnsense.org/releases/26.1/OPNsense-26.1.6-checksums-amd64.sha256"] = $"""
            SHA256 (OPNsense-26.1.6-vga-amd64.img.bz2) = {Sha(43)}
            """,
        ["https://api.github.com/repos/PartialVolume/shredos.x86_64/releases?per_page=20"] = $$"""
            [
              {"tag_name":"v2025.11_33_x86-64_0.44-rc1","draft":false,"prerelease":true,"assets":[
                {"name":"shredos-2025.11_33_x86-64_v0.44_20261120.img","size":372000000,"digest":"sha256:{{Sha(50)}}","browser_download_url":"https://github.com/PartialVolume/shredos.x86_64/releases/download/v2025.11_33_x86-64_0.44-rc1/shredos-2025.11_33_x86-64_v0.44_20261120.img"}]},
              {"tag_name":"v2025.11_32_x86-64_0.43.1","draft":false,"prerelease":false,"assets":[
                {"name":"shredos-2025.11_32_i686_v0.43.1_20261010_lite.img","size":117480704,"digest":"sha256:{{Sha(51)}}","browser_download_url":"https://github.com/PartialVolume/shredos.x86_64/releases/download/v2025.11_32_x86-64_0.43.1/shredos-2025.11_32_i686_v0.43.1_20261010_lite.img"},
                {"name":"shredos-2025.11_32_x86-64_v0.43.1_20261010.img","size":372612864,"digest":"sha256:{{Sha(52)}}","browser_download_url":"https://github.com/PartialVolume/shredos.x86_64/releases/download/v2025.11_32_x86-64_0.43.1/shredos-2025.11_32_x86-64_v0.43.1_20261010.img"},
                {"name":"shredos-2025.11_32_x86-64_v0.43.1_20261010.iso","size":358612992,"digest":"sha256:{{Sha(53)}}","browser_download_url":"https://github.com/PartialVolume/shredos.x86_64/releases/download/v2025.11_32_x86-64_0.43.1/shredos-2025.11_32_x86-64_v0.43.1_20261010.iso"}]},
              {"tag_name":"v2025.11_31_x86-64_0.42","draft":false,"prerelease":false,"assets":[
                {"name":"shredos-2025.11_31_x86-64_v0.42_20260716.img","size":374886144,"digest":"sha256:{{Sha(54)}}","browser_download_url":"https://github.com/PartialVolume/shredos.x86_64/releases/download/v2025.11_31_x86-64_0.42/shredos-2025.11_31_x86-64_v0.42_20260716.img"}]},
              {"tag_name":"v2025.11_30_x86-64_0.41","draft":false,"prerelease":false,"assets":[
                {"name":"shredos-2025.11_30_x86-64_v0.41_20260520.img","size":374902528,"digest":"sha256:{{Sha(55)}}","browser_download_url":"https://github.com/PartialVolume/shredos.x86_64/releases/download/v2025.11_30_x86-64_0.41/shredos-2025.11_30_x86-64_v0.41_20260520.img"}]}
            ]
            """,
        ["https://fedoraproject.org/releases.json"] = $$"""
            [
              {"version":"46 Beta","arch":"x86_64","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/test/46_Beta/Workstation/x86_64/iso/Fedora-Workstation-Live-46_Beta-1.2.x86_64.iso","variant":"Workstation","subvariant":"Workstation","sha256":"{{Sha(60)}}","size":"2900000000"},
              {"version":"45","arch":"x86_64","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/45/Workstation/x86_64/images/Fedora-Workstation-45-1.4.x86_64.raw.xz","variant":"Workstation","subvariant":"Workstation","sha256":"{{Sha(61)}}","size":"2700000000"},
              {"version":"45","arch":"x86_64","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/45/Workstation/x86_64/iso/Fedora-Workstation-Live-45-1.4.x86_64.iso","variant":"Workstation","subvariant":"Workstation","sha256":"{{Sha(62)}}","size":"2925092864"},
              {"version":"45","arch":"aarch64","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/45/Workstation/aarch64/iso/Fedora-Workstation-Live-45-1.4.aarch64.iso","variant":"Workstation","subvariant":"Workstation","sha256":"{{Sha(63)}}","size":"2987100160"},
              {"version":"45","arch":"x86_64","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/45/KDE/x86_64/iso/Fedora-KDE-Desktop-Live-45-1.4.x86_64.iso","variant":"KDE","subvariant":"KDE","sha256":"{{Sha(64)}}","size":"3543603200"},
              {"version":"45","arch":"x86_64","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/45/Server/x86_64/iso/Fedora-Server-dvd-x86_64-45-1.4.iso","variant":"Server","subvariant":"Server","sha256":"{{Sha(65)}}","size":4100390912},
              {"version":"44","arch":"x86_64","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/44/Workstation/x86_64/iso/Fedora-Workstation-Live-44-1.7.x86_64.iso","variant":"Workstation","subvariant":"Workstation","sha256":"{{Sha(66)}}","size":"2850000000"},
              {"version":"43","arch":"x86_64","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/43/Workstation/x86_64/iso/Fedora-Workstation-Live-43-1.6.x86_64.iso","variant":"Workstation","subvariant":"Workstation","sha256":"{{Sha(67)}}","size":"2800000000"}
            ]
            """,
        ["https://releases.unraid.net/usb-creator"] = $$"""
            {"imager":{"latest_version":"2.0.11.1-unraid.1"},"os_list":[
              {"name":"Unraid 7.4.1","url":"https://releases.unraid.net/dl/stable/7.4.1/{{Sha(80)}}/unRAIDServer-7.4.1-x86_64.zip?utm_source=usb_creator&utm_medium=app",
               "extract_size":1261151713,"image_download_size":1261159679,"release_date":"2026-11-20","init_format":"UNRAID","contains_multiple_files":true},
              {"name":"Unraid 7.4.0","url":"https://releases.unraid.net/dl/stable/7.4.0/{{Sha(81)}}/unRAIDServer-7.4.0-x86_64.zip?utm_source=usb_creator&utm_medium=app",
               "extract_size":1234462845,"image_download_size":1234470811,"release_date":"2026-11-09","init_format":"UNRAID","contains_multiple_files":true},
              {"name":"Unraid 7.3.6","url":"https://releases.unraid.net/dl/stable/7.3.6/{{Sha(82)}}/unRAIDServer-7.3.6-x86_64.zip?utm_source=usb_creator&utm_medium=app",
               "extract_size":1261102785,"image_download_size":1261110751,"release_date":"2026-11-20","init_format":"UNRAID","contains_multiple_files":true}
            ]}
            """,
        ["https://releases.unraid.net/os"] = $$"""
            {"version":"7.4.1","name":"Unraid 7.4.1","date":"2026-11-20","date0":"2026-11-09","sha256":"{{Sha(83)}}",
             "changelog":"https://releases.unraid.net/dl/changelog/github/unraid/docs/main/docs/unraid-os/release-notes/7.4.1.md","isEligible":true}
            """,
        ["https://tails.net/install/v2/Tails/amd64/stable/latest.json"] = $$"""
            {"build_target":"amd64","channel":"stable","installations":[{"installation-paths":[
              {"target-files":[{"sha256":"{{Sha(70)}}","size":1904214016,"url":"https://download.tails.net/tails/stable/tails-amd64-7.18/tails-amd64-7.18.img"}],"type":"img"},
              {"target-files":[{"sha256":"{{Sha(71)}}","size":1897000000,"url":"https://download.tails.net/tails/stable/tails-amd64-7.18/tails-amd64-7.18.iso"}],"type":"iso"}],
              "version":"7.18"}],"product-name":"Tails"}
            """,
        [CatalogService.CatalogUrl] = $$"""
            {"imager":{},"os_list":[
              {"name":"Raspberry Pi OS (64-bit)","description":"Eine Portierung von Debian Trixie mit dem Raspberry Pi Desktop (empfohlen)",
               "url":"https://downloads.raspberrypi.com/raspios_arm64/images/raspios_arm64-2026-10-21/2026-10-21-raspios-trixie-arm64.img.xz",
               "extract_size":6400000000,"extract_sha256":"{{Sha(80)}}","image_download_size":1310000000,
               "image_download_sha256":"{{Sha(81)}}","release_date":"2026-10-21","devices":["pi5-64bit","pi4-64bit"],"init_format":"cloudinit-rpi"},
              {"name":"Raspberry Pi OS (other)","description":"Andere Varianten von Raspberry Pi OS: Lite, 32-bit, Legacy","subitems_url":"https://downloads.raspberrypi.com/os_list_other.json"},
              {"name":"Other general-purpose OS","description":"Ubuntu, Fedora und weitere Systeme","subitems_url":"https://downloads.raspberrypi.com/os_list_general.json"},
              {"name":"Erase","url":"internal://format"}
            ]}
            """,
    };
}
