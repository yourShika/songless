# Privacy

There is no Songless account, no Songless server, no telemetry and no ads. This page lists what the apps keep and whom they talk to.

## What stays on your devices

| What | iPhone | Windows |
| --- | --- | --- |
| Playlists, history, every counted play, settings, downloads, the queue | the app's own storage | `%LOCALAPPDATA%\Songless` |
| Sign-ins (YouTube Music, Spotify, SoundCloud, the hub's device token) | Keychain | `%LOCALAPPDATA%\Songless\secrets`, sealed with DPAPI for your Windows user |
| The lyrics of the last 1000 songs heard (Keep Lyrics turns it off), the tracklists of long sets | the app's own storage | `%LOCALAPPDATA%\Songless\lyrics`, `tracklists.json` |
| The diagnostics log | the app's cache | `%LOCALAPPDATA%\Songless\logs` |

Settings › Backup writes playlists, history, plays and settings into one JSON file where you choose to save it. Sign-ins are never in it ([backup.md](backup.md)). A Private Session keeps what you play out of History, Stats and Discord.

## Whom the apps talk to

| Who | When | What they get |
| --- | --- | --- |
| YouTube Music, Spotify, SoundCloud | when you browse, search or play there, and for a stand-in or a Canvas from YouTube | the request, and your sign-in if you signed in. YouTube's song streams are asked for without your account ([youtube-playback.md](youtube-playback.md)) |
| LRCLIB | when a song's service has no lyrics, and when you open Choose Lyrics… | the song's title, artist, album and length, or the words you type there |
| Apple | when you turn on Translate Lyrics on the iPhone and it needs a language, iOS downloads it | which languages; the lyrics are translated on the iPhone and don't leave it for that |
| GitHub | to look for a newer version (Windows: Settings › About Songless turns it off) | nothing about you beyond the request |
| Discord | only after you turn the status on: the iPhone app through Discord's SDK, Windows through the Overtone app on the same PC | the song you play, its cover and the time left |
| Your own Songless Hub | only after you pair with one | what the device plays and, if you choose to share them, your Songless playlists, plays, Flow transitions, the timing and version you chose for lyrics, and translations made on your iPhone |

Each of them sees your network address, as any web service does.

## The hub

The [Songless Hub](../hub/README.md) runs on a computer of yours, or inside Songless for Windows. It passes state and commands between your paired devices. It stores its devices' names and models, a hash of each device's token and, for devices that share them, playlists, plays and transitions, all in its own data folder. It never gets a sign-in. [What the hub stores](../hub/README.md#what-the-hub-stores).

While devices play in sync, the hub keeps their queue in memory only. Each device loads the songs itself; no sound is passed on. As long as one of them is in a Private Session, none of them keeps what they play together.

## A party

Off until you open one. While it runs, guests in your network can open a page from your PC (or your hub) with the party's code. They see what plays, the next songs and their own wishes, nothing else of your library, devices or accounts. Their searches run through your app. The names they type, their wishes and votes are kept in memory only and are gone when the party ends.

Windows' local interface for a Stream Deck and OBS is off until you turn it on. It answers programs on the same PC only, each with a key, and sends nothing anywhere; its keys are sealed like the sign-ins: [local-api.md](local-api.md).

## The macOS app

The macOS app in this repository came with the fork and has a hosted sync of its own, run by OpenMusic, not by Songless. The iPhone and Windows apps never talk to it: [upstream/hosted-sync-privacy.md](upstream/hosted-sync-privacy.md).
