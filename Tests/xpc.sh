#!/bin/bash
# Temporary, unprivileged copy. Remove firmware writes from this test server.
set -eu
cd "$(dirname "$0")/.."
d=$(mktemp -d)
label=local.bootswitch.test.$$
domain=gui/$(id -u)
trap 'launchctl bootout "$domain/$label" 2>/dev/null || true; rm -rf "$d"' EXIT
sed "s/local.bootswitch.helper/$label/" macOS/Core.swift > "$d/Core.swift"
sed 's/options:.privileged/options:[]/g;s/proxy.request("inspect")/proxy.request("list")/' macOS/App.swift > "$d/App.swift"
sed '/lock.lock()/a\
        guard action == "list" else { lock.unlock(); reply("!read only"); return }
s/Firmware.write/{ _ in throw Problem("read only") }/g' macOS/Helper.swift > "$d/Helper.swift"
swiftc "$d/Core.swift" macOS/Bluetooth.swift "$d/App.swift" -o "$d/tray"
codesign --force --options runtime -s - "$d/tray"
hash=$(codesign -dv -vvv "$d/tray" 2>&1 | sed -n 's/^CDHash=//p')
echo "let clientRequirement = \"cdhash H\\\"$hash\\\"\"" > "$d/Requirement.swift"
swiftc "$d/Core.swift" macOS/Transport.swift "$d/Helper.swift" "$d/Requirement.swift" -o "$d/helper"
codesign --force --options runtime -s - "$d/helper"
cat > "$d/test.plist" <<PLIST
<plist version="1.0"><dict>
<key>Label</key><string>$label</string>
<key>ProgramArguments</key><array><string>$d/helper</string></array>
<key>MachServices</key><dict><key>$label</key><true/></dict>
<key>StandardErrorPath</key><string>$d/error</string>
</dict></plist>
PLIST
launchctl bootstrap "$domain" "$d/test.plist"
"$d/tray" --status >/dev/null || { cat "$d/error"; exit 1; }
