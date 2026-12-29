#!/bin/bash
set -eu
cd "$(dirname "$0")/.."
mkdir -p build
swiftc macOS/{Core,Bluetooth}.swift Tests/SwiftTests.swift -o build/test-swift
build/test-swift
dotnet run --project Tests
