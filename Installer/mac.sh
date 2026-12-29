#!/bin/bash
set -eu
cd "$(dirname "$0")/.."
root=build/pkg
base='Library/Application Support/BootSwitch'
app="$root/$base/BootSwitch.app"
rm -rf "$root"
mkdir -p "$app/Contents/MacOS" "$root/Library/LaunchAgents" "$root/Library/LaunchDaemons" build/scripts Release
cat > "$app/Contents/Info.plist" <<'PLIST'
<plist version="1.0"><dict>
<key>CFBundleExecutable</key><string>BootSwitch</string>
<key>CFBundleIdentifier</key><string>local.bootswitch.tray</string>
<key>CFBundleName</key><string>双系统切换</string>
<key>CFBundleVersion</key><string>8</string><key>CFBundleShortVersionString</key><string>1.6.0</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>LSUIElement</key><true/>
<key>NSAppleEventsUsageDescription</key><string>确认后请求系统正常关机或重启。</string>
</dict></plist>
PLIST
swiftc -O -target x86_64-apple-macosx13.0 macOS/{Core,Bluetooth,App}.swift -o "$app/Contents/MacOS/BootSwitch"
codesign --force -s - --options runtime "$app"
hash=$(codesign -dv -vvv "$app" 2>&1 | sed -n 's/^CDHash=//p')
test "$(printf %s "$hash" | wc -c)" -eq 40
echo "let clientRequirement = \"cdhash H\\\"$hash\\\"\"" >build/Requirement.swift
swiftc -O -target x86_64-apple-macosx13.0 macOS/{Core,Transport,Helper}.swift build/Requirement.swift -o "$root/$base/helper"
codesign -s - --force --options runtime "$root/$base/helper"
codesign --verify -R="cdhash H\"$hash\"" "$app"
for kind in helper tray; do
    if [ "$kind" = helper ]; then
        dir=LaunchDaemons
        exe=helper
        option='<key>MachServices</key><dict><key>local.bootswitch.helper</key><true/></dict><key>KeepAlive</key><true/>'
    else
        dir=LaunchAgents
        exe=BootSwitch.app/Contents/MacOS/BootSwitch
        option='<key>LimitLoadToSessionType</key><string>Aqua</string><key>RunAtLoad</key><true/>'
    fi
    cat >"$root/Library/$dir/local.bootswitch.$kind.plist" <<PLIST
<plist version="1.0"><dict>
<key>Label</key><string>local.bootswitch.$kind</string>
<key>ProgramArguments</key><array><string>/$base/$exe</string></array>
$option
</dict></plist>
PLIST
done
cp Installer/uninstall-mac.sh "$root/$base/uninstall"
cp Installer/postinstall build/scripts/postinstall
chmod 755 build/scripts/postinstall "$root/$base/uninstall"
pkgbuild --root "$root" --analyze build/components.plist
plutil -replace 0.BundleIsRelocatable -bool false build/components.plist
pkgbuild --root "$root" --component-plist build/components.plist --ownership recommended --scripts build/scripts --identifier local.bootswitch --version 1.6.0 --install-location / Release/macOS.pkg
