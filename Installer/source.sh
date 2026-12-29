#!/bin/bash
set -eu
cd "$(dirname "$0")/.."
mkdir -p build Release
# Include sources only. Never ship firmware dumps, user settings or build output.
archive=Release/BootSwitch-1.5.0-source.zip
stage=$(mktemp -d build/source.XXXXXX)
zip -q -X "$stage/source.zip" .gitignore README.md LICENSE SECURITY.md docs/images/macos-menu.png \
    Installer/*.sh Installer/postinstall macOS/*.swift Windows/*.cs Windows/*.csproj \
    Tests/*.cs Tests/*.csproj Tests/*.swift Tests/*.sh
mv "$stage/source.zip" "$archive"
rmdir "$stage"
