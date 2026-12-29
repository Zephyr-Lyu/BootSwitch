#!/bin/sh
set -eu
test "$(id -u)" = 0
uid=$(stat -f %u /dev/console)
launchctl bootout gui/$uid/local.bootswitch.tray 2>/dev/null || true
launchctl bootout system/local.bootswitch.helper 2>/dev/null || true
rm -f /Library/LaunchAgents/local.bootswitch.tray.plist /Library/LaunchDaemons/local.bootswitch.helper.plist
rm -rf '/Library/Application Support/BootSwitch'
pkgutil --forget local.bootswitch
/bin/rm -f /var/db/local.bootswitch.target
