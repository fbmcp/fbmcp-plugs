#!/usr/bin/env bash
# Copyright (c) 2026 Ioannis Brant-Ioannidis
# SPDX-License-Identifier: MIT
#
# Builds every plug as one native program for this machine: artifacts/<rid>/<plug>.
# Usage: scripts/publish.sh [output folder]
set -euo pipefail
cd "$(dirname "$0")/.."
case "$(uname -s)-$(uname -m)" in
  Linux-x86_64) rid=linux-x64 ;;
  Linux-aarch64) rid=linux-arm64 ;;
  Darwin-arm64) rid=osx-arm64 ;;
  Darwin-x86_64) rid=osx-x64 ;;
  *) echo "unsupported system: $(uname -s)-$(uname -m)" >&2; exit 1 ;;
esac
out="${1:-artifacts/$rid}"
for project in DubaiDld AbuDhabiAdrec AgencyListings; do
  dotnet publish "src/$project" -c Release -r "$rid" -p:PlugsAot=true -o "$out"
done
rm -f "$out"/*.pdb "$out"/*.dbg
rm -rf "$out"/*.dSYM
ls -l "$out"
