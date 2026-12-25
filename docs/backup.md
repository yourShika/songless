# The backup file

Settings › Backup on the iPhone, on Windows and on Android saves one JSON file and restores it. The apps write the same
format, so a backup from one opens on the others, and iPhone → Windows → iPhone gives back what the iPhone had. Sign-ins are
never in it (they stay in the Keychain, in DPAPI and in Android's key store).

Songless for Android reads and writes it too (`android/src/Songless.Mobile/App/Backups.cs`, the settings in `BackupParts.cs`).
It leaves out the settings it doesn't have, and keeps the ones a restored backup brought for its next backup.

Code: `iOS/OpenMusic/Settings/BackupService.swift` (the page is `BackupPage.swift`) and
`windows/src/OpenMusic.Core/Library/Backup.cs` (the page is `SettingsPage.xaml.cs`, the app's stores are mapped in
`SettingsPage.Parity.cs`). `BackupTests` in `windows/tests/OpenMusic.Core.Tests` restores an iPhone backup
(`Fixtures/backup-iphone-v2.json`, every key the iPhone writes) on Windows, saves it again and compares, checks that
keys left out of a file keep the device's values and that the merges below keep what is on the device, and checks that
the key list below, the iPhone's and Windows' are the same.

## The weekly backup

Off until switched on in Settings › Backup. A week after the last one, the app writes the same file into the folder the
listener picked, as `Songless iPhone Backup 2026-12-12 18-30-05.json` or `Songless Windows Backup …`, and deletes the
files this device wrote beyond the newest five; every other file in the folder stays, also another iPhone's or PC's.
The iPhone does it when the app is opened or left (`AutoBackup.swift`, the folder is a security-scoped bookmark),
Windows every hour while it runs (`Services/AutoBackup.cs`). Android does it as the iPhone does, as `Songless
Android Backup …` (`Backups.cs`, the folder comes from Android's own picker). The rules are `AutoBackupPlan` on both sides, tested with `Fixtures/auto-backup.json`.

## Format

Written as Swift's `JSONEncoder` writes it: keys sorted, dates as ISO 8601 text in whole seconds, UUIDs uppercase.

| Key | What |
| --- | --- |
| `version` | 2. Version 1 (before December 2026) had no `plays` and only `playback.*` and `canvas.*` settings; it still restores. |
| `created` | When it was saved. |
| `playlists` | Songless playlists, as `mixes.json` holds them. A restored playlist replaces the one with the same id; the rest stay. What that changes counts as changed now, so the hub gives it to the other devices instead of bringing its own version back; the replaced version is kept for 30 days ("Restore Earlier Version"). Recently Deleted and earlier versions are not in the file. |
| `history` | History (the last songs, one entry each): joins the device's. |
| `plays` | Every play the Stats and the Recap count: `{"at", "seconds", "track"}`, oldest first. A restore adds the plays that aren't there yet (the same song within 90 s is the same play); whether a play is on the Songless Hub stays on the device, so restored plays are sent to the hub (it keeps one record per play). Plays that were taken out of the statistics come back with the restore, on the other devices too. |
| `playImports` | The listening histories imported from Spotify and YouTube Music (Stats › Import Listening History), as one JSON text, left out when there are none: `[{"id", "added", "name", "songs", "plays"}]` with a song as `[service, id or "", title, artist, album]` and `plays` as one list of numbers, three per play: the song's place in `songs`, the start in Unix seconds, the seconds played. A restore adds the imports that aren't there yet (by `id`). They never go to the Songless Hub; a play that is in `plays` too counts once. |
| `settings` | The settings below, each as Swift writes an enum with a value: `{"bool":{"_0":true}}`, `{"number":{"_0":6}}`, `{"text":{"_0":"gentle"}}`. |
| `shared` | Every other collection that is the same on every device ([hub/PROTOCOL.md](../hub/PROTOCOL.md) 7a, "Further collections"): `{"<collection>": {"<id>": data}}`, e.g. `{"folder": {"3C0D…": {"created": 1795500000000, "name": "Road"}}, "place": {"spotify:37i9…": {"folder": "3C0D…"}}}`. Left out when there are none; a file from before December 2026 has none. The records join the device's; the backup's wins for the same id, and what that changes counts as changed now (as for playlists). Records removed since the backup come back. A collection the app doesn't know, and a record that isn't an object, is left out. |

## Settings

The list is the same in both apps (`BackupService.keys` in Swift, `BackupKeys.All` in C#, between `backup-keys:begin`
and `backup-keys:end`). Both apps write every key with the value in use, defaults included (a key left out would keep
the other app's value, which would then come back in its backup); only `eq.preset` (when the gains were set by hand)
and the keys that join (`canvas.choices.v1`, `downloads.kept`, `downloads.smartPlaylists`, `history.*`, `mixes.removed`, when there is nothing in
them) may be missing. A key that isn't
in a file leaves the device's value alone. Flow's transitions and playlists join the device's: the backup's wins for
the same song, pair or playlist, and the ones only on the device stay. A value that can't be read is skipped (both
apps log it). Settings take effect at once on both; only the system's language for dates and system
dialogs waits for the next launch (Windows asks for a restart when the language changed).

Kinds: `bool`, `number` and `text` are what they say. The rest travel as JSON in a `text`: `data` is JSON the iPhone
keeps as `Data` (Flow's transitions, in the shape of `TransitionChoice`), `strings` a JSON array of texts, `numbers` a
JSON array of numbers, `secondsByID` a JSON object of unix seconds by UUID, `kept` a JSON array of
`{"kind", "provider", "providerID", "title"}` (each app keeps that list in its own shape).

| Key | Kind | Only | What |
| --- | --- | --- | --- |
| `playback.autoplay` | bool | | Keep playing similar music when the queue ends. |
| `playback.normalizeVolume` | bool | | Sound Check. |
| `playback.crossfadeSeconds` | number | | 0 to 12. |
| `playback.crossfadeCurve` | text | | `smooth`, `linear`, `gentle` or `dip`. |
| `playback.gaplessAlbums` | bool | | |
| `playback.fadeOnPause` | bool | | |
| `playback.skipSilence` | bool | | |
| `playback.softNext` | bool | | Next blends into the next song when it is ready, with Flow through a filter (off by default). |
| `playback.sleepTimerMinutes` | number | | The sleep timer's last length. |
| `playback.volume` | number | Windows | This PC's volume, 0 to 1. The iPhone neither writes nor takes it (its volume is the system's). |
| `playback.outputDeviceUID` | text | Windows | This PC's speakers; taken only if it's a Windows device id. |
| `playback.youtubeStandIn` | bool | | Spotify songs that can't play come from YouTube Music. |
| `playback.soundCloudStandIn` | bool | | YouTube Music songs that can't play come from SoundCloud. |
| `playback.soundCloudFallback` | bool | | SoundCloud songs that can't play come from YouTube Music. Older files have none: the device's stays. |
| `playback.keepScreenOn` | number | | Minutes; 0 off, -1 always (Windows: anything but 0 is on). |
| `playback.keepScreenOnWithLyrics` | bool | iPhone, Android | The screen also stays on while the lyrics are shown. On by default. |
| `playback.shownOnly` | strings | | Services whose songs always play from YouTube Music: `spotify`, `soundcloud` ("Always YouTube Music" under When a Song Can't Play). Taken over as it is. |
| `playback.playedSongsLimit` | number | | Keep Played Songs: what songs heard may take, in MB; 0 is off. |
| `autoMode.opens` | bool | iPhone, Android | Auto Mode opens when a chosen car or speaker connects. Off by default. Which ones stays on the phone. |
| `autoMode.resumes` | bool | iPhone, Android | The music goes on then. |
| `autoMode.closes` | bool | iPhone, Android | Auto Mode closes again when the car is gone. |
| `autoMode.keepsScreenOn` | bool | iPhone, Android | The screen stays on in Auto Mode while music plays. |
| `autoMode.like` | bool | iPhone, Android | Auto Mode shows the heart. |
| `autoMode.button` | text | iPhone, Android | Auto Mode's wide button: `downloads`, `liked`, `radio` or `none`. |
| `autoMode.plainBackground` | bool | iPhone, Android | Auto Mode on black instead of the cover's colors. |
| `playback.canvas` | bool | | |
| `canvas.choices.v1` | data | | The Canvases picked by hand, by song id: `{"off":{}}` or `{"video":{"id", "start", "length", "pan"}}`. The clips themselves are cut again when the song plays. Joins the device's; the backup's wins for the same song. |
| `playback.flow` | bool | | Flow for every song. |
| `playback.flowMarker` | bool | | The transition's marks on the progress bar. |
| `playback.flowDefault` | data | | Flow's transition, e.g. `{"style":"blend","beats":16}`. |
| `playback.transitions` | data | | Transitions picked for single songs, by song id. Joins the device's; the backup's wins for the same song. |
| `playback.pairTransitions` | data | | Transitions made in the editor, by `"<song id>><song id>"`. Joins the device's; the backup's wins for the same pair. A pair may hold places in its songs, `outAt` and `inAt` (ms), a length that isn't 4, 8, 16 or 32 beats, `exactBeats` (1 to 64, `beats` is the nearest of those then), and `recipe`, the way kept for the places, and how fast the next song plays meanwhile: `tempoMatch` (true: always on the first one's beat) or `tempoRate` (0.70 to 1.43 of its own tempo); an app from before skips them. |
| `playback.flowPlaylists` | strings | | Playlists played in Flow, `"<service>\|<id>"`. Joins the device's. |
| `playback.flowVersion` | text | | Which Flow plays: `classic` or `experimental`. |
| `playback.flowCharacter` | text | | Flow Experimental: `natural`, `balanced` or `creative`. |
| `playback.flowLength` | text | | Flow Experimental's length: `automatic`, `short`, `medium` or `long`. |
| `playback.flowIntensity` | number | | Flow Experimental's effects, 0 to 100 (40 by default). |
| `playback.flowBassHandover`, `playback.flowProtectVocals`, `playback.flowHarmony`, `playback.flowEvenLoudness`, `playback.flowNaturalOutros` | bool | | What Flow Experimental minds. On by default. |
| `nowPlaying.songColoredProgress` | bool | | |
| `nowPlaying.cleanTitles` | bool | | Clean Up Song Titles: hides tags such as (Official Video) in shown titles. |
| `nowPlaying.lyricsStyle` | text | | `classic`, `glow`, `focus`, `bounce` or `wave`. |
| `nowPlaying.soundPicture` | bool | | Sound Picture: songs without a Canvas get a moving picture in their cover's colors. Off by default. |
| `nowPlaying.lockScreenLyrics` | bool | | The sung line on the Lock Screen (Windows: in Media Controls). Off by default. |
| `lyrics.keep` | bool | | The lyrics of songs heard stay on the device, for Search and without internet. On by default. The lyrics themselves aren't in a backup. |
| `lyrics.translate` | bool | | A translation below each line. Off by default. |
| `lyrics.translateTo` | text | | Into this language (`de`, `zh-Hans`, …); `""` is the app's. |
| `lyrics.size` | text | | The full lyrics' size: `small`, `medium`, `large` or `huge`. |
| `lyrics.align` | text | | The full lyrics `left` or `center`. |
| `app.accent` | text | | Accent Color: `auto` (from the color scheme on Windows, else from the playing song), `songless` (the sea green) or `#RRGGBB`. |
| `eq.on` | bool | | |
| `eq.preset` | text | | The preset the gains came from; missing when they were set by hand. Without `eq.gains`, the preset's gains are taken. |
| `eq.gains` | numbers | | Ten gains in dB, 32 Hz to 16 kHz, taken within ±12 dB in half-dB steps. Gains that can't be read are skipped with their preset. |
| `eq.allDevices` | bool | | Same Equalizer on All Devices (hub/PROTOCOL.md 7a, collection `setting`). |
| `own.lookup` | bool | | Look Up Online: covers, lyrics and Canvas for the listener's own files ([own-files.md](own-files.md)). On by default. |
| `downloads.liked` | bool | | Download Liked Songs. |
| `downloads.fromDevices` | bool | | Get What’s Saved From Your Devices (hub/PROTOCOL.md 7d); on when missing. |
| `downloads.kept` | kept | | Keep Downloaded: `kind` is `album`, `playlist` (both with their service in `provider`) or `mix` (a Songless playlist, its UUID in `providerID`). Joins the device's; what is new starts to download. |
| `downloads.cellular` | bool | iPhone, Android | Download over Cellular. Windows keeps it as it came and writes it back. |
| `downloads.smart` | bool | | Smart Downloads: songs saved by themselves, up to a limit. Off by default. The songs themselves and which ones were saved this way stay on the device. |
| `downloads.smartLimit` | number | | What they may take, in GB: 1, 2, 5, 10, 20 or 50. |
| `downloads.smartSources` | strings | | Where the songs come from: `next` (the queue), `played`, `dailyMix` (Your Mix), `liked`, `playlists`. Taken over as it is. |
| `downloads.smartPlaylists` | kept | | The playlists for `playlists` (`playlist` or `mix`). Joins the device's. |
| `home.stats` | bool | | Stats and the Recap of the last week and month on Home (Windows: only the Recap). On by default. |
| `app.language` | text | | `""` (the system's), `en`, `de` or `pl`. |
| `suggest.continueListening` | bool | | Continue Listening, first on Home. |
| `suggest.dailyMix` | bool | | Your Mix on Home. Off, none is made. |
| `suggest.finds` | bool | | Finds on Home. Off, nothing new is kept. |
| `suggest.releaseRadar` | bool | | Release Radar on Home. Off, no artist is looked up. |
| `suggest.releaseNotices` | bool | | A notification when Release Radar found something. Off by default. |
| `services.main` | text | | Main Service: `youtubeMusic`, `spotify` or `soundcloud`; `""` (the default) is All Services, also for a value an app doesn't know. |
| `services.onlyMain` | bool | | Only This Service: Home, New, Search and suggestions show only the main one. Off by default. |
| `spotlight.on` | bool | iPhone | Playlists, downloaded albums and the artists played most in the iPhone's search. On by default. |
| `history.clearedAt` | number | | Unix seconds of the last Clear History (the later one wins). |
| `history.forgotten` | strings | | Songs removed from History, `"<song id>@<unix seconds of the entry's play>"`, so Spotify's recently played doesn't bring them back: plays of the song up to then and 10 minutes after stay out, a later one comes in (both apps). Joins the device's (the last 300). |
| `mixes.removed` | secondsByID | | Playlists deleted in the last month, so the hub doesn't bring them back. Joins the device's; a playlist that is on the device is left alone. |

"Only" marks keys that mean something to one app. The other app ignores a Windows-only key; Windows keeps an
iPhone-only one in `settings.json` (`backupCarried`) and writes it into its next backup.

Playlists, history and plays may hold songs from the listener's own files (`provider` `local`). They play again as soon as the same files are
added on the device; an app that doesn't know them leaves out those songs only.

Not in a backup: sign-ins, caches (lyrics, Canvas letterboxing, artwork), the downloaded songs, the listener's own files and what a device
knows about them (`own-files.json`, `mixes-own.json`; the songs they are matched with are in `shared`, `own`), recent
searches, the device's name, what the iPhone's display for another device last showed, the look (light or dark,
Windows' color scheme, window and its right pane's width, tray, hotkeys, the overlay at a song change, Game Mode),
Continue on Every Device and Lyrics in the Status (Discord), which go with the device's hub and Discord, and what belongs
to one device: the weekly backup's folder and dates, and on Windows what it does
when it is locked or unlocked, starting with Windows, When Someone Speaks, and Stream Deck & OBS with its keys. The same goes for a
party's rules (who needs an OK, how many wishes, votes, hours) and the device's delay in Play in Sync: it is its speaker's.

Version 1 Windows backups also had `windows.flowSettings`, Windows' Flow settings as one JSON text
(`{"flow", "flowDefault", "transitions", "pairTransitions", "flowPlaylists"}`). Both apps still read it (transitions
and playlists join, as above); the keys above win when a file has both.

## Adding a collection

Nothing to do here: every collection declared for `SharedRecordStore` is in `shared`, unless its declaration says it
isn't (`isInBackup: false`, for what can be fetched or measured again).

## Adding a setting

Add it to both lists in the same place with the same kind, to the table above, and to both mappings (Swift:
`BackupService.settings(of:)` writes the store's value, and the store reads it again in `AppModel.reloadSettings()`;
C#: `BackupState`, `BackupSettings.Write`/`Read` and `CurrentBackupState`/`TakeBackupState`). Then extend
`Fixtures/backup-iphone-v2.json` (`BackupTests` fails while a key the iPhone always writes is missing there).
