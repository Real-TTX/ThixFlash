#!/bin/sh
# Packs a published macOS build into ThixFlash.app, a zip (for the update of installed versions) and a disk image
# (for the first installation: drag ThixFlash into "Programme").
#
#   scripts/package-macos.sh <publish folder> <rid: osx-arm64|osx-x64> <version> <build number> <output folder>
#
# Runs on macOS (iconutil, codesign, ditto, hdiutil). The app has a window and a Dock icon; with "Anwendung ins Tray minimieren"
# (a setting, not Info.plist) it keeps a menu bar icon and is in the Dock only while its window is open.
# Without an Apple Developer ID the app is signed ad hoc (needed on Apple Silicon); Gatekeeper then asks once
# (right click > Öffnen, or System Settings > Privacy & Security). Images usually lie in Downloads, backups in Documents (the usage
# descriptions say why); sticks and cards are reached through their mounted volumes (NSRemovableVolumesUsageDescription) and, to write
# them, through the elevated worker (osascript "with administrator privileges").
set -eu

publish="$1"
rid="$2"
version="$3"
build="$4"
out="$5"

root="$(cd "$(dirname "$0")/.." && pwd)"
arch="${rid#osx-}"
major=$(sed -n 's:.*<ThixFlashMajor>\(.*\)</ThixFlashMajor>.*:\1:p' "$root/Directory.Build.props")
minor=$(sed -n 's:.*<ThixFlashMinor>\(.*\)</ThixFlashMinor>.*:\1:p' "$root/Directory.Build.props")
work="$(mktemp -d)"
app="$work/ThixFlash.app"

mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$out"
cp -R "$publish/." "$app/Contents/MacOS/"
chmod +x "$app/Contents/MacOS/ThixFlash"

# App icon from the rendered branding (tools/render-icons.js): the macOS variant keeps Apple's margin around the tile.
iconset="$work/ThixFlash.iconset"
mkdir -p "$iconset"
for size in 16 32 128 256 512; do
  cp "$root/branding/png/thixflash-mac-${size}.png" "$iconset/icon_${size}x${size}.png"
  double=$((size * 2))
  cp "$root/branding/png/thixflash-mac-${double}.png" "$iconset/icon_${size}x${size}@2x.png"
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/ThixFlash.icns"

cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key>
  <string>info.schmoldt.thixflash</string>
  <key>CFBundleName</key>
  <string>ThixFlash</string>
  <key>CFBundleDisplayName</key>
  <string>ThixFlash</string>
  <key>CFBundleExecutable</key>
  <string>ThixFlash</string>
  <key>CFBundleIconFile</key>
  <string>ThixFlash</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleShortVersionString</key>
  <string>${major}.${minor}.${build}</string>
  <key>CFBundleVersion</key>
  <string>${build}</string>
  <key>CFBundleGetInfoString</key>
  <string>ThixFlash ${version}</string>
  <key>NSHumanReadableCopyright</key>
  <string>© Matthias Schmoldt</string>
  <key>LSMinimumSystemVersion</key>
  <string>13.0</string>
  <key>LSApplicationCategoryType</key>
  <string>public.app-category.utilities</string>
  <key>NSHighResolutionCapable</key>
  <true/>
  <key>CFBundleDevelopmentRegion</key>
  <string>de</string>
  <key>NSDocumentsFolderUsageDescription</key>
  <string>ThixFlash legt Sicherungen deiner Sticks und Karten in „Dokumente/ThixFlash“ ab und liest Images, die du dort wählst.</string>
  <key>NSDesktopFolderUsageDescription</key>
  <string>ThixFlash liest Images und eigene Dateien, die du auf dem Schreibtisch wählst.</string>
  <key>NSDownloadsFolderUsageDescription</key>
  <string>ThixFlash lädt Images (z. B. Raspberry Pi OS) in „Downloads“ und liest Images, die du dort wählst.</string>
  <key>NSRemovableVolumesUsageDescription</key>
  <string>ThixFlash zeigt, was auf deinen USB-Sticks und Speicherkarten ist, bevor es sie beschreibt oder sichert.</string>
</dict>
</plist>
PLIST

# A UUID of its own, before signing: with the one of every .NET program macOS takes the app for another one and never asks for "Lokales Netzwerk" (Apple TN3179).
perl "$root/scripts/macho-uuid.pl" "$app/Contents/MacOS/ThixFlash" "info.schmoldt.thixflash/$rid"

# Ad-hoc signature: Apple Silicon runs only signed code. A Developer ID signature + notarization can replace it later.
codesign --force --deep --sign - "$app"
codesign --verify --deep --strict "$app"

# Update package (MacAppBundle unpacks it with ditto) and disk image for the first installation.
ditto -c -k --keepParent "$app" "$out/ThixFlash-macOS-${arch}.zip"

dmg_root="$work/dmg"
mkdir -p "$dmg_root"
cp -R "$app" "$dmg_root/"
ln -s /Applications "$dmg_root/Programme"
# hdiutil fails now and then with "Resource busy" on the CI runners (Spotlight, a disk image of the run before): try again a few times
for attempt in 1 2 3 4 5; do
  if hdiutil create -volname "ThixFlash" -srcfolder "$dmg_root" -ov -format UDZO "$out/ThixFlash-macOS-${arch}.dmg" >/dev/null; then
    break
  fi
  if [ "$attempt" = 5 ]; then
    echo "hdiutil create failed five times" >&2
    exit 1
  fi
  echo "hdiutil create failed (attempt $attempt), trying again" >&2
  sleep $((attempt * 5))
done

rm -rf "$work"
ls -l "$out"
