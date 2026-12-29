#!/bin/bash
set -eu
cd "$(dirname "$0")/.."
mkdir -p Release
dotnet publish Windows/Switch.csproj -c Release -o build/win
cp build/win/BootSwitch.exe Release/Windows.exe
