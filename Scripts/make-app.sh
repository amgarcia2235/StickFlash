#!/bin/zsh
# Builds StickFlash.app into ~/Applications so it opens like any Mac app.
set -e
cd "$(dirname "$0")/.."
swift build -c release --product StickFlash
BIN="$(swift build -c release --show-bin-path)/StickFlash"
APP="$HOME/Applications/StickFlash.app"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS"
cp "$BIN" "$APP/Contents/MacOS/StickFlash"
# SwiftPM records the deployment target (14.0) as the SDK version, which makes macOS 26+
# run the app in compatibility mode (old toolbar and sidebar, no Liquid Glass chrome).
# Record the SDK it was really built with; the minimum stays macOS 14.
SDKVER="$(xcrun --sdk macosx --show-sdk-version)"
vtool -set-build-version macos 14.0 "$SDKVER" -replace -output "$APP/Contents/MacOS/StickFlash" "$APP/Contents/MacOS/StickFlash"
mkdir -p "$APP/Contents/Resources"
ICONSET="$(mktemp -d)/StickFlash.iconset"
"$BIN" --export-iconset "$ICONSET"
iconutil -c icns -o "$APP/Contents/Resources/AppIcon.icns" "$ICONSET"
rm -rf "$(dirname "$ICONSET")"
cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleName</key><string>StickFlash</string>
  <key>CFBundleIdentifier</key><string>local.stickflash</string>
  <key>CFBundleExecutable</key><string>StickFlash</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundleShortVersionString</key><string>0.4</string>
  <key>LSMinimumSystemVersion</key><string>14.0</string>
  <key>NSHighResolutionCapable</key><true/>
</dict></plist>
PLIST
# A real certificate keeps the app's identity the same across rebuilds, so macOS remembers the Documents folder answer.
# Without one the signature is ad hoc, and macOS asks again after every rebuild.
IDENTITY=$(security find-identity -v -p codesigning | awk '/"Apple Development:/{print $2; exit}')
codesign --force --sign "${IDENTITY:--}" "$APP"
echo "Built $APP"
