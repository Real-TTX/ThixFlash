namespace ThixFlash.Core.Business;

/// <summary>
/// "Images herunterladen" without network, for the snapshots and the tests: short excerpts of what the sources answer (the meta-release of
/// Ubuntu and its checksums, the checksums of Debian and Linux Mint with the listing of the mirror, releases.json of Fedora, the list of the
/// Raspberry Pi Imager). Every other address is unreachable.
/// </summary>
internal static class SampleCatalog
{
    public static string Fetch(string url) => url switch
    {
        LinuxCatalog.UbuntuReleasesUrl => UbuntuReleases,
        LinuxCatalog.UbuntuImagesUrl + "resolute/SHA256SUMS" => UbuntuResoluteSums,
        LinuxCatalog.UbuntuImagesUrl + "noble/SHA256SUMS" => UbuntuNobleSums,
        LinuxCatalog.DebianUrl + "current/amd64/iso-cd/SHA256SUMS" => DebianAmd64Sums,
        LinuxCatalog.DebianUrl + "current/arm64/iso-cd/SHA256SUMS" => DebianArm64Sums,
        LinuxCatalog.DebianUrl + "current-live/amd64/iso-hybrid/SHA256SUMS" => DebianLiveSums,
        LinuxCatalog.FedoraReleasesUrl => FedoraReleases,
        LinuxCatalog.LinuxMintUrl => LinuxMintListing,
        LinuxCatalog.LinuxMintUrl + "22.3/sha256sum.txt" => LinuxMintSums,
        CatalogService.CatalogUrl => RaspberryPi,
        _ => throw new HttpRequestException($"{url} is not part of the sample catalog."),
    };

    public const string UbuntuReleases = """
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
        """;

    public const string UbuntuResoluteSums = """
        487f87faaf547ea30e0aba4d5b53346292571256b25333a978db1692bcee9dd2 *ubuntu-26.04-desktop-amd64.iso
        dec49008a71f6098d0bcfc822021f4d042d5f2db279e4d75bdd981304f1ca5d9 *ubuntu-26.04-live-server-amd64.iso
        96c7f5fb28a7fe28245331f9bfbe4375f18dd29a4850116ad3c4f60f6700c55c *ubuntu-26.04-wsl-amd64.wsl
        601e30fbf5d97759367c632e2c33630665039b7e2158fd068403da3ccf1bda1f *ubuntu-26.04.1-desktop-amd64.iso
        cc8a95cde20f6ced61a322420de00f10cc3c90ced545daa46cb9c1a117f1d927 *ubuntu-26.04.1-live-server-amd64.iso
        48d56724b5c8e60f24893e83e73bbb58c60b3ca22fba3da977075420acd54104 *ubuntu-26.04.1-wsl-amd64.wsl
        """;

    public const string UbuntuNobleSums = """
        d7fe3d6a0419667d2f8eff12796996328daa2d4f90cd9f87aa9371b362f987bf *ubuntu-24.04.2-desktop-amd64.iso
        d6dab0c3a657988501b4bd76f1297c053df710e06e0c3aece60dead24f270b4d *ubuntu-24.04.2-live-server-amd64.iso
        faabcf33ae53976d2b8207a001ff32f4e5daae013505ac7188c9ea63988f8328 *ubuntu-24.04.3-desktop-amd64.iso
        c3514bf0056180d09376462a7a1b4f213c1d6e8ea67fae5c25099c6fd3d8274b *ubuntu-24.04.3-live-server-amd64.iso
        """;

    public const string DebianAmd64Sums = """
        3770c7a54890f7574a68a8b402e553806a81d6bccfb379554caad3a9a857931e  debian-13.8.0-amd64-netinst.iso
        b8b776f7bf1445b87c349556b2a98993a6cc69ecf8f14ec7ec8f6b775150c27c  debian-edu-13.8.0-amd64-netinst.iso
        b573e209d707a82c19124a16832dd839d478160ce5fdfe0ca0fe1986ea154c03  debian-mac-13.8.0-amd64-netinst.iso
        """;

    public const string DebianArm64Sums = """
        5d2b0c1f1c7ff09c0a3f5a1e64e5fd0d4a7f7a3e1e7a5c63d8a1b2c3d4e5f6a7  debian-13.8.0-arm64-netinst.iso
        """;

