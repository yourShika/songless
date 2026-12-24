# Songless documentation

Start with the [README](../README.md) for what Songless is and how to get it.

## Using Songless

- [Troubleshooting](troubleshooting.md): playback, loudness, sign-in, Spotify, devices and the hub, parties, Siri, Stream Deck and OBS, installing, logs, updating and uninstalling.
- [Spotify](spotify.md): making your own Client ID, signing in on each app, and how Spotify songs play.
- [Songless Hub](../hub/README.md): running the relay that connects your devices (also in Docker), which TLS setup to use, and what it stores.
- [Siri and Shortcuts](siri.md): what Siri can do in a sideloaded app.
- [Privacy](privacy.md): what stays on your devices and whom the apps talk to.
- [Stream Deck, OBS and other programs](local-api.md): the local interface of the Windows app, its commands and the overlay.
- [YouTube playback and your account](youtube-playback.md): why songs play without your Google account, and what the bot check is.
- Screenshots: [Windows](windows-screenshots), [iPhone](iphone-screenshots) and [Android](android-screenshots).

## Working on it

- [CONTRIBUTING.md](../CONTRIBUTING.md): the repository map, building and testing each part, and what to check before a pull request.
- [AGENTS.md](../AGENTS.md): architecture, invariants and rules, written for coding agents; [windows/AGENTS.md](../windows/AGENTS.md) for the Windows app.
- [iPhone app](../iOS/README.md) and [Windows app](../windows/README.md): building, launch options, layout.
- [Maintainer notes](maintainers.md): releases, the IPA on Linux, the MSI, keeping private text out, screenshots.
- [Hub protocol](../hub/PROTOCOL.md): the wire format between the hub and the apps.
- [Backup file](backup.md): the format both apps write and read, and the settings it carries.
- [Playlist files](songless-file.md): what is in a `.songless` file.
- [Your Files](own-files.md): the listener's own music files: ids, tags, matching, and playlists on older versions.
- [Siri's index](siri.md#the-index-metadataappintents): what the Linux build needs so that iOS finds the actions.
- [First run](onboarding.md): the steps a new install shows.
- [SECURITY.md](../SECURITY.md) and the [Code of Conduct](../CODE_OF_CONDUCT.md).

## Upstream

- [The macOS app and the hosted sync](upstream/README.md): code and documents from the fork that Songless doesn't release.
