# Der Katalog von „Images herunterladen“

`images.json` ist die Liste, die ThixFlash unter **„Images herunterladen …“** zeigt. ThixFlash liest sie bei jedem Öffnen von GitHub –
Release-Builds von `main`, Nightly-Builds von `dev` – und hat die Datei zum Zeitpunkt des Builds außerdem eingebaut (ohne Netz, oder wenn die
Datei auf GitHub kaputt ist). **Ein neues Image braucht also kein neues ThixFlash**: Eintrag hier ergänzen, auf `dev` prüfen, nach `main`.

Im Katalog stehen **keine Versionen**. Jeder Eintrag sagt, **wo** seine Versionen stehen; ThixFlash liest sie jedes Mal neu und bietet die
neueste an („Neueste: 9.3-1“), auf Wunsch auch ältere.

## Aufbau

```jsonc
{
  "format": 1,                       // ein neueres Format liest ein älteres ThixFlash nicht (es nimmt dann seine eingebaute Liste)
  "sections": [                      // die Tabs
    { "id": "server", "name": "Server & NAS", "entries": [
        { "name": "Ubuntu", "description": "…", "entries": [ … ] },   // ein Ordner
        { "id": "proxmox-ve",         // eindeutig, bleibt gleich
          "name": "Proxmox VE",
          "description": "…",
          "architecture": "x64",      // x64 | Arm64 | leer
          "versions": 3,              // die n neuesten Versionen anbieten (Standard 1, höchstens 10)
          "source": { … } }           // woher die Versionen kommen
    ] },
    { "id": "raspberrypi", "name": "Raspberry Pi", "source": { "kind": "raspberrypi", "url": "https://downloads.raspberrypi.com/os_list_imagingutility_v4.json" } }
  ]
}
```

Eine `source`, deren `kind` ein ThixFlash nicht kennt, lässt es einfach weg – neue Arten brechen ältere Versionen nicht.

## Arten von Quellen

### `text` – Prüfsummen-Datei oder Verzeichnisliste

Ein regulärer Ausdruck (.NET, Multiline, Zeilenenden als `\n`) über den Text unter `url`. Seine **benannten Gruppen** sind Werte für die
Vorlagen: `version` (Pflicht, sortiert wird nach den Zahlen darin: `9.3-1` > `9.2-1`, `26.04.1` > `26.04`), `file`, `sha256` und beliebige
weitere. `{dir}` ist der Ordner von `url`.

| Feld | Bedeutung |
|---|---|
| `url`, `pattern` | Was gelesen wird und der Ausdruck darüber |
| `download` | Adresse des Downloads (Vorlage), Standard `{dir}{file}` |
| `checksum` | Adresse der Prüfsumme, wenn der Text keine `sha256`-Gruppe hat (Vorlage; wird erst direkt vor dem Download gelesen – `hash  datei`, `hash *ordner/datei`, `SHA256 (datei) = hash` oder eine Datei mit nur einem Hash) |
| `checksumPattern` | Wie die Prüfsumme im Text von `checksum` steht, wenn es keine Prüfsummen-Datei ist: ein Ausdruck mit der Gruppe `sha256`; seine `{werte}` werden wörtlich eingesetzt (`{64}` bleibt ein Quantor) |
| `distinct` | Nur die neueste Version je Wert dieser Gruppe (z. B. je TrueNAS-Zweig) |
| `label` | Wie die Version heißt (Vorlage), Standard `{version}` |
| `releases` | `{ "url", "pattern" }`: erst die Releases lesen (Gruppe `release` sortiert, die `versions` neuesten werden genommen); ihre Gruppen füllen `url` – so findet Ubuntu seine unterstützten Versionen und Linux Mint seine neuesten Ordner |

```json
{ "kind": "text",
  "url": "https://enterprise.proxmox.com/iso/SHA256SUMS",
  "pattern": "^(?<sha256>[0-9a-f]{64})  (?<file>proxmox-ve_(?<version>\\d+\\.\\d+-\\d+)\\.iso)$" }
```

