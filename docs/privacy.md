# Privacy

We run no accounts and no servers, and there is no telemetry and no ads. This page lists what the apps keep and whom they talk to.

## What stays on your devices

| What | iPhone | Windows | Android |
| --- | --- | --- | --- |
| Playlists, history, every counted play, settings, downloads, the queue | the app's own storage | `%LOCALAPPDATA%\Songless` | the app's own storage |
| Sign-ins (YouTube Music, Spotify, SoundCloud, the hub's device token) | Keychain | `%LOCALAPPDATA%\Songless\secrets`, sealed with DPAPI for your Windows user | the app's own storage, sealed with a key from the Android Keystore |
| The lyrics of the last 1000 songs heard (Keep Lyrics on This iPhone, This PC or This Phone turns it off), the tracklists of long sets | the app's own storage | `%LOCALAPPDATA%\Songless\lyrics`, `tracklists.json` | the app's own storage |
| The guest number YouTube gave the app, and the addresses of songs it looked up in the last hours, so that it asks YouTube less | the app's cache | `%LOCALAPPDATA%\Songless\cache` | the app's cache |
| The playlists and albums opened last, for up to a week, so that opening them again asks nobody (none from a Private Session) | the app's cache | `%LOCALAPPDATA%\Songless\cache` | the app's cache |
| The audio of YouTube Music songs you played, up to 1 GB, so that it asks YouTube less (Settings › Playback › Keep Played Songs turns it off; none from a Private Session) | the app's cache | `%LOCALAPPDATA%\Songless\cache` | the app's cache |
| Your Files: which music files Songless plays, where they are, their names, tags and covers. The files stay where they are and are only read; the iPhone copies the ones you add | the app's own storage | `%LOCALAPPDATA%\Songless` | the app's own storage |
| Which songs SoundCloud can't play and which copy stood in for a song, for a week at most, so that it asks less | the app's own storage | `%LOCALAPPDATA%\Songless` | the app's own storage |
| The diagnostics log (on Windows without the titles and artists of songs from a Private Session) | the app's cache | `%LOCALAPPDATA%\Songless\logs` | the app's cache |

Settings › Backup writes playlists, history, plays and settings into one JSON file where you choose to save it. Sign-ins are never in it ([backup.md](backup.md)). A Private Session keeps what you play out of History, Stats and Discord.

## Whom the apps talk to

| Who | When | What they get |
| --- | --- | --- |
| YouTube Music, Spotify, SoundCloud | when you browse, search or play there, for a stand-in or a Canvas from YouTube, and for what Songless looks up for you ([below](#what-songless-asks-the-services-for-you)) | the request, and your sign-in if you signed in. YouTube's song streams are asked for without your account ([youtube-playback.md](youtube-playback.md)) |
| LRCLIB | when a song's service has no lyrics, and when you open Choose Lyrics… | the song's title, artist, album and length, or the words you type there |
| Apple | when you turn on Translate Lyrics on the iPhone and it needs a language, iOS downloads it | which languages; the lyrics are translated on the iPhone and don't leave it for that |
| Your phone's maker | when you turn on Translate Lyrics on Android and its own translator needs a language | which languages; the lyrics are translated on the phone |
| GitHub | to look for a newer version (Windows and Android: Settings › About Songless turns it off) | nothing about you beyond the request |
| Discord | only after you turn the status on: the iPhone app through Discord's SDK, Windows through Discord's SDK and the Discord app on the same PC, or through the Overtone app there | the song you play, its cover and the time left |
| Your own Songless Hub | only after you pair with one | what the device plays and, with Share Playlists, Plays and More on, what your devices have in common ([below](#the-hub)) |

Each of them sees your network address, as any web service does.

### What Songless asks the services for you

| What | Asks | Turn it off |
| --- | --- | --- |
| Your Mix | once a day, the services for songs like a few you know | Settings › Suggestions |
| Release Radar | once a day, a few artists at a time, the services for the releases of artists you hear and follow | Settings › Suggestions |
| Linked playlists | the playlist's service for its songs, when you open the playlist, and once a day with Also Check Once a Day | Options… in the playlist's menu, or End the Link |
| Keep Downloaded | the album's or playlist's service for new songs, when Songless starts or comes back | the album's or playlist's menu |
| Smart Downloads (off until you turn it on) | the services for the songs you'll probably want to hear, one every few minutes, and for the playlists you chose | Settings › Downloads |
| Your Files | the services for the title and artist of a file when you play it or it is up next, and for the album's cover with Get Covers and Lyrics; LRCLIB for title, artist, album and length. A file without these in its tags gets the title and artist from its name and the album from its folder's name. Never the file itself or where it is. In a Private Session none of this is looked for; the cover of a song a file is already matched to can still be loaded from its service, Autoplay and Shuffle & Discover still go on from that song, and a file that isn't on the device still plays from it. Your other devices look things up for themselves | Look Up Online, on the page Your Files. Looking for a match, lyrics or a Canvas yourself still asks |
| Links for All Services, Other Versions, Convert Playlist, Look for Replacements | the other services for the song's title and artist | only when you open them |

## The hub

The [Songless Hub](../hub/README.md) runs on a computer of yours, or inside Songless for Windows. It passes state and commands between your paired devices. It stores its devices' names, models and app versions, when each was last connected, and a hash of each device's token, all in its own data folder. It never gets a sign-in to a service.

A hub can have an account of its own ("Songless Server"): you make its name and password on the hub's computer, and it exists nowhere else. The hub stores the name, a salted hash of the password that can't be turned back, and per device a random number that names the installation. Its log says when each device signed in, connected and disconnected, with its address in your network (one from the internet is written without an address); refused tries are counted without the name that was typed. The apps don't keep the password.

If you give the hub an address on the internet, your devices also sync from other networks. The connection is encrypted between the app and your computer. A tunnel service in between, such as playit, passes on the encrypted bytes; it sees the addresses, the times and how much goes through, not what is in it. The certificate's name is public, as with every website. From outside, devices only exchange what is listed below, unless the hub's owner allows remote control there too.

Backups are files on the hub's computer with everything the hub stores. The Songless Server set up with Docker makes one a day and keeps the last 14; elsewhere they are off until you turn them on.

Devices with Share Playlists, Plays and More on (Settings › Devices & Hub) have these in common, and the hub stores them too:

- Songless playlists, with the rules of smart ones and the service address of linked ones; folders and pins, with the names of the playlists and albums on your services that are in them
- plays, and Flow's transitions
- the songs and artists you don't want suggested, Finds, and Your Mix of the last days
- for single songs: start and end, tempo, the chosen Canvas, the timing and version of the lyrics, and translations made on your iPhone
- which song of a service each of your files is (the file is named by a number made from its sound: the same file gives everyone the same number, and it says nothing about names or folders). The files stay on their device
- the equalizer, where Same Equalizer on All Devices is on
- the beats and silences your devices measured

What one of your devices has saved can go to another through the hub instead of being asked for again: downloaded and played songs, lyrics, Canvas clips, playlists and albums. That happens only in your own network and only encrypted, and nothing goes or comes in a Private Session. The hub passes it on and keeps none of it. This is on from the start; Get What’s Saved From Your Devices in Settings › Devices & Hub turns it off, for taking and for giving.

[What the hub stores](../hub/README.md#what-the-hub-stores).

While devices play in sync, the hub keeps their queue in memory only. Each device loads the songs itself; no sound is passed on. As long as one of them is in a Private Session, none of them keeps what they play together.

## A party

Off until you open one. While it runs, guests in your network can open a page from your PC (or your hub) with the party's code. They see what plays, the next songs and the guests' wishes, each with the name the guest typed, nothing else of your library, devices or accounts. Their searches run through your app. The covers come straight from the music service, which sees the guest's network address. The names they type, their wishes and votes are kept in memory only and are gone when the party ends.

Windows' local interface for a Stream Deck and OBS is off until you turn it on. It answers programs on the same PC only, each with a key, and sends nothing anywhere; its keys are sealed like the sign-ins: [local-api.md](local-api.md).

## The macOS app

The macOS app in this repository came with the fork and has a hosted sync of its own, run by OpenMusic, not by Songless. The iPhone and Windows apps never talk to it: [upstream/hosted-sync-privacy.md](upstream/hosted-sync-privacy.md).
