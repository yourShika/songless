# Maintainer notes

How Songless is released and what the release tools need. None of this is needed to build, test or contribute: [CONTRIBUTING.md](../CONTRIBUTING.md) covers that. The remote Mac, the Windows VM and the hosted sync's deployments (all from the fork) are in [upstream/maintainers.md](upstream/maintainers.md).

## Before anything goes public

The repository is public: no real names, email addresses, machine names, home network addresses, tokens or keys, in code, tests, docs, screenshots or commit messages.

- `scripts/check-public.sh` searches every tracked text file for the patterns in `scripts/private-patterns.txt` (gitignored, one extended regex per line: your name, your machines, your network). **Without that file it checks nothing** and says so in a warning; it passes then, so it can run in any clone. `scripts/check-public.sh --strict` fails instead: use that before a push or a release. A new clone or worktree doesn't have the file; copy it over.
- It doesn't read pictures. Take screenshots only from demo runs, which show made-up people and devices ("Riley's PC", [below](#screenshots)), and look at each before committing.
- Examples in docs and tests use made-up values: hub "Songless Hub (living-room)", addresses in `192.168.1.x`, `*.example.org` or `*.tail1234.ts.net`, the fingerprint `TqPXI0V6+Umw+12BEk3eGBbYpbu0WNtEFSWYl1aBSqo=` (`4EA3 D723 457A F949`; it is the SHA-256 of a sentence and belongs to no certificate).
- CI scans every commit with gitleaks (`.gitleaks.toml`).
- Security reports arrive through GitHub's private vulnerability reporting, which [SECURITY.md](../SECURITY.md) and the issue forms link to. It has to be on in the repository's settings (Settings › Advanced Security › Private vulnerability reporting).

## The iPhone app on Linux

