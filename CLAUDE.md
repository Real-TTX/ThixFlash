# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.

## What ThixFlash is

**USB sticks and SD cards for Windows, macOS and Linux** – an alternative to Rufus, balenaEtcher, Win32 Disk Imager and the Raspberry Pi Imager, as simple
as Rufus (desktop app with a window and – with "Anwendung ins Tray minimieren", off by default – a tray / menu bar icon): any image onto a stick, card or external disk (`.iso`, `.img`, also packed as xz,
gz, zip, bzip2, zstd), **Windows installers** as FAT32 sticks with Rufus' **Windows options** (autounattend.xml: no TPM/Secure Boot/RAM check, no
Microsoft account, local account, regional settings, privacy, BitLocker, licence) and **Windows To Go** (Windows only), **Linux ISOs** byte for byte
or as files (Proxmox VE/Backup Server/Mail Gateway only byte for byte: their installer looks for the ISO on the whole drive – `ImageInfo.NeedsWholeIso`, found by `.cd-info` + `proxmox/`), **Raspberry Pi** systems from the catalog of the Raspberry Pi Imager with its first-boot **setup** (host name, time zone, keyboard, user + SHA-512 crypt
hash, sudo, SSH, Wi-Fi with its WPA key, Raspberry Pi Connect, I²C/SPI/1-Wire/serial, USB gadget; firstrun.sh or cloud-init by the image: `ImageInfo.PiSetup`), **Unraid** sticks as Unraid's USB
Creator makes them (the files of the release zip on FAT32 "UNRAID", MBR, server name and fixed address in config/; UEFI start – ThixFlash runs no
make_bootable and no program out of a download, the person runs make_bootable for a BIOS), **own files** injected after the
image, **profiles**, **backups** (Create Image) and **restoring**, the **check** after writing (SHA-256), **formatting**, a **history**, and
**"Images herunterladen"** from **`catalog/images.json`** (tabs Windows | Linux | Server & NAS | Werkzeuge | Raspberry Pi; the format in
catalog/README.md): the catalog names no versions, only WHERE they are (kinds `text` = regex over a checksum file or listing, optionally first
over the releases; `github`; `json`; `browser`; `raspberrypi` – text and json may read the checksum elsewhere, `checksum` + `checksumPattern`)
– the app reads the newest (and older, `versions: n`) every time, with their
SHA-256. The app reads the catalog of its branch on GitHub (release main, nightly dev), cached; the file is also built in (EmbeddedResource) for no
network, a broken or newer-format file; an unknown kind of source is left out. Windows 11/10 on Microsoft's page in the browser – ThixFlash takes
the ISO from the download folder.
**Windows ISOs are never fetched through Microsoft's private download API**: it only answers after imitating the browser fingerprint check
(ov-df.microsoft.com) – what Fido/Rufus do – and ThixFlash does not get around bot protection.
**MatCloud** (the cloud of all Thix apps, sibling repository `../MatCloud`, app id `flash`, the **general sync**, no module of its own)
keeps the profiles the same on every device. UI in **German and English** (MatDesign docs/LANGUAGES.md): the system decides, the setting Sprache/Language (Einstellungen › Allgemein) overrides it at the next start; code, comments and identifiers English.
The sign-in at MatCloud starts with `https://matcloud.info` (`SyncService.DefaultServerUrl`) while no cloud was used yet; the address used before stays, also after signing out.

Stack: **.NET 10**, C#. Desktop: **Avalonia 11.3** with **MatDesktop** (the desktop toolkit of MatDesign: Fluent in the colours of the tokens,
title bar, menu, tray, setup window), SQLite (Microsoft.Data.Sqlite), **LTRData.DiscUtils** (FAT, ISO 9660, UDF: reading ISOs, building FAT32
sticks without mounting, the boot partition of a Pi image), **SharpCompress** (xz, bzip2, zstd). The app follows MatDesign's rules
DESK, TRAY and SETUP. The scaffolding (setup, updates, autostart, tray, self test, snapshots, CI) comes from ThixDock / ThixScribe.

