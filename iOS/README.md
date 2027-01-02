# Songless for iPhone

Songless's iPhone app (target and project are still called OpenMusic): SwiftUI, iOS 26 and later. It links `OpenMusicCore`, `YouTubeMusicKit`, `SpotifyKit`, `SoundCloudKit` and `SonglessHubKit` from the local package. `project.yml` is the XcodeGen spec. The generated `OpenMusic.xcodeproj` is gitignored.

## Install on your iPhone

The easy way is the released IPA, through SideStore, AltStore or Sideloadly: [Install](../README.md#iphone). To build your own without a Mac, see [the iPhone app on Linux](../docs/maintainers.md#the-iphone-app-on-linux).

### Build it yourself and run it on your iPhone

On a Mac with Xcode 26 or later, with your own Apple ID; a free one works.

1. Install [XcodeGen](https://github.com/yonaskolb/XcodeGen): `brew install xcodegen`.
2. In the repository, generate the project and open it:

   ```bash
   xcodegen generate --spec iOS/project.yml
   open iOS/OpenMusic.xcodeproj
   ```

3. Select the `OpenMusic` target, open **Signing & Capabilities**, turn on **Automatically manage signing** and choose your Apple ID's team (add your Apple ID in Xcode's Settings › Accounts if it isn't listed). If Xcode says the bundle identifier is taken, change it to something of your own, such as `com.yourname.openmusic`.
4. Connect your iPhone, turn on Developer Mode if iOS asks (Settings › Privacy & Security › Developer Mode), choose it as the run destination and press Run.

Apps signed with a free Apple ID stop opening after 7 days; run the app from Xcode again to renew it. Use the same Apple ID and bundle identifier each time, or iOS installs a second app without your data.

`project.yml` sets manual ad-hoc signing with no team, so command-line Simulator builds need none. Your signing choice lives only in the generated project, which is gitignored; running `xcodegen generate` again resets it, so repeat step 3 after that.

## Run in the Simulator

Open the project as above, pick an iPhone simulator and press Run. Launch arguments (Product › Scheme › Edit Scheme › Arguments):

- `-OpenMusicMock YES`: made-up sample data, no network. `-OpenMusicSignedOut YES` with it shows the signed-out state.
- `-OpenMusicScreen <name>`: opens one screen (see `App/SnapshotDriver.swift` for the names).
- `-OpenMusicSelfTest live`: the live check against YouTube Music (it asks the real service). `-OpenMusicSelfTest perf` with `-OpenMusicMock YES`: frame timing (`App/PerfSelfTest.swift`).
- Debug builds only, read from the command line and never from saved defaults: `-OpenMusicOpenURL <link>` (opens an `openmusic://` link at once, during launch). Release builds compile none of this.

`scripts/ios.sh` drives the same builds on a Mac over SSH ([docs/upstream/maintainers.md](../docs/upstream/maintainers.md#build-mac)).

## Layout

| Path | What |
| --- | --- |
| `OpenMusic/App/AppModel.swift` | The app model: providers, the one `PlayerController`, `PlaybackSystem`, navigation per tab, library and search state, `AppExtensions`. |
| `OpenMusic/App/RootView.swift` | `@main`, the `TabView` (Home, Library, History, Search), mini player accessory, Now Playing cover, sheets, toasts. |
| `OpenMusic/App/SnapshotDriver.swift` | Screenshot mode and the live self-test. |
| `OpenMusic/Design/` | Artwork pipeline, shared rows, cards, menus and the `Loader` (loading, error, retry, pull to refresh). |
| `OpenMusic/Pages/` | Home, See All, album, artist, playlist, search (also by a line of the lyrics), library, history. |
| `OpenMusic/Player/` | Mini player, Now Playing (scrubber, transport, AirPlay), lyrics and their tools and translation, queue, Canvas and Sound Picture, the Flow editor, Auto Mode, tempo and own start and end, tracklists, Stream Info. |
| `OpenMusic/Mixes/` | Songless playlists: the store, their pages, cover and details, Recently Deleted. |
| `OpenMusic/Lists/` | Folders and pins, smart playlists, Keep Linked, Sort for Flow, Clean Up. |
| `OpenMusic/Own/` | Your Files: the listener's own music files, copied into the app or put into its folder in Files (`docs/own-files.md`). |
| `OpenMusic/Transfer/` | Playlists as `.songless`, M3U8 and CSV files, and from text or screenshots. |
| `OpenMusic/Links/` | Links for All Services, Other Versions. |
| `OpenMusic/Convert/` | Convert Playlist: matching, the review page, remembered choices. |
| `OpenMusic/Downloads/` | Downloads, Smart Downloads and the offline banner. |
| `OpenMusic/Stats/` | The play log, Stats, the Recaps, importing a listening history. |
| `OpenMusic/Intents/` | What Siri and the Shortcuts app can do ([docs/siri.md](../docs/siri.md)). |
| `OpenMusic/Suggestions/` | Continue Listening, Your Mix, Finds, Release Radar, Don't Suggest Again. |
| `OpenMusic/Discord/` | Discord status (only in builds with Discord's SDK). |
| `OpenMusic/Settings/` | Settings, equalizer, backup and the weekly one, Auto Mode's page, diagnostics log. |
| `OpenMusic/Hub/` | The Songless Hub: `HubSession` (pairing, presence, remote control, moving playback), what the devices share, party, Play in Sync, the iPhone as a display for another device, Settings › Devices & Hub, the devices views. |
| `OpenMusic/Onboarding/` | The first-run flow ([docs/onboarding.md](../docs/onboarding.md)). |

## Devices: the Songless Hub

There is no account with Songless and no server of the project's. Devices meet through the listener's own Songless Hub
(`hub/`, wire format in `hub/PROTOCOL.md`): `OpenMusic/Hub/HubSession.swift` pairs with it (Settings › Devices & Hub,
or a pairing link) or signs in to it with the hub's own account (`HubServerPage.swift`), shows the other devices, controls
them and moves playback between them.

The hooks it plugs into, without editing the core screens:

- `model.player` is the one `PlayerController`.
- `model.extensions.urlHandlers` get `songless://` and `openmusic://` links first (for example a hub pairing link). Return true to claim one. The links that control playback are `Sources/SonglessLogic/SonglessCommand.swift`, listed in Settings › Shortcuts & Action Button.

## System integration

- `AVAudioSession` uses the `.playback` category with `longFormAudio` routing. It is activated when playback starts, so launching Songless doesn't stop other apps' audio. Calls and Siri pause playback, and it resumes when iOS allows. Unplugging headphones or losing AirPods pauses (`OpenMusicCore/System/AudioSession.swift`, `AudioOutputMonitor`).
- Now Playing info and remote commands come from `OpenMusicCore.NowPlayingCenter`: lock screen, Control Center, AirPods and the Love command. While another device plays, they show its song and control that device (`OpenMusic/Hub/RemoteLockScreen.swift`): silence plays in Songless's session meanwhile, since iOS shows the app that plays. It begins while Songless is open.
- The queue is saved on every change and when the app goes to the background, then restored paused at launch.
- Siri finds the app's actions through an index that only Xcode makes; the Linux build takes the checked-in copy from `iOS/AppIntents` ([docs/siri.md](../docs/siri.md#the-index-metadataappintents)).
- Volume is the system volume (the side buttons, Control Center); Now Playing has no slider of its own. The player itself stays at full volume.