`scripts/server-ios.sh release` builds the unsigned `build/Songless.ipa` with [xtool](https://github.com/xtool-org/xtool), XcodeGen and Apple's SDK taken out of `Xcode.xip`, so releases need no Mac. A release build always starts from nothing (`SONGLESS_INCREMENTAL=1` keeps the last build, for a quick check). It runs `scripts/server-ios.py` first, which writes `iOS/project-server.yml` (gitignored) from `iOS/project.yml`; CI checks that step on every push. CI can't run the rest, since Apple's SDK may not be handed out; `ios-build.yml`, started by hand, compiles the same app with Xcode on a Mac runner instead and keeps an IPA and Simulator screenshots as artifacts.

- The app icon and accent color come already compiled from `iOS/Prebuilt/`, since Linux has no `actool`: refresh those files from an IPA Xcode built (`ios-build.yml`'s artifact) whenever `Assets.xcassets` changes.
- The Discord status is built in only when Discord's Social SDK is on the machine (`DISCORD_SDK_DIR`, default `~/discord-sdk`). Its license lets it ship inside the app but not in this repository. Check that a release has it: without the SDK, Settings has no Discord row.
- The same for Windows: `DISCORD_SDK_DIR` (default: a folder `Songless-Discord` next to the checkout) holds `win\x64\discord_partner_sdk.dll`, `win\arm64\discord_partner_sdk.dll` and `win\License-Notices.txt` from the Social SDK download. The publish says whether it's in; without it, the switch under Settings › Discord Status can't be turned on.
- And for Android: `-p:DiscordSdk=<folder>` with the unpacked `discord_partner_sdk.aar` and `License-Notices.txt` ([android/README.md](../android/README.md#discord-status)). Only the AAR's jars and its library for the phone's processor go into the app, not its manifest, which would ask for the microphone and Bluetooth. Every release needs the flag: without it, Settings has no Discord row.
- Whatever the server build needs differently from Xcode belongs into `server-ios.py`, not into the sources. Strings files must stay UTF-8 (`STRINGS_FILE_INPUT_ENCODING: utf-8`).

## Releasing

The apps are released from the one repository, `yourShika/songless`, each under its own tag prefix, so their releases never mix:

- **iPhone:** tag `ios-v<version>` (`ios-v1.67.00`), the version from `iOS/project.yml` (`MARKETING_VERSION`). The release carries `Songless-<version>.ipa`, and its URL (`…/releases/download/ios-v1.73.00/Songless-1.73.00.ipa`) goes into `sidestore/source.json`. Releases up to 1.2.1 were tagged `v<version>` and keep those tags (SideStore's source links them).

  The app reads the same file for its updates: it shows the notes of every version after its own (Settings, About › What's New, and once after an update). A version's `localizedDescription` is English, for SideStore and everyone else; an optional `songlessNotes` next to it has the same text in the app's other languages, and the app prefers it:

  ```json
  { "version": "1.74.00", "buildVersion": "17", "localizedDescription": "What changed.",
    "songlessNotes": { "de": "Was sich geändert hat.", "pl": "Co się zmieniło." } }
  ```

  SideStore ignores fields it doesn't know, and a missing language falls back to the English text. Entries already published stay as they are.
- **Windows:** tag `windows-v<version>` (`windows-v1.35.00`), the version from `windows/Directory.Build.props`. The release carries the MSI exactly as `windows/scripts/build-msi.ps1` names it, `Songless-<version>-x64.msi`. The updater (`windows/src/OpenMusic.Core/Support/AppUpdates.cs`) reads the version from that file name, not from the tag, skips releases without an MSI and every `ios-v…` release (even one with an MSI attached by mistake), and offers a prerelease only with Include Prereleases.
- **Android:** tag `android-v<version>` (`android-v1.00.00`), the version from `android/Directory.Build.props`. The release carries `Songless-<version>-arm64.apk`; the app's updater (`android/src/Songless.Mobile/App/Updates.cs`) takes only that name, only from `android-v…` releases, and only with the SHA-256 GitHub shows for it. Every APK must be signed with the same key: `dotnet publish -c Release -p:SigningFolder=<folder> -p:DiscordSdk=<folder>` from `android/src/Songless.Android`, where the folder holds `songless-release.keystore` and `password.txt` (the password twice, one line each). The key is not in this repository; without it no update can be installed over the app people have. `scripts/android-notices.py` rewrites `android/THIRD-PARTY-NOTICES.txt` when a package changes.

Versions are x.xx.xx (major . features . fixes, `scripts/version.py`) wherever people see them: About, the MSI's file name, the tags, `CHANGELOG.md`. Only the MSI's internal ProductVersion differs, since Windows Installer allows at most 255.255.65535 and the feature number keeps rising: `build-msi.ps1` maps it to `major . (100 + features / 100) . (features mod 100 × 100 + fixes)`, so 1.35.00 → 1.100.3500, 1.35.01 → 1.100.3501, 1.135.07 → 1.101.3507. That keeps rising with every version and lies above the MSIs built before the mapping (1.1.0, 1.2.0, 1.35.0), so each MSI upgrades the installed one in place (`MajorUpgrade` in `windows/installer/Songless.wxs`; a rebuilt MSI of the same version replaces it too, an older one refuses). Windows' list of installed apps shows that ProductVersion; the MSI's comments and the app's About show x.xx.xx.

`build-msi.ps1` (on Windows, from any path, spaces included) publishes Release win-x64 at below-normal priority, writes `THIRD-PARTY-NOTICES.txt` from the publish (`windows/scripts/collect-notices.ps1`, then `scripts/windows-notices.py`, which stops on any published file it can't trace to a package) and puts it with `LICENSE` next to the exe. The MSI names both files, so it can't be built without them. `-SkipPublish` packs `windows\publish` again only when its `Songless.exe` has the version being packed.

### Checklist

1. CI is green on `main`: Linux (C# core, hub, strings, Foundation-only Swift tests), macOS (`swift test`), Windows (the MSI). The iOS build workflow only runs when you start it.
2. `scripts/check-public.sh --strict`.
3. Raise the version with `python -I scripts/version.py bump ios|windows|android feature|fix "…"`; it writes `docs/versions.json`, `CHANGELOG.md` and the version in the app's project.
4. Build the IPA (above) or the MSI (`build-msi.ps1`), install it once over the previous version and play a song.
5. Make the release with its tag and file, then add the version to `sidestore/source.json` (iPhone): UTF-8, and the size in bytes of the uploaded IPA. SideStore and AltStore Classic read that file directly; AltStore has no submission or review. [AltStore's page for it](https://altstore.io/source/raw.githubusercontent.com/yourShika/songless/main/sidestore/source.json?app=dev.openmusic.OpenMusicMobile) shows whether it can read it.
6. SideStore Connect is its own store with a review: make the new version there, fill in What's New, and under Build choose **GitHub Releases** with `yourshika` / `songless`. It finds the release with that version by itself, sometimes only after Synchronize Now or a few minutes. Then Submit for Review. Screenshots must be exactly 1179 × 2556, the icon at least 1024 × 1024.

## Screenshots

Windows, for `docs/windows-screenshots/`: a Debug build with `--demo`, a data folder of its own (`--data-dir <dir>`), `--size 1440x900` and `--self-test <file>` with commands such as `screen library`, or `--snapshot <dir>` for every main screen ([windows/README.md](../windows/README.md#run)). Demo runs call the PC "Riley's PC", `--demo-sync` adds made-up devices to the Devices page, and `--hub` lets Settings › Devices & Hub work on the loopback address only. For anything outside the documentation pictures use `--dataset sample` (invented artists, drawn covers).

iPhone: the `ios-build.yml` workflow, started by hand, takes the names of the screens to capture (`iOS/OpenMusic/App/SnapshotDriver.swift`) and keeps the pictures as an artifact, light and dark. On a Mac, `scripts/ios.sh <slot> snapshots` ([upstream/maintainers.md](upstream/maintainers.md#build-mac)).

Android, for `docs/android-screenshots/`: `dotnet run --project android/src/Songless.Shots -- <dir> --lang en` draws the screens without a phone, with `--light` for the light ones. It starts with the demo dataset; for published pictures give `AppModel` `MockDataset.Sample` there.

## The website

<https://yourshika.github.io/songless/> is plain HTML built by [`site/build.py`](../site/build.py): English at the root, German in `de/`, Polish in `pl/`. It loads nothing from other sites but the list of releases from GitHub's API, so the download buttons always lead to the newest IPA and MSI without a new build.

- Texts: `site/src/en.json`, `de.json`, `pl.json` (same keys in all three; the build checks it). Look and behaviour: `site/src/site.css`, `site.js`.
- Preview: `python -I site/build.py --serve`, then <http://127.0.0.1:8123/songless/>.
- Privacy and terms: the parts `privacy` and `terms` of the same files. They say what the apps and the website really do, so change them together with [privacy.md](privacy.md), and put the new date at the top.
- Pictures: captures of the app with the sample library and the drawn covers (`--demo --dataset sample --demo-art site/art`), never with real artists or covers. `python site/tools/pictures.py <folder>` makes the web versions. `site/tools/covers.py` draws the covers. `site/tools/scenes.py` makes the pieces for the scenes on the home page.
- Publishing: the built folder `build/site` is the content of the branch `gh-pages`, which GitHub Pages serves. Build, look at it, commit it to that branch and push. There is no workflow for it on purpose.
