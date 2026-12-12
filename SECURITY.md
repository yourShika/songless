# Security policy

## Reporting a vulnerability

Report security problems privately through GitHub: [open a private vulnerability report](https://github.com/yourShika/songless/security/advisories/new). Only the maintainer sees it. If GitHub doesn't offer you the form, open a [normal issue](https://github.com/yourShika/songless/issues/new/choose) that only asks for a private contact, with no details about the problem. Please don't describe a vulnerability in public before it is fixed.

Include what you can of:

- what is affected (iPhone app, Windows app, Songless Hub) and which version or commit;
- what an attacker can do, and what they need first (your network, a stolen device, a paired device, another app on the same machine);
- steps to reproduce, or a proof of concept;
- anything you've found about the cause.

Leave out real credentials: no cookies, tokens, pairing codes, keys or anyone's personal data. Use a test account if you need one.

You get an answer in the report, and credit when the fix is published unless you'd rather not be named.

## Scope

In scope:

- **The iPhone and Windows apps**: how they store sign-ins (the iPhone's Keychain; DPAPI on Windows), what they log and write into a backup, the links they open (`songless://`, `openmusic://`, shared music links), and the Windows app's updater.
- **The Songless Hub** ([hub/PROTOCOL.md](hub/PROTOCOL.md)): pairing, device tokens, the pinned certificate, what one paired device can make another do, and what the hub stores.
- **The release files**: the IPA, the MSI and the SideStore source.

Out of scope: vulnerabilities in YouTube, Spotify, SoundCloud, Discord or GitHub themselves (report those to their owners), problems that need an already compromised device or operating system, and running the hub over plain HTTP on a network you don't trust (its [README](hub/README.md#which-tls-setup) says why not to).

The macOS app and its hosted sync (`Sources/OpenMusic/`, `Sources/OpenMusicSync/`, `sync/`) came with the fork and are not released by Songless. Report problems in them to [OpenMusic](https://github.com/opencoredev/openmusic).

## Supported versions

Fixes go into the next release of each app and into `main`. Older releases don't get fixes; update to the latest.