    public const string DebianLiveSums = """
        eea22158e45dd7e0fba13bca5ebbcedd0014086464c1e3ae602ec73ae2932be7  debian-live-13.8.0-amd64-cinnamon.iso
        c0337c5df132b9254f26de55bc972cbe11cec4653d287280292ffa69a115a7d7  debian-live-13.8.0-amd64-cinnamon.iso.contents
        ee004e79f3fc20c37a57f397a713b7246399356e79a41c682d76448d64c4974a  debian-live-13.8.0-amd64-cinnamon.iso.log
        adefd946e8300bc99453a4d6e627f7fa0ecec9f4a143587f60a0d2c494dd79ec  debian-live-13.8.0-amd64-debian-junior.iso
        2135003cc5d324312720ab26161c1546b5e0a1a382d5e1a18bf0092bdeb7ff9c  debian-live-13.8.0-amd64-gnome.iso
        c0337c5df132b9254f26de55bc972cbe11cec4653d287280292ffa69a115a7d7  debian-live-13.8.0-amd64-gnome.iso.contents
        7a4e3a1f1d3e1c0b9f8e7d6c5b4a39281706f5e4d3c2b1a0f9e8d7c6b5a49382  debian-live-13.8.0-amd64-kde.iso
        1f2e3d4c5b6a79880716253443526170f1e2d3c4b5a69788796a5b4c3d2e1f00  debian-live-13.8.0-amd64-lxqt.iso
        9e8d7c6b5a4f3e2d1c0b9a8f7e6d5c4b3a2f1e0d9c8b7a6f5e4d3c2b1a0f9e8d  debian-live-13.8.0-amd64-xfce.iso
        """;

    public const string FedoraReleases = """
        [
          {"version":"45 Beta","arch":"x86_64","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/test/45_Beta/Workstation/x86_64/iso/Fedora-Workstation-Live-45_Beta-1.2.x86_64.iso","variant":"Workstation","subvariant":"Workstation","sha256":"0b5e2f1c3d4a59687a8b9c0d1e2f30415263748596a7b8c9d0e1f2a3b4c5d6e7","size":"2900000000"},
          {"version":"45","arch":"x86_64","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/45/Spins/x86_64/images/Fedora-Budgie-Atomic-x86_64-45.1.4.ociarchive","variant":"Budgie-Atomic","subvariant":"Budgie-Atomic","sha256":"d9d5685a40abe55c584d2dd8cfacb79289fd65967c2576772c4d743871a30b61","size":"2885980672"},
          {"version":"45","arch":"x86_64","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/45/Workstation/x86_64/iso/Fedora-Workstation-Live-45-1.4.x86_64.iso","variant":"Workstation","subvariant":"Workstation","sha256":"4c1f6e3d2b0a99887766554433221100ffeeddccbbaa99887766554433221100","size":"2925092864"},
          {"version":"45","arch":"aarch64","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/45/Workstation/aarch64/iso/Fedora-Workstation-Live-45-1.4.aarch64.iso","variant":"Workstation","subvariant":"Workstation","sha256":"5d2f7e4c3b1a00998877665544332211ffeeddccbbaa99887766554433221101","size":"2987100160"},
          {"version":"45","arch":"x86_64","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/45/KDE/x86_64/iso/Fedora-KDE-Desktop-Live-45-1.4.x86_64.iso","variant":"KDE","subvariant":"KDE","sha256":"6e3f8a5d4c2b11009988776655443322ffeeddccbbaa99887766554433221102","size":"3543603200"},
          {"version":"45","arch":"aarch64","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/45/KDE/aarch64/iso/Fedora-KDE-Desktop-Live-45-1.4.aarch64.iso","variant":"KDE","subvariant":"KDE","sha256":"7f4a9b6e5d3c22110099887766554433ffeeddccbbaa99887766554433221103","size":"3539886080"},
          {"version":"45","arch":"x86_64","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/45/Server/x86_64/iso/Fedora-Server-netinst-x86_64-45-1.4.iso","variant":"Server","subvariant":"Server","sha256":"8a5b0c7f6e4d33221100998877665544ffeeddccbbaa99887766554433221104","size":"1272281088"},
          {"version":"45","arch":"x86_64","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/45/Server/x86_64/iso/Fedora-Server-dvd-x86_64-45-1.4.iso","variant":"Server","subvariant":"Server","sha256":"9b6c1d8a7f5e44332211009988776655ffeeddccbbaa99887766554433221105","size":"4100390912"},
          {"version":"45","arch":"aarch64","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/45/Server/aarch64/iso/Fedora-Server-dvd-aarch64-45-1.4.iso","variant":"Server","subvariant":"Server","sha256":"ac7d2e9b8a6f55443322110099887766ffeeddccbbaa99887766554433221106","size":"4145348608"},
          {"version":"45","arch":"ppc64le","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/45/Server/ppc64le/iso/Fedora-Server-dvd-ppc64le-45-1.4.iso","variant":"Server","subvariant":"Server","sha256":"bd8e3f0c9b7a66554433221100998877ffeeddccbbaa99887766554433221107","size":"3321692160"},
          {"version":"44","arch":"x86_64","link":"https://download.fedoraproject.org/pub/fedora/linux/releases/44/Workstation/x86_64/iso/Fedora-Workstation-Live-44-1.7.x86_64.iso","variant":"Workstation","subvariant":"Workstation","sha256":"ce9f4a1d0c8b77665544332211009988ffeeddccbbaa99887766554433221108","size":"2850000000"}
        ]
        """;

