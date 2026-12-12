# ThixFlash – Logo

Ein USB-Stick mit einem Blitz auf dem Gehäuse: ein Stick, der gerade „geflasht“ wird. Goldene Kachel, ein Stick in Graphit mit silbernem
Stecker, der Blitz im Gold der Kachel.

| Farbe | Wert | Einsatz |
|---|---|---|
| Akzent | **#475569** | Hauptfarbe des Icons und App-Akzent, weißer Text darauf 7,6 : 1 (Icon-System, Matthix.Apps `docs/ICONS.md`) |
| Kachel-Verlauf | **#FFD43B → #E8890C** | Kachel |
| Gehäuse | **#2E3547 → #161B26** | der Stick |
| Stecker | **#FFFFFF → #DCE1EA** (Fenster #2E3547) | der USB-Stecker |
| Blitz | **#FFE066 → #FFB703** | der Blitz |

| Datei | Detailstufe | Einsatz |
|---|---|---|
| `logo-icon.svg` | voll (ab 48 px): Stecker mit zwei Fenstern, Gehäuse mit Glanzkante, Blitz mit Verlauf | App-Icon (Windows-.ico ab 48 px, macOS-.icns), Fenster, Über-Seite |
| `logo-small.svg` | reduziert (16–32 px): glatter Stecker, Gehäuse, großer Blitz, Kachel randlos | Favicon, kleine .ico-Größen, Taskleiste |
| `logo-tray.svg` | einfarbig, ohne Kachel: der Stick, der Blitz ausgespart | macOS-Menüleiste (Template-Bild, das System färbt es) |
| `logo-cloud.svg` | voll, randlose Kachel mit Wolke | Kachel für Startbildschirme und die MatCloud (auch „maskable“): `png/thixflash-cloud-*.png` |
| `logo-full.svg` | Icon und Wortmarke „Thix**Flash**“ | README, Kopfzeilen, Über-Seiten |

`png/` enthält alle gerenderten Größen. Nach jeder Änderung an einer SVG neu erzeugen:

```
cd tools && npm install && node render-icons.js
```

Das Skript rendert mit Playwrights Headless-Shell (nie Edge oder Chrome unter Windows) und schreibt zusätzlich `src/ThixFlash/Assets/*`: `thixflash.ico`, die
Tray-Icons und die Logos. Die macOS-Varianten `png/thixflash-mac-*.png` lassen den Rand frei, den Apple um die Kachel verlangt;
`scripts/package-macos.sh` baut daraus das `.icns`. Das Logo liegt außerdem in der MatCloud unter `src/MatCloud/wwwroot/img/apps/thixflash*`.