### `github` – Releases eines Repositorys

Liest `api.github.com/repos/<repo>/releases` (ohne Pre-Releases und Entwürfe). Die Datei, deren Name auf `asset` passt; die Version aus
dessen Gruppe `version`, sonst aus dem Tag. GitHub nennt SHA-256 und Größe selbst. `"pick": "last"` nimmt die letzte passende Datei eines
Releases statt der ersten.

```json
{ "kind": "github", "repo": "PartialVolume/shredos.x86_64", "asset": "^shredos-[\\d.]+_\\d+_x86-64_v(?<version>[\\d.]+)_\\d+\\.img$" }
```

### `json` – eine JSON-Liste

`items` ist der Pfad zu den Einträgen (`a.b.c`, Arrays unterwegs werden durchlaufen; leer = die Wurzel). `match` sind Felder mit
Ausdrücken, die passen müssen. `version` (Feld) oder `versionPattern` (Ausdruck mit Gruppe `version` über die Download-Adresse),
`download`, `sha256`, `size` sind Feldnamen. Nennt die Liste keine Prüfsumme, holt `checksum` (mit `checksumPattern`) sie woanders – wie
bei `text`, mit den Werten `{version}` und `{file}`.

```json
{ "kind": "json", "url": "https://fedoraproject.org/releases.json",
  "match": { "version": "^\\d+$", "variant": "^Workstation$", "arch": "^x86_64$", "link": "-Live-.*\\.iso$" },
  "version": "version", "download": "link", "sha256": "sha256", "size": "size" }
```

Unraid: die Liste seines USB Creators (der Hash in deren Adressen ist nicht der des ZIPs), die Prüfsumme aus Unraids Update-Dienst – der
nennt nur die neueste Version, ältere hätten keine:

```json
{ "kind": "json", "url": "https://releases.unraid.net/usb-creator", "items": "os_list", "match": { "init_format": "^UNRAID$" },
  "versionPattern": "/stable/(?<version>\\d+(?:\\.\\d+)+)/", "download": "url", "size": "image_download_size",
  "checksum": "https://releases.unraid.net/os",
  "checksumPattern": "\"version\":\\s*\"{version}\"[^}]*?\"sha256\":\\s*\"(?<sha256>[0-9a-f]{64})\"" }
```

### `browser` – auf der offiziellen Seite herunterladen

Für Quellen, die ihre Download-Links nur auf ihrer Webseite herausgeben (Windows): ThixFlash öffnet `page` im Browser (`{locale}` wird zur
Sprache des Computers, z. B. `de-de`) und nimmt die Datei, deren Name auf eines der Muster in `files` passt, sobald der Browser sie fertig im
Download-Ordner gespeichert hat.

### `raspberrypi`

Nur als Quelle eines ganzen Tabs: die Liste des Raspberry Pi Imagers.

## Regeln

- Nur `https`-Adressen; ohne Prüfsumme (inline, über `checksum` oder von GitHub) lädt ThixFlash nichts.
- Ist ein Download gepackt (`.xz`, `.bz2`, `.zip` …), gilt die Prüfsumme für den Download; ThixFlash entpackt beim Schreiben. Ein
  Unraid-Release (ZIP mit bzimage, bzroot …) wird nicht entpackt, sondern als Dateien auf einen FAT32-Stick „UNRAID“ geschrieben.
- Ein Ausdruck läuft höchstens zwei Sekunden.
- Prüfen: `THIXFLASH_LIVE_CATALOG=1 dotnet test tests/ThixFlash.Tests --filter Live_every_product` liest jede Quelle echt (lädt kein Image)
  und zeigt je Produkt die gefundenen Versionen; die normalen Tests prüfen jede Art mit Beispieldaten (`SampleCatalog`).