    public const string LinuxMintListing = """
        <html><head><title>Index of /linuxmint/stable/</title></head><body><h1>Index of /linuxmint/stable/</h1><hr><pre><a href="../">../</a>
        <a href="21.3/">21.3/</a>                                              10-Jan-2024 13:20       -
        <a href="22/">22/</a>                                                  23-Jul-2024 12:42       -
        <a href="22.1/">22.1/</a>                                              13-Jan-2025 15:10       -
        <a href="22.2/">22.2/</a>                                              04-Sep-2025 09:31       -
        <a href="22.3/">22.3/</a>                                              08-Jan-2026 11:02       -
        </pre><hr></body></html>
        """;

    public const string LinuxMintSums = """
        a081ab202cfda17f6924128dbd2de8b63518ac0531bcfe3f1a1b88097c459bd4 *linuxmint-22.3-cinnamon-64bit.iso
        1d0c2b3a4f5e6d7c8b9a0f1e2d3c4b5a6f7e8d9c0b1a2f3e4d5c6b7a8f9e0d1c *linuxmint-22.3-cinnamon-64bit-edge.iso
        7609294da613b75eea89bb918292125e9f06418a368136fb190466e15bf8c373 *linuxmint-22.3-mate-64bit.iso
        45a835b5dddaf40e84d776549e0b19b3fbd49673b6cc6434ebddbfcd217df776 *linuxmint-22.3-xfce-64bit.iso
        """;

    public const string RaspberryPi = """
        {"imager":{},"os_list":[
          {"name":"Raspberry Pi OS (64-bit)","description":"Eine Portierung von Debian Trixie mit dem Raspberry Pi Desktop (empfohlen)",
           "url":"https://downloads.raspberrypi.com/raspios_arm64/images/raspios_arm64-2026-10-21/2026-10-21-raspios-trixie-arm64.img.xz",
           "extract_size":6400000000,"extract_sha256":"1b0c3d2e5f4a7b6c9d8e1f0a3b2c5d4e7f6a9b8c1d0e3f2a5b4c7d6e9f8a1b0c","image_download_size":1310000000,
           "image_download_sha256":"2c1d4e3f6a5b8c7d0e9f2a1b4c3d6e5f8a7b0c9d2e1f4a3b6c5d8e7f0a9b2c1d","release_date":"2026-10-21","devices":["pi5-64bit","pi4-64bit"],"init_format":"cloudinit-rpi"},
          {"name":"Raspberry Pi OS (other)","description":"Andere Varianten von Raspberry Pi OS: Lite, 32-bit, Legacy","subitems_url":"https://downloads.raspberrypi.com/os_list_other.json"},
          {"name":"Other general-purpose OS","description":"Ubuntu, Fedora und weitere Systeme","subitems_url":"https://downloads.raspberrypi.com/os_list_general.json"},
          {"name":"Erase","url":"internal://format"}
        ]}
        """;
}