## Build / run / test

- `dotnet build ThixFlash.slnx` – expected: 0 warnings, 0 errors. On Windows the projects target `net10.0-windows10.0.19041.0`, elsewhere
  `net10.0` (`DesktopTargetFramework` in `Directory.Build.props`).
- `dotnet test tests/ThixFlash.Tests` – **never a real drive**: the drives are image files in the test's data folder (`TestData.AddDrive`,
  `DriveService.ListForTests`), every program answers "done" (`ProcessRunner.ForTests`), diskutil answers from the test (`MacDisks.DiskutilForTests`),
  the catalogs from the test (`CatalogService.FetchForTests` – `SampleCatalog.Fetch` has excerpts of every source –, `DownloadForTests`,
  `BrowserFoldersForTests`). `CoreTests` (images, raw write + check + Pi setup in both styles, Windows stick on GPT
  and MBR with long names, autounattend.xml and own files, backup in three formats + restore, format, FAT32 of 256 GB, the permission checks, the
  rules of the forms, the Unraid stick (UNRAID on MBR, setup in config/, EFI- → EFI, the release's own .sha256 files, a broken release refused)
  and its rules, profiles, the catalog (tabs, built-in copy, every kind of source, checksum files and checksumPattern, Windows + the browser's download folder, the checked download, the cache without
  network), SHA-512 crypt and WPA test vectors, WIM header, block cache, worker JSON, diskutil plists), `SyncTests`
  (two computers against `FakeCloud`: profiles shared, passwords/paths/history never), `UiTests` (the write page and its options, writing from the
  page, "Images herunterladen" and Windows from the browser, a profile from the page, every page light/dark with the keys, formatting, backup +
  restore, snapshot, word mark, version, tray, colours, the copies), `LanguageTests` (English: every page and form without a German word) and `PlatformTests` (setup, autostart, updates, the install options with `--minimize-to-tray`); `UiTests` also turns "Anwendung ins Tray minimieren" on and off (the tray icon, closing hides or ends). `THIXFLASH_SCREENSHOTS=<folder>` keeps the screenshots. Tests take about 2 minutes. `THIXFLASH_LIVE_CATALOG=1` lets `Live_every_product_of_the_catalog_finds_its_versions_at_its_source` read every source of catalog/images.json for real (no image downloaded) – run it after changing the catalog.
- **UI tests** (`[AvaloniaFact]`) run on the UI thread, so the app goes on only when the test lets it: through `Settle`, `WaitUntil` and `RunFor` of `UiLoop`
  (`using static ThixFlash.Tests.UiLoop;`), never through a pump of their own. `Dispatcher.RunJobs` looks at the timers only after a job it ran: in a window
  at rest no `DispatcherTimer` fired. `TestData` begins and ends every test: it waits until the app of the UI test before is gone, and closes the windows a
  test left (`UiTestApp`; `UiTestAppTests` holds both). Every step that runs tests has `timeout-minutes` and `--blame-hang-timeout` (`WorkflowTests`): a test
  that hangs is named and ends the job.
- **Snapshots:** `dotnet run --project src/ThixFlash -- --snapshot docs/images [--language en]` draws every window headless (light, dark, 1x, natural size) with
  `SampleData` (a Windows 11 ISO with install.wim and editions, a hybrid Ubuntu ISO, a packed Raspberry Pi OS image, an Unraid 7.4.1 zip – small
  but real files; drives
  SanDisk Ultra, Generic SD/MMC, Samsung T7; profiles; history) and pinned clock 30.11.2026 14:32, version 1.0.0, computer ANNA-PC: `setup-*`,
  `main-{write,write-windows,write-windows-options,write-pi,write-pi-options,write-unraid,backups,backup,profiles,profile,drives,format,history,settings,writing-settings,cloud,
  cloud-code,about,folded}`, `download-{windows,linux,server,tools,pi}` (the dialog from `SampleCatalog`, no network, with the versions of Ubuntu Desktop, Proxmox VE, ShredOS), `toast`, `tray-icon-{windows,macos}`. A new page: add it to `Snapshot.cs` (and `FileNames`) – and look at the pictures.
  (The exe is a WinExe: its output shows only when redirected to a file.)
- `ThixFlash.exe --self-test <report>` checks the published (trimmed) program: JSON, SQLite, images, the catalogs of "Images herunterladen" (SampleCatalog) with the dialog, the engine against image files (Pi image with
  setup, Windows stick, Unraid stick, backup, format), zstd, the token store, COM shortcut, the drives of the machine (only asking), every window. CI runs it.
- **The MatCloud contract** (`src/ThixFlash.Core/MatCloud/`) is a COPY: never edit it here. Change it in MatCloud and copy it again with
  `node ../MatCloud/tools/contract-copy.js src/ThixFlash.Core`; `UiTests.The_copy_of_the_MatCloud_contract_is_unchanged` holds it. ThixFlash was
  registered with contract 1.14.0 (MatCloud main and dev since 2.12.2026).
- **Texts: German and English.** Every text a person reads is a pair, German first: `T("Speichern", "Save")` / `F("{0} Profile", "{0} profiles", n)` in `src/ThixFlash` (global static using of `MatDesktop.MatLanguage`; `MatLanguage.T` in a generic class with a type parameter `T`), the same in `src/ThixFlash.Core` (`CoreLanguage`), `{mat:T Speichern, Save}` in AXAML (a text with a backslash – the registry path of the policies – is set from code). `App.ApplyLanguage` (in `App.Initialize`, from `AppSettings.Language`; `App.LanguageForTests` first) sets the cultures of the process; `Program.Main` starts with `MatRestart.WaitForPrevious`. The elevated worker is another process: the job message carries the app's cultures (`WorkerMessage.UiCulture` / `Culture`), so its progress and result texts speak the app's language. Data stays as it is: what goes onto a stick (autounattend.xml, firstrun.sh, cloud-init, config/ of Unraid, volume labels such as UNRAID), arguments and output of diskpart/diskutil/DISM/bootsect, the worker protocol, `catalog/images.json` (its tabs, names and descriptions are German – shown as they are), the files of `SampleData` and `SampleCatalog`, a history entry's stored message, the suggested backup file name (`Sicherung-…`), log lines, problem reports, the self test report. The sample profiles and history messages follow the language. Never change the German text of a pair without the tests (they read German: `GermanTexts` pins the German words and de-DE formats; `THIXFLASH_TEST_SYSTEM_CULTURE=en-US` plays an English CI runner – run the tests once with it before a push); `LanguageTests` opens every page, tab and form and every tab of "Images herunterladen" in English and fails for a German word. Snapshots: `--language en` draws them in English (German without it); the self test runs in German.
- **MatDesktop** (`src/ThixFlash/MatDesktop/`) is a COPY from MatDesign (0.6.8): never edit it here; `UiTests.The_copy_of_MatDesktop_is_unchanged`.
  The menu of the program on macOS (MatAppMenu: `DisableDefaultApplicationMenuItems = true` in the `MacOSPlatformOptions` of `Program.BuildAvaloniaApp` – not `UseMatAppMenu()`, which those options would undo – and `MatAppMenu.Install` in `App.Initialize`): „Über ThixFlash“ opens the About page, „Einstellungen …“ (⌘,) the settings page (both through `ShowMainWindow`, also when the window is hidden); „ThixFlash beenden“ (⌘Q) = `RequestExitAsync`, the tray's Beenden (asks while a job runs).
- Icons: `cd tools && npm install && node render-icons.js` renders `branding/*.svg` into `branding/png` and `src/ThixFlash/Assets`
  (see branding/README.md). The logo is also in MatCloud (`src/MatCloud/wwwroot/img/apps/thixflash*`).
- `THIXFLASH_DATA_DIR=<folder>` runs an own instance with its own data.
- `scripts/package-macos.sh` builds `ThixFlash.app` (Dock icon, usage descriptions for Documents/Downloads/removable volumes, ad-hoc signature),
  the update zip and the dmg.
- **Linux** (x86-64): `scripts/package-linux.sh` builds `ThixFlash-linux-x64.tar.gz` with its `install.sh` (no root, `~/.local/opt/ThixFlash`;
  the app's own values in `scripts/linux-app.conf`), `scripts/smoke-linux.sh` installs and starts it on an empty desktop in the CI job `linux`.
  `LinuxDrives` formats with `sfdisk` and `mkfs.*`, rights come from `pkexec`; big Windows images need `wimtools`. The three scripts and
  `LinuxApp.cs`, `LinuxDisks.cs` are COPIES from MatLauncher (`tools/linux`; package, places and limits: its docs/LINUX.md): never edit them
  here, change them there and run `node tools/linux/copy.mjs ../ThixFlash`.

## Map

```
src/ThixFlash.Core     (no UI) models, business layer (static classes), the engine, infrastructure, native code
  MatCloud/            COPY of MatCloud's contract 1.14.0 (CloudApps.Flash, the general sync SyncContract, MatCloudClient, sign-in DTOs, CloudHandoff)
  Models/              Drives (TargetDrive, DriveVolume, DriveBus, PartitionStyle), Images (ImageInfo, ImageKind (+ Archive = Unraid zip), ImageCompression, ImageFlavor (+ Unraid),
                       WriteMode, WindowsEdition), Jobs (FlashJob, JobKind, PartitionScheme, FormatFileSystem, BackupFormat, WindowsSetupOptions,
                       RaspberryPiOptions (passwords [JsonIgnore]), RaspberryPiJobSetup (hashes), UnraidOptions, InjectedFile, JobProgress, JobPhase, JobResult),
                       FlashEntity (+ Profile, ProfileInput, HistoryEntry), Catalog (CatalogSection = a tab, ImageSourceSpec = a "source",
                       CatalogEntry: folder, product (Source, VersionCount), resolved version (Version, IsNewest, ChecksumUrl), Pi Imager entry,
                       or browser download with PageUrl + BrowserFilePatterns), AppSettings (+ CloudSettings; MinimizeToTray = "Anwendung ins Tray minimieren", off by default; the main window WindowX / WindowY /
                       WindowWidth / WindowHeight / WindowMode – MatDesktop's MatWindowPlacement, only SettingsService.Remember writes it), BusinessException
  Business/            AccessGuard (every drive check: system/internal never, read-only, policies; EnsureJobAllowed = the last check, also in the
                       worker), DriveService (list + watcher every 2 s / 4 s, Offered = filtered, Eject), ImageService (Inspect, mode names/hints),
                       FlashService (PrepareWrite/Backup/Format = the checks and the job; RunAsync one at a time, events Started/ProgressChanged/
                       Finished, Cancel), RaspberryPiService (the rules of the Pi setup, Prepare = the passwords become hashes and what the system cannot do is left
                       out; the lists of countries, keyboards, time zones (timezones.txt); ~/.ssh/*.pub; Suggested/Remember = the setup of the last card in
                       AppSettings.RaspberryPi, its passwords in SecretService, the key of Connect never), ProfileService (CRUD; image path + local files in AppSettings,
                       passwords in SecretService; FileFor: small files embedded), HistoryService (local only, backups), CatalogService
                       (LoadSectionsAsync = the catalog of the branch, else the built-in one; LoadAsync/LoadFolderAsync; VersionsAsync = the
                       versions of a product + HEAD for sizes; every address cached for offline; DownloadAsync checks the download against
                       DownloadSha256 – a ChecksumUrl is read first, none readable: no download; WaitForBrowserDownloadAsync = the finished ISO in
                       the download folders), CatalogFile (catalog/images.json: Url per channel, Embedded, Parse), ImageResolver (the kinds text /
                       github / json, ChecksumFor = every style of checksum file, VersionOrder = runs of digits, Fill = {templates}; regex 2 s),
                       SampleData, SampleCatalog (the sample answers of every kind of source), DataEvents, FlashSyncItems, SyncService, SettingsService, SecretService, AccessPolicy,
                       AutostartService, InstallService, InstallerOptions (SETUP-08: installer.json offers desktop shortcut, autostart – off –,
                       automatic updates and minimizeToTray – off –; --quiet / --update / --configure with --desktop-shortcut / --autostart /
                       --automatic-updates / --minimize-to-tray=yes|no, a wrong value = exit code 2), UpdateService, MacAppBundle
  Imaging/             FlashEngine (Raw: unpack + write + SHA-256 + verify + customize; Files: GPT/MBR + FAT32 via DiscUtils over BlockCacheStream,
                       ISO files (UDF for Windows ISOs, else ISO 9660/Joliet), install.wim > 4 GB split, autounattend.xml, own files, verify per
                       file; Archive (Files mode of a zip): an Unraid release onto FAT32 "UNRAID" on MBR, its .sha256 files checked;
                       Backup: up to the last partition, img/gz/zip; Format: FAT32 own, exFAT/NTFS by the system), BlockCacheStream (1 MiB
                       blocks, blank mode for new disks), ImageSource (unpacking + counting), ImageInspector (+ CleanPath; UnpackingStream: a packed image is unpacked as far
                       as somebody reads, at most 256 MB – the directory of the 512 MB boot partition of Raspberry Pi OS goes on behind its first 100 MB,
                       ImageService keeps the last look), RaspberryPiBoot (by the names in the boot partition: issue.txt = Raspberry Pi OS, with user-data
                       cloud-init, else firstrun.sh; user-data alone = Ubuntu; anything else takes no setup; the catalog's init_format goes first),
                       PartitionReader (MBR/GPT without DiscUtils' reflection), WimInfo, WimSplitter (DISM / wimlib), WindowsUnattend,
                       RaspberryPiSetup (the files as the Raspberry Pi Imager 2 writes them – compare with its src/customization_generator.cpp; /boot/firstrun.sh
                       also for Bookworm: imager_fixup of the system looks for these very words), UnraidSetup (IsUnraid, version from changes.txt,
                       EFI- → EFI, KEY="value" in ident.cfg / network.cfg, the rules of name and address), Customizer (own files, Pi setup into the boot
                       partition), ShaCrypt (SHA-512 crypt, WPA key), SystemTools (SystemFormatter, Diskpart, BiosBoot = bootsect, WindowsToGo),
                       ProgressMeter, Worker (WorkerMessage JSON lines, WorkerHost = "--flash-worker <pipe>", Elevation: in process when allowed,
                       else runas (UAC) / osascript "with administrator privileges"; Windows pipe CurrentUserOnly, macOS socket in /tmp)
  Infrastructure/      Disks/ (WindowsNative + WindowsDisks: PhysicalDriveN, IOCTLs, volumes, system disk; MacDisks: diskutil plists; Plist;
                       DeviceStream: aligned unbuffered I/O; DiskTarget: Windows (lock + dismount volumes, update properties), Mac (unmountDisk,
                       /dev/rdiskN, eject/mountDisk), File (tests)), FlashStore (SQLite flash.db: Profile (synced) and HistoryEntry (local)),
                       ProcessRunner, SettingsStore, TokenStore (DPAPI / Keychain), CloudClient, AppPaths, AppInfo, AppClock, Log, ProblemReports
  Platform/            FileSystemActions, WindowActivation, Windows/ShellLink, Mac/ObjC, Mac/MacTrash
src/ThixFlash          (Avalonia app)
  App / Program        start-up, worker mode (Program), setup mode, single instance, tray, sync, drive watcher, notifications when a job ends
                       (TRAY-04, when the window is not in front – also without a tray icon), RequestExitAsync (asks while a job runs; also when the
                       window closes with "Anwendung ins Tray minimieren" off: MainWindow.ExitRequested); a start in the background (--autostart,
                       --tray) stays hidden only with that option; macOS: ShowInDock = !MinimizeToTray
  TrayBehavior         "Anwendung ins Tray minimieren" (AppSettings.MinimizeToTray): Title, Description per system, ApplyTrayIcon (the icon shown or
                       hidden at once after every change – the TrayIcon stays for the notifications), ApplyDock (macOS: in the Dock only while the
                       window is shown when the option is on; NSApplication's activation policy)
  MainWindow           starts where it was (MatWindow.RestorePlacement: off the screens connected now centred in its default size, maximised or full
                       screen again on the screen where it was – else the primary one – with normal bounds that fit; PlacementChanged →
                       SettingsService.Remember); MatTitleBar (in the middle the running job with progress, else the drives plugged in), MatNav: Stick erstellen, Sicherungen,
                       Profile, Laufwerke, Verlauf, Einstellungen; foot: cloud state, version = About; IFlashPage.Refresh (F5); closing (X,
                       Alt+F4, the title bar's close) = CloseToTrayOrExit: hidden into the tray with "Anwendung ins Tray minimieren", else
                       ExitRequested (App ends ThixFlash like "Beenden")
  Pages/               WritePage (cards Image | Laufwerk | Optionen with tabs Allgemein | Windows | Raspberry Pi | Unraid | Eigene Dateien – only those that
                       apply; drag and drop; recent images; "Images herunterladen …" (TakeFromCatalogAsync: download, or open Microsoft's page
                       and wait for the browser's ISO – choosing an image ends the waiting); profile choice; "Als Profil speichern"), BackupsPage (+ BackupForm;
                       Wiederherstellen = WritePage with the backup), ProfilesPage (+ ProfileForm: Allgemein | Windows | Raspberry Pi | Unraid | Eigene Dateien),
                       DrivesPage (+ FormatForm; "Externe Festplatten anzeigen"), HistoryPage, SettingsPage (Allgemein – with "Anwendung ins Tray
                       minimieren" after the autostart – | Schreiben | Cloud | Updates | Erweitert), AboutPage
  Controls/            JobPanel (the card of a running job, one per page, by job kind), OptionEditors (WindowsOptionsEditor, RaspberryPiEditor,
                       UnraidEditor, FilesEditor – one code base for page and profile form), ListToolbar, DataTable (+ Pager), PageLayout + FormFields,
                       ActionBar, IconLabel, InfoBar, FormErrors, StatTile, TilePanel, ChartPaint, DataColors
  Tray/ Setup/ Dialogs/  TrayIcon (the job with Abbrechen, the drives, Stick erstellen, Laufwerk sichern), ThixFlashSetup (the options of
                       installer.json, "tray" = "Anwendung ins Tray minimieren" after the autostart), ConfirmDialog,
                       CatalogDialog ("Images herunterladen": the tabs of the catalog, a CatalogList per tab with its folders; under the list the versions of the product selected – "Neueste: …" preselected),
                       ProblemReportDialog
  Texts                the words of the model values, German and English
tests/ThixFlash.Tests  CoreTests, SyncTests, UiTests, PlatformTests; FakeCloud = MatCloud's general sync in memory; TestData = file drives
```

## Conventions

- **Microsoft C# coding conventions**, file-scoped namespaces, `_camelCase` fields, human-readable names, early returns, little nesting.
- **Business layer = static classes.** UI never touches FlashStore, a drive, files, registry or HTTP; validation **and permission checks**
  (AccessGuard, AccessPolicy) live in the business layer. Errors are `BusinessException(message, field)`; forms show them at the `MatFormField`
  whose `FormErrors.Field` is that field (`PageLayout.ShowError` also switches to its tab).
- **Safety first:** every job goes through `FlashService.Prepare*` (AccessGuard) and again through `AccessGuard.EnsureJobAllowed` right before the
  engine runs (in the worker too). The system disk and internal disks are never offered, written or read; a drive whose size changed is refused.
  Raw device I/O is whole sectors from aligned memory (DeviceStream); the file system code goes through BlockCacheStream.
- **The app never runs elevated itself:** the worker does one job and ends; it cancels when the pipe closes. Never log passwords, hashes, Wi-Fi keys
  or tokens. The Raspberry Pi passwords leave the business layer only as SHA-512 crypt and WPA key (a Wi-Fi with WPA3 alone needs the password itself;
  the page says so).
- **Relational rules** (SQLite): PascalCase tables/columns, key `Id` (64 bit), `CreateDate`, `CreateUserId`, `UpdateDate`, `UpdateUserId`,
  `UpdateState` (0 deleted, 1 created, 2 updated); `SyncId` is the GUID in the cloud; tombstones until the cloud has them (profiles only).
- **Sync rules:** general sync of MatCloud, app `flash`; collection `profiles`; last writer wins by UpdatedAt; deletes leave a tombstone. **No secret
  and no path of this computer goes to the cloud:** Pi passwords in SecretService (DPAPI / Keychain), the image path and local files in
  `AppSettings.ProfileImages` / `ProfileFiles` (`[JsonIgnore]` on the record); small files (≤ 256 KB, ≤ 1 MB per profile) are embedded and synced.
  The history (`HistoryEntry`) never leaves the computer.
- **UI rules:** toolbar above lists (search, filter, sort) – `ListToolbar`; tables with `DataTable` (pagination below when there is more than one
  page); actions below, left-aligned, positive to negative, delete with a gap (`PageLayout.Delete()`); a list page and one create/update page with
  delete; tabs for areas of one item; hide what does not apply (the tabs of the write page by image and mode, the edition only for Windows To Go,
  the BIOS option only for a Windows ISO on MBR under Windows, the Wi-Fi fields only with a Wi-Fi, NTFS only on Windows); cards keep their
  distance; About from the version bottom left; no command palette. **Chrome colours only from MatDesktop's theme** (`Mat.*` resources,
  `Themed(...)`); the one value ThixFlash gives is its accent `#475569`. `UiTests.No_window_writes_a_colour_of_its_own` holds it. Several instances
  of a page must work.
- **Platforms:** one code base; differences behind `OperatingSystem.IsWindows()/IsMacOS()`. macOS cannot be checked from Windows: CI builds
  and tests it, the owner tries it on a Mac. Writing real drives cannot be tested in CI either: the owner tries it with a real stick.
- Edit text files with the editor tools (UTF-8): Windows PowerShell 5.1 `Get-Content`/`Set-Content` double-encode umlauts.

## Versioning, branches, CI

- `Directory.Build.props` holds major/minor. CI sets `Channel`, `BuildNumber` (GitHub run number), `BuildDate`: release
  `0.1.42-20261202` (main), nightly `nightly-43-20261202` (dev), local `local-20261202` (everything else).
- Branches: `main` = release, `dev` = nightly. **Commits are authored by Matthias Schmoldt only – no co-author trailers, no other
  names, no "generated with" lines.**
- `.github/workflows/desktop.yml`: Windows (test, publish win-x64 single file = `ThixFlashSetup.exe`, self test), macOS (test, publish
  osx-arm64 + osx-x64, `package-macos.sh` → dmg/zip), Linux (test, publish linux-x64, `package-linux.sh` → tar.gz, `smoke-linux.sh`), publish (manifest `thixflash-update.json` with `installer`, rolling releases
  `release-channel` / `nightly-channel`, versioned release `v<version>` on main). GitHub Actions must be enabled for the repository
  (Settings › Actions › General) before the first push builds anything; `gh workflow run desktop.yml --ref dev` works before that.
- MatCloud knows the app id `flash` since contract 1.14.0 (merged into MatCloud main and dev on 2.12.2026, live on cloud.thixapps.de).
