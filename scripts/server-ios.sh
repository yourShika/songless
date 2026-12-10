#!/usr/bin/env bash
# Builds an unsigned OpenMusic.ipa on Linux with xtool (Swift 6.4 + Darwin SDK from Xcode.xip) and XcodeGen.
# Usage: scripts/server-ios.sh [release|debug]   → build/OpenMusic.ipa (unsigned; Sideloadly signs it)
set -euo pipefail
cd "$(dirname "$0")/.."
config="${1:-release}"
python3 scripts/server-ios.py
(cd iOS && xcodegen generate --spec project-server.yml --quiet)
cd iOS
# --ipa would need `zip`; the .app is packed here instead.
nice -n 15 xtool dev build -c "$config" --scheme OpenMusic
app=xtool/.xtool-tmp/Install/arm64-apple-ios/OpenMusic.app
mkdir -p ../build
python3 - "$app" ../build/OpenMusic.ipa <<'PY'
import os, sys, zipfile
app, out = sys.argv[1], sys.argv[2]
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    for root, _, files in os.walk(app):
        for f in files:
            full = os.path.join(root, f)
            info = zipfile.ZipInfo.from_file(full, os.path.join("Payload", "OpenMusic.app", os.path.relpath(full, app)))
            with open(full, "rb") as fh:
                z.writestr(info, fh.read(), zipfile.ZIP_DEFLATED)
PY
ls -la ../build/OpenMusic.ipa
