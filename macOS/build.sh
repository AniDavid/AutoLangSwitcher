#!/bin/bash
# Builds AutoLangSwitcher.app, installs it in ~/Applications and starts it.
# With --dmg: builds it for Apple Silicon and Intel and packs it in build/AutoLangSwitcher-<version>.dmg instead.
# Nothing is installed or started then. The releases' DMG is made this way (.github/workflows/mac-dmg.yml).
set -e
cd "$(dirname "$0")"

case "$1" in
    "")    DMG= ;;
    --dmg) DMG=1 ;;
    *)     echo "Usage: ./build.sh [--dmg]"; exit 1 ;;
esac

if ! command -v swiftc >/dev/null 2>&1; then
    echo "The Swift compiler is missing. Install Apple's Command Line Tools with:"
    echo "    xcode-select --install"
    echo "then run this script again."
    exit 1
fi

APP="AutoLangSwitcher.app"
if [ -n "$DMG" ]; then
    rm -rf build
    APP="build/dmg/$APP"
fi
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS"

echo "Compiling..."
if [ -n "$DMG" ]; then
    for arch in arm64 x86_64; do
        swiftc -O -parse-as-library -target "$arch-apple-macos11.0" -o "build/$arch" *.swift \
            -framework Cocoa -framework Carbon
    done
    lipo -create build/arm64 build/x86_64 -output "$APP/Contents/MacOS/AutoLangSwitcher"
else
    swiftc -O -parse-as-library -o "$APP/Contents/MacOS/AutoLangSwitcher" *.swift \
        -framework Cocoa -framework Carbon
fi

# Pictures for the Help tab (made with --screenshots by the macOS build on GitHub).
mkdir -p "$APP/Contents/Resources"
cp Help/*.png "$APP/Contents/Resources/" 2>/dev/null || true
# The Help tab's translations, shared with the download site.
cp ../docs/lang/*.json "$APP/Contents/Resources/"

cat > "$APP/Contents/Info.plist" <<'EOF'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key>             <string>AutoLangSwitcher</string>
    <key>CFBundleDisplayName</key>      <string>AutoLangSwitcher</string>
    <key>CFBundleIdentifier</key>       <string>com.autolangswitcher.app</string>
    <key>CFBundleExecutable</key>       <string>AutoLangSwitcher</string>
    <key>CFBundlePackageType</key>      <string>APPL</string>
    <key>CFBundleShortVersionString</key><string>1.8.0</string>
    <key>CFBundleVersion</key>          <string>22</string>
    <key>LSMinimumSystemVersion</key>   <string>11.0</string>
    <key>LSUIElement</key>              <true/>
    <!-- "Fix Keyboard Language" in the Services menu of selected text (SelectionFix.swift) -->
    <key>NSServices</key>
    <array><dict>
        <key>NSMenuItem</key>    <dict><key>default</key><string>Fix Keyboard Language</string></dict>
        <key>NSMessage</key>     <string>fixKeyboardLanguage</string>
        <key>NSPortName</key>    <string>AutoLangSwitcher</string>
        <key>NSSendTypes</key>   <array><string>NSStringPboardType</string></array>
        <key>NSReturnTypes</key> <array><string>NSStringPboardType</string></array>
    </dict></array>
</dict>
</plist>
EOF

# Ad-hoc signature so macOS will run it on Apple Silicon
codesign --force --sign - "$APP"

if [ -n "$DMG" ]; then
    VERSION=$(plutil -extract CFBundleShortVersionString raw "$APP/Contents/Info.plist")
    # The page opens by itself after an update, so it must be about this version.
    grep -q "What's new in $VERSION<" WhatsNew.swift || { echo "WhatsNew.swift is not about $VERSION yet"; exit 1; }
    ln -s /Applications build/dmg/Applications
    # hdiutil sometimes fails with "Resource busy" on GitHub's Macs; trying again helps.
    for try in 1 2 3; do
        hdiutil create -quiet -ov -volname AutoLangSwitcher -srcfolder build/dmg -format UDZO \
            "build/AutoLangSwitcher-$VERSION.dmg" && break
        [ "$try" = 3 ] && exit 1
        sleep 5
    done
    echo "Made macOS/build/AutoLangSwitcher-$VERSION.dmg"
    exit 0
fi

# Install into ~/Applications (stop a running copy first).
# The app used to be called KeyboardMemory; stop and remove that too so the two don't fight.
pkill -x AutoLangSwitcher 2>/dev/null || true
pkill -x KeyboardMemory 2>/dev/null || true
rm -rf "KeyboardMemory.app" "$HOME/Applications/KeyboardMemory.app"
mkdir -p "$HOME/Applications"
rm -rf "$HOME/Applications/$APP"
cp -R "$APP" "$HOME/Applications/"
open "$HOME/Applications/$APP"

echo
echo "Installed to ~/Applications/$APP and started."
echo "Look for the keyboard icon in the menu bar."
