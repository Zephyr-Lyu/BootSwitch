#!/bin/bash
set -eu
cd "$(dirname "$0")/.."
mkdir -p build
swiftc macOS/{Core,Bluetooth,Transport}.swift Tests/SwiftTests.swift -o build/test-swift
dotnet run --project Tests -- --exchange
build/test-swift
dotnet run --project Tests
