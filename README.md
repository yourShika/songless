<p align="center">
  <img src="docs/brand/icon-512.png" width="112" height="112" alt="Songless icon">
</p>

<h1 align="center">Songless</h1>

<p align="center">
  YouTube Music, Spotify and SoundCloud in one player, for iPhone and Windows.<br>
  Your playlists across all of them. No account of ours, no server of ours.
</p>

<p align="center">
  <a href="https://github.com/yourShika/songless/releases"><img alt="Latest release" src="https://img.shields.io/github/v/release/yourShika/songless?label=release&color=7ECEC8"></a>
  <a href="LICENSE"><img alt="MIT license" src="https://img.shields.io/badge/license-MIT-0B1319"></a>
  <img alt="iOS 26" src="https://img.shields.io/badge/iOS-26-3F6B6F">
</p>

---

<p align="center">
  <img src="docs/windows-screenshots/dark-nowplaying-canvas.png" width="49%" alt="Now Playing with Canvas and synced lyrics">
  <img src="docs/windows-screenshots/dark-home.png" width="49%" alt="Home">
</p>
<p align="center">
  <img src="docs/windows-screenshots/dark-mix-multiservice.png" width="49%" alt="A playlist mixing YouTube Music, Spotify and SoundCloud">
  <img src="docs/windows-screenshots/dark-devices.png" width="49%" alt="Devices: control the iPhone from the PC">
</p>
<p align="center"><sub>Songless for Windows. Demo catalog with generated covers.</sub></p>

## What it does

- **One player for your services.** Browse, search and play YouTube Music and Spotify side by side; your likes and
  playlists from each service show up in one library.
- **Playlists that mix services.** Put a Spotify song, a YouTube Music song and a SoundCloud track in the same playlist.
- **When a song can't play.** Songless plays the same song from YouTube Music instead (when Spotify or SoundCloud can't), or from SoundCloud (when YouTube refuses an age-restricted, blocked or removed song).
- **Canvas.** A few seconds of the song's music video loop behind Now Playing, in up to 1080p (720p on the iPhone's mobile data), saved per song.
- **Lyrics.** Synced lyrics under the player and full screen, from the services or LRCLIB.
- **Crossfade, your way.** 0–12 seconds, four curves (Smooth, Linear, Gentle, Fade Out Then In), gapless albums, and
  soft fades on play and pause.
- **History.** Everything you played lately, from every service, grouped by day.
- **Keep Screen On.** The screen stays on while music plays, dims after the minutes you pick, then Auto-Lock takes over.
- **Diagnostics Log.** See what Songless asked each service and what came back, when a song won't play.

## Private by design

Songless talks only to the services you use (YouTube Music, Spotify, SoundCloud) and to LRCLIB for lyrics. There is no
Songless account and no Songless server:

- Playlists, history, listening stats and settings live on your iPhone. **Settings › Backup** saves them as one JSON file
  and restores them; the Windows app opens the same file ([docs/backup.md](docs/backup.md)).
- Sign-ins stay in the iPhone's Keychain and are never part of a backup.
- Want your iPhone and PC to see and control each other? Pair them with your **own** Songless Hub, a small relay that
  runs on a computer at home (or inside Songless for Windows): **Settings › Devices & Hub** on the iPhone, **Settings ›
  Devices** on Windows ([hub/README.md](hub/README.md)). Until you pair one, nothing is sent anywhere.

## Install

Songless isn't in the App Store. Sideload the IPA from [Releases](https://github.com/yourShika/songless/releases):

- **SideStore (no computer after setup):** add this source in SideStore:
  `https://raw.githubusercontent.com/yourShika/songless/main/sidestore/source.json`.
  SideStore shows new versions there and refreshes the 7-day signature by itself (with a Shortcuts automation that runs
  SideStore's "Refresh All").
- **Sideloadly / AltStore:** open `Songless.ipa` and sign it with your Apple ID.

Spotify playback needs Spotify Premium and your own Spotify app (Client ID) with the redirect URI
`openmusic://spotify-callback`; see [docs/spotify.md](docs/spotify.md).

## Windows

`windows/` holds Songless for Windows (WinUI 3, .NET 10): the same services, mixed playlists, Canvas, lyrics,
crossfade and the iPhone's backup format, plus Discord status through Overtone. With the **Songless Hub** (`hub/`, a
small relay you run yourself) your iPhone and PC see what the other plays and can take over or remote-control it.
See [windows/README.md](windows/README.md) and [docs/windows-screenshots](docs/windows-screenshots).

**Install:** download `Songless-<version>-x64.msi` from
[Releases](https://github.com/yourShika/songless/releases/tag/windows-v1.0.0) and open it. It installs for your user
without admin rights. The installer isn't signed, so SmartScreen asks first: **More info › Run anyway**.

## Build

On a Mac with Xcode 26: `cd iOS && xcodegen && open OpenMusic.xcodeproj`.

On Linux (no Mac needed) with [xtool](https://github.com/xtool-org/xtool) and XcodeGen:

```sh
scripts/server-ios.sh release   # → build/Songless.ipa (unsigned; your sideloading tool signs it)
```

The code is Swift 6 and SwiftUI: `Sources/OpenMusicCore` (player, queue, models), `Sources/YouTubeMusicKit`,
`Sources/SpotifyKit` and `iOS/OpenMusic` (the app). Internal names still say OpenMusic; the app is Songless.

## Credits

Songless began as a fork of [OpenMusic](https://github.com/opencoredev/openmusic) (MIT, © 2026 The OpenMusic Authors)
and keeps its license. Icon and Songless changes © 2026 yourShika, also MIT.

Songless is not affiliated with YouTube, Google, Spotify or SoundCloud. Use it with your own accounts and within each
service's terms.
