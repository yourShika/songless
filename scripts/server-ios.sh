#!/usr/bin/env bash
# Builds an unsigned OpenMusic.ipa on Linux with xtool (Swift 6.4 + Darwin SDK from Xcode.xip) and XcodeGen.
# Usage: scripts/server-ios.sh [release|debug]   → build/OpenMusic.ipa
set -euo pipefail
cd "$(dirname "$0")/.."
config="${1:-release}"
python3 scripts/server-ios.py
(cd iOS && xcodegen generate --spec project-server.yml --quiet)
cd iOS
nice -n 15 xtool dev build -c "$config" --ipa --scheme OpenMusic
ipa=$(find . -maxdepth 3 -name '*.ipa' -newer project-server.yml | head -1)
mkdir -p ../build && cp "$ipa" ../build/OpenMusic.ipa
ls -la ../build/OpenMusic.ipa
