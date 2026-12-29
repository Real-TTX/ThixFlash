<p align="center"><img src="branding/png/thixflash-full.png" alt="ThixFlash" width="420"></p>

# ThixFlash

USB-Sticks und SD-Karten erstellen – so einfach wie Rufus, für Windows, macOS und Linux (C#, Avalonia mit MatDesktop). Eine Alternative zu Rufus,
balenaEtcher, Win32 Disk Imager und dem Raspberry Pi Imager:

- **Jedes Image** auf Stick, Karte oder externes Laufwerk: `.iso`, `.img`, `.raw` – auch gepackt als `.xz`, `.gz`, `.zip`, `.bz2`, `.zst` (wird beim Schreiben entpackt)
- **Windows-Installer** wie mit Rufus: FAT32-Stick für UEFI (eine `install.wim` über 4 GB wird geteilt), GPT oder MBR, auf Wunsch auch für alte BIOS-PCs
- **Windows-Optionen** wie bei Rufus: TPM-, Secure-Boot- und RAM-Prüfung entfernen, kein Microsoft-Konto erzwingen, lokales Konto anlegen, Region wie dieser Computer, Datenschutzfragen überspringen, keine automatische BitLocker-Verschlüsselung
- **Windows To Go** (unter Windows): Windows startet vom externen Laufwerk – ein tragbares, bootfähiges Windows auf einer USB-Festplatte oder -SSD
- **Linux-ISOs** Byte für Byte (der sichere Weg) oder im ISO-Modus als Dateien auf FAT32 – dann mit eigenen Dateien
- **Images herunterladen:** Windows 11 und 10 von der Seite von Microsoft, die neuesten Versionen von Ubuntu, Debian, Fedora, Linux Mint, Kali, Arch und Tails, Proxmox, TrueNAS, Unraid, OPNsense und Home Assistant, Werkzeuge wie ShredOS (Festplatten sicher löschen), GParted, Clonezilla und Memtest86+ – direkt von den Projekten, mit Prüfsumme, auch ältere Versionen zur Wahl; dazu die Systeme für den Raspberry Pi
- **Raspberry Pi:** Raspberry Pi OS und andere Systeme aus dem Katalog des Raspberry Pi Imagers herunterladen, mit **Einrichtung** beim ersten Start wie im Raspberry Pi Imager: Rechnername, Zeitzone, Tastatur, Benutzer und Passwort, SSH (auch nur mit Schlüssel), WLAN (WPA2/WPA3, offen, versteckt), Raspberry Pi Connect, I²C, SPI, 1-Wire, serielle Schnittstelle und USB-Gadget-Modus – per `firstrun.sh` (bis Bookworm) oder cloud-init (ab Trixie, Ubuntu Server); ThixFlash merkt sie sich für die nächste Karte
- **Unraid:** der Stick, von dem Unraid startet – wie mit Unraids USB Creator: FAT32 „UNRAID“, Servername und feste IP-Adresse vorher eintragen, Start per UEFI
- **Eigene Dateien „injizieren“:** Treiber, Skripte, Konfigurationen kommen nach dem Schreiben mit auf den Stick (bei Raspberry-Pi-Images in die Boot-Partition)
- **Profile:** ein Stick, wie du ihn immer machst – Image, Schreibweise, Optionen, Einrichtung und Dateien mit einem Klick
- **Sichern und Wiederherstellen** (Create Image / Restore): ein Stick oder eine Karte als `.img`, `.img.gz` oder `.zip` – nur bis zum Ende der letzten Partition, wenn gewünscht
- **Prüfen** nach dem Schreiben (alles wird zurückgelesen und verglichen) mit SHA-256; ein gefälschter oder defekter Stick fällt sofort auf
- **Laufwerke formatieren:** ein Linux-Stick wird wieder ein normaler Stick (FAT32 ohne 32-GB-Grenze, exFAT, NTFS unter Windows)

Mit der MatCloud sind deine Profile auf jedem PC und Mac gleich.

![Stick erstellen: Image, Laufwerk, Optionen](docs/images/main-write-windows-light.png)

## Screenshots

| Windows-Optionen | Raspberry Pi einrichten |
|---|---|
| ![TPM-Prüfung entfernen, lokales Konto, Region, Datenschutz, BitLocker](docs/images/main-write-windows-options-light.png) | ![Rechnername, Benutzer, SSH, WLAN, Zeitzone](docs/images/main-write-pi-dark.png) |

| Profile | Ein Profil |
|---|---|
| ![Die Profile mit Suche, Filter und Sortierung](docs/images/main-profiles-light.png) | ![Tabs Allgemein, Windows, Raspberry Pi, Eigene Dateien](docs/images/main-profile-light.png) |

| Sicherungen | Neue Sicherung |
|---|---|
| ![Die Sicherungen mit Wiederherstellen](docs/images/main-backups-light.png) | ![Laufwerk, Datei, Format, nur belegte Bereiche](docs/images/main-backup-light.png) |

| Laufwerke | Verlauf |
|---|---|
| ![Sticks und Karten mit Volumes und Anschluss](docs/images/main-drives-light.png) | ![Was geschrieben, gesichert und formatiert wurde](docs/images/main-history-dark.png) |

## Was ThixFlash kann

### Stick erstellen

Drei Schritte wie bei Rufus: **Image** (wählen, hineinziehen, zuletzt verwendet oder „Images herunterladen …“), **Laufwerk**, **Optionen** –
dann „Schreiben“. ThixFlash schaut in das Image und zeigt nur, was passt:

| Image | Schreibweise | Optionen |
|---|---|---|
| Windows-ISO | Dateien auf FAT32 (ISO-Modus), unter Windows auch Windows To Go | Windows-Optionen, Edition (To Go), GPT/MBR, BIOS, eigene Dateien |
| Linux-ISO (hybrid) | Byte für Byte (empfohlen) oder ISO-Modus | eigene Dateien im ISO-Modus |
| Linux-ISO (nicht hybrid) | ISO-Modus | eigene Dateien |
| Raspberry-Pi-Image | Byte für Byte | Raspberry-Pi-Einrichtung, eigene Dateien in die Boot-Partition |
| Unraid-Release (ZIP) | Dateien auf FAT32 „UNRAID“ (MBR) | Servername, feste IP-Adresse, eigene Dateien (z. B. der Lizenzschlüssel nach config) |
| anderes `.img` | Byte für Byte | eigene Dateien, wenn es eine FAT-Partition hat |

Den Stick baut ThixFlash selbst (Partitionstabelle und FAT32 mit [DiscUtils](https://github.com/LTRData/DiscUtils)) – ohne ihn erst einzuhängen,
auf Windows und macOS gleich und ohne die 32-GB-Grenze von Windows' Formatieren. Eine `install.wim` über 4 GB teilt unter Windows DISM, unter
macOS `wimlib` (`brew install wimlib`).

### Images herunterladen

„Images herunterladen …“ zeigt die Liste aus [`catalog/images.json`](catalog/images.json) – immer die **neuesten Versionen**, direkt von den
Projekten, mit Prüfsumme. Bei vielen Images stehen auch ältere Versionen zur Wahl („Neueste: 9.3-1“ ist vorausgewählt).

| Tab | Images |
|---|---|
| **Windows** | Windows 11 für PCs und für Arm, Windows 10 – auf der Seite von Microsoft im Browser (Microsoft gibt seine Download-Links nur dort heraus); ThixFlash nimmt das ISO, sobald der Browser es fertig im Download-Ordner gespeichert hat |
| **Linux** | Ubuntu Desktop und Server (die zwei neuesten gepflegten Versionen), Debian (Netinstall, Live mit GNOME, KDE Plasma, Xfce, Cinnamon), Fedora (Workstation, KDE Plasma, Server), Linux Mint, Kali Linux, Arch Linux, Tails |
| **Server & NAS** | Proxmox VE, Proxmox Backup Server, TrueNAS Community Edition, Unraid OS, OPNsense, Home Assistant OS |
| **Werkzeuge** | ShredOS (Festplatten sicher löschen), GParted Live, Clonezilla Live, Rescuezilla, SystemRescue, Memtest86+ |
| **Raspberry Pi** | der Katalog des Raspberry Pi Imagers, mit Einrichtung |

Im Katalog stehen keine Versionsnummern, sondern **wo** die Versionen stehen (Prüfsummen-Datei, Verzeichnisliste, GitHub-Release, JSON):
ThixFlash liest sie jedes Mal neu. Ein neues Image ist ein Eintrag in der Datei – ohne neues ThixFlash; wie, steht in
[catalog/README.md](catalog/README.md).

| Server & NAS | Werkzeuge |
|---|---|
| ![Proxmox VE mit seinen drei neuesten Versionen](docs/images/download-server-light.png) | ![ShredOS, GParted, Clonezilla, Rescuezilla, SystemRescue, Memtest86+](docs/images/download-tools-dark.png) |

### Sicher

- Die **Systemfestplatte und interne Festplatten** zeigt und beschreibt ThixFlash nie. Externe Festplatten erst, wenn du „Externe Festplatten anzeigen“ einschaltest.
- Vor dem Schreiben fragt ThixFlash nach – mit Name, Größe und Laufwerksbuchstaben des Ziels.
- ThixFlash selbst läuft ohne Administratorrechte. Zum Schreiben startet es einen Hilfsprozess mit Rechten (Windows: Rückfrage der Benutzerkontensteuerung, macOS: Passwortabfrage des Systems). Der prüft das Laufwerk vor dem Start noch einmal: steckt dort inzwischen etwas anderes, schreibt er nicht.
- Passwörter der Raspberry-Pi-Einrichtung landen nie auf der Karte: dort steht nur der Hash (SHA-512) und der WLAN-Schlüssel. Ausnahme: ein WLAN mit „Nur WPA3“ braucht das Passwort selbst.

## Installation

Fertige Builds liegen unter [Releases](https://github.com/Real-TTX/ThixFlash/releases):

- **Windows:** `ThixFlashSetup.exe` installiert ThixFlash ohne Administratorrechte für dein Benutzerkonto nach `%LocalAppData%\Programs\ThixFlash`. Die Exe ist zugleich ihr eigenes Setup: Starten installiert oder aktualisiert, „Installierte Apps“ deinstalliert.
- **macOS:** `ThixFlash-macOS-arm64.dmg` (Apple Silicon) oder `ThixFlash-macOS-x64.dmg` (Intel) öffnen und ThixFlash in „Programme“ ziehen.
- **Linux** (x64): `ThixFlash-linux-x64.tar.gz` entpacken und `./install.sh` starten – ohne Root-Rechte; `./install.sh --remove` entfernt es wieder.

Das Setup fragt nach einem Autostart bei der Anmeldung und nach „Anwendung ins Tray minimieren“ – beides ist zunächst aus, Einstellungen ›
Allgemein ändert es jederzeit. Ist „Anwendung ins Tray minimieren“ an, hat ThixFlash ein Symbol im Infobereich beziehungsweise in der Menüleiste:
von dort siehst du die eingesteckten Laufwerke und startest „Stick erstellen“ oder „Laufwerk sichern“. Das Fenster zu schließen versteckt es dann
nur – ein laufender Auftrag geht weiter, eine Mitteilung sagt, wenn er fertig ist –, der Autostart startet ThixFlash unsichtbar, und auf dem Mac
steht ThixFlash nur im Dock, solange sein Fenster offen ist. Ganz beenden geht über „Beenden“ im Symbol. Ist es aus, gibt es kein Symbol, und das
Fenster zu schließen beendet ThixFlash; läuft gerade ein Auftrag, fragt es vorher.

Tray-Standard (entschieden 13.12.2026): „Anwendung ins Tray minimieren“ aus, Autostart aus – ThixFlash ist ein gewöhnliches Programm.
Der Autostart-Standard gilt nur für Neuinstallationen; ein eingerichteter Autostart bleibt. Auf dem Mac noch ungetestet.

Ohne Fenster (für Skripte, Intune und Ähnliches):

| Befehl | Wirkung |
|---|---|
| `ThixFlashSetup.exe --quiet` | installiert mit den Standardoptionen |
| `ThixFlashSetup.exe --quiet --autostart=yes --minimize-to-tray=yes` | installiert mit Autostart; ThixFlash läuft nach dem Schließen im Infobereich weiter |
| `ThixFlashSetup.exe --update` | installiert oder aktualisiert still |
| `ThixFlash.exe --uninstall [--quiet]` | deinstalliert; deine Profile bleiben, wenn du nichts anderes wählst |

### Updates (OTA)

Jeder Kanal hat ein mitlaufendes Release: `release-channel` für den Branch `main` und `nightly-channel` für `dev`. Darin liegt
`thixflash-update.json` mit Version, Build-Nummer und SHA-256 jedes Pakets.

ThixFlash prüft kurz nach dem Start und danach alle 6 Stunden. Es lädt eine neue Version im Hintergrund und prüft die Prüfsumme.
Mit „Updates automatisch installieren“ (Full-Auto-Update, Standard) installiert ThixFlash ohne Rückfrage – aber nie während eines Auftrags und
nie, während du das Fenster benutzt. Unter Einstellungen › Updates geht es auch von Hand. Lokale Builds aktualisieren sich nie selbst.

Administratoren können per Richtlinie eingreifen. Unter Windows liegt sie in `HKLM\SOFTWARE\Policies\ThixFlash` (DWORD 1), unter macOS im
Konfigurationsprofil `info.schmoldt.thixflash`:

- `LockConfiguration` sperrt die Einstellungen.
- `DisableCloud` schaltet die Synchronisierung ab.
- `DisableUpdates` schaltet die Updates ab.
- `DisableWriting` verbietet Schreiben und Formatieren (Sichern bleibt).
- `DisableBackups` verbietet Sicherungen von Laufwerken.
- `DisableExternalDisks` erlaubt nur Sticks und Karten, keine externen Festplatten.
- `DisableDownloads` schaltet „Images herunterladen“ ab.

## Sync mit der MatCloud

Die MatCloud ist die selbst betriebene Cloud der Thix-Apps. ThixFlash nutzt ihre allgemeine Synchronisierung (App `flash`).

**Verbinden:** Einstellungen › Cloud – die Adresse eintragen und im Browser anmelden (ThixFlash zeigt einen Code, du bestätigst ihn auf der Seite
der Cloud) oder mit Benutzername und Passwort. Das Passwort wird nie gespeichert, nur ein Geräte-Token (DPAPI unter Windows, Schlüsselbund unter
macOS). Installiert MatLauncher ThixFlash, übernimmt ThixFlash dessen Anmeldung.

**Was abgeglichen wird:** die Profile mit ihren Optionen und kleinen eigenen Dateien (bis 256 KB je Datei). Die zuletzt gemachte Änderung gewinnt,
Gelöschtes verschwindet überall. **Passwörter der Raspberry-Pi-Einrichtung und Pfade dieses Computers** (die Image-Datei, große Dateien und Ordner)
bleiben auf dem Gerät; ein anderes Gerät sieht den Namen des Images und – wenn angegeben – wo es das Image gibt. Der Verlauf bleibt auf jedem Gerät.

## Aufbau

| Projekt | Inhalt |
|---|---|
| `src/ThixFlash.Core` | Modelle, Business-Layer (statische Klassen: `DriveService`, `ImageService`, `FlashService`, `ProfileService`, `HistoryService`, `CatalogService`, `AccessGuard`, `SyncService` …), die Engine (`FlashEngine`: DD, ISO-Modus, Sicherung, Formatieren, Windows To Go; Erkennung der Images, Raspberry-Pi-Einrichtung, autounattend.xml), der Hilfsprozess mit Rechten, Laufwerke unter Windows (DeviceIoControl) und macOS (diskutil), `FlashStore` mit SQLite |
| `src/ThixFlash.Core/MatCloud` | Kopie des Vertrags von MatCloud. Wird hier nie bearbeitet. |
| `src/ThixFlash` | Avalonia-App mit MatDesktop: Hauptfenster, Seiten, Tabellen, Formulare, Dialoge, Setup, Tray, Selbsttest, Snapshots |
| `src/ThixFlash/MatDesktop` | Kopie des Desktop-Toolkits aus MatDesign. Wird hier nie bearbeitet. |
| `tests/ThixFlash.Tests` | Engine und Business-Layer gegen Image-Dateien als Laufwerke, Oberfläche headless, Sync zweier Computer, Setup und Updates |
| `branding/`, `tools/` | Logo in allen Detailstufen und das Skript, das daraus PNG, ICO und ICNS macht |

## Bauen

```bash
dotnet build ThixFlash.slnx
dotnet test tests/ThixFlash.Tests
dotnet run --project src/ThixFlash
```

- Eine eigene Instanz mit eigenen Daten bekommst du mit `THIXFLASH_DATA_DIR=<ordner>`.
- Windows-Build wie in der CI: `dotnet publish src/ThixFlash -c Release -r win-x64 -o publish`. Danach prüft sich das Programm mit `publish\ThixFlash.exe --self-test bericht.txt` selbst.
- Die Bilder für README und Doku: `dotnet run --project src/ThixFlash -- --snapshot docs/images`.

## Versionierung

| Kanal | Branch | Format | Beispiel |
|---|---|---|---|
| Release | `main` | `<major>.<minor>.<build>-<builddate>` | `0.1.42-20261202` |
| Nightly | `dev` | `nightly-<build>-<builddate>` | `nightly-42-20261202` |
| Local | alles andere | `local-<builddate>` | `local-20261202` |

`major.minor` steht in `Directory.Build.props`. Die Build-Nummer ist die Laufnummer der GitHub-Action `desktop`. Der Update-Check vergleicht sie.

## Hinweise

- macOS: Das DMG ist nur ad-hoc signiert, denn es gibt kein Apple-Developer-Konto. Beim ersten Start mit Rechtsklick auf die App „Öffnen“ wählen.
- Windows: Setup und Exe sind nicht signiert. SmartScreen kann beim ersten Start nachfragen.
- Den BIOS-Bootsektor eines Windows-Sticks (MBR) schreibt ThixFlash nur unter Windows (mit `bootsect` aus dem ISO); per UEFI startet jeder Stick.
- Windows To Go braucht ein schnelles Laufwerk ab 32 GB und läuft nur unter Windows (DISM, bcdboot).
- Ein Unraid-Stick startet per UEFI. Für einen PC, der nur mit BIOS startet, danach `make_bootable` auf dem Stick als Administrator ausführen – ThixFlash führt keine Programme aus einem Download aus (Unraids USB Creator auch nicht).
- Linux-ISOs, die nicht hybrid sind und keinen UEFI-Start haben, starten im ISO-Modus nicht auf alten BIOS-PCs (ThixFlash installiert kein syslinux).
