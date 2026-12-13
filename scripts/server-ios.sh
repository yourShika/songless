#!/usr/bin/env bash
# Builds an unsigned Songless.ipa on Linux with xtool (Swift 6.4 + Darwin SDK from Xcode.xip) and XcodeGen.
# Usage: scripts/server-ios.sh [release|debug]   → build/Songless.ipa (unsigned; Sideloadly signs it)
set -euo pipefail
cd "$(dirname "$0")/.."
config="${1:-release}"
python3 scripts/server-ios.py
(cd iOS && xcodegen generate --spec project-server.yml --quiet)
cd iOS
# A release starts from nothing: an incremental build has mixed old and new code after a case was added inside an enum.
# SONGLESS_INCREMENTAL=1 keeps the last build's files, for a quick check that it compiles.
if [ "$config" = release ] && [ -z "${SONGLESS_INCREMENTAL:-}" ]; then rm -rf xtool; fi
# --ipa would need `zip`; the .app is packed here instead.
nice -n 15 xtool dev build -c "$config" --scheme OpenMusic
app=xtool/.xtool-tmp/Install/arm64-apple-ios/OpenMusic.app
# The index of the Siri and Shortcuts actions, which only a Mac's Xcode would make (docs/siri.md). The app works without.
python3 -I ../scripts/app-intents.py install "$app" || echo "error: app intents: this build has no Siri actions"
mkdir -p ../build
python3 - "$app" ../build/Songless.ipa <<'PY'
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
ls -la ../build/Songless.ipa
