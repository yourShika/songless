# Troubleshooting

Fixes for the problems people hit most, then where the logs are and how to update or remove Songless. For a problem not listed here, [open a bug report](https://github.com/yourShika/songless/issues/new?template=bug-report.yml) with your app, its version and a log excerpt.

## Songs don't play

**"Sign in to confirm you're not a bot" (YouTube Music).** YouTube refuses your network for a while because it saw many requests from it. Signing in doesn't help: songs always play without your account ([why](youtube-playback.md)). Songless then asks YouTube for one song every 3 minutes and stops everything that can wait (Canvas, downloads, measuring for Flow) until YouTube answers again, usually within half an hour. Meanwhile songs play from SoundCloud where it has the same recording (Settings › Playback › When a Song Can't Play › YouTube Music Songs, unless it says YouTube Music Only). Another network (mobile data instead of Wi-Fi, or a VPN off) often works at once.

**One song never plays but others do.** Some songs are blocked in your country, removed, age-restricted or only for YouTube Premium. With the choices in Settings › Playback › When a Song Can't Play, the same song plays from another service. Songless looks for it before the song's turn and takes only the same version, never a remix or an 8D edit. If there is none, the queue shows the song as "Will be skipped", the notice says why, and the music goes on with the song after it. Choose Another Version (in the notice and the song's menu in the queue) shows other recordings of it; tapping the song tries it anyway.

**A SoundCloud song doesn't play, or only 30 seconds of it.** SoundCloud only gives a preview of Go+ songs, and labels protect some songs or block them in your country. Settings › Playback › When a Song Can't Play › SoundCloud Songs plays the full song from YouTube Music instead.

**Every song stops or skips after a few seconds.** YouTube changes its streams from time to time. Look for a newer version ([Updating](#updating)) and at the [open issues](https://github.com/yourShika/songless/issues).

**Lyrics are missing or out of time.** Lyrics come from the song's service first and LRCLIB second. Not every song has synced lyrics in either. Lyrics that run early or late can be moved: open the lyrics, then Lyrics Options (…) › Lyrics Timing. Choose Lyrics… there picks another version. Both are remembered for the song.

**Translate Lyrics shows no translation.** The iPhone makes the translation itself, and iOS may first have to download the language. Windows can't translate: there a line gets its translation when the lyrics bring one, or when your iPhone made one for that song and both share a hub with **Share Playlists, Plays and More** on.

**Flow, Crossfade or the Equalizer do nothing with a Spotify song.** The Spotify app plays that song, and Songless can't change its sound ([how Spotify songs play](spotify.md#how-spotify-songs-play)).

## Songs sound quieter than before (Windows)

Sound Check evens out how loud songs are: loud ones get up to 12 dB quieter, quiet ones up to 6 dB louder, as far as the volume leaves room. It is on from the start. Older Windows versions (up to 1.46.03) had the switch but ignored it, so after the update most YouTube songs sound about 4 to 7 dB quieter. Turn the volume up, or turn it off: **Settings › Playback › Sound Check**. Ctrl+I (Stream Info) shows what it does to the song that plays.

Older downloads from YouTube Music are measured one after another in the background and get quieter then. SoundCloud songs play as loud as they are, since SoundCloud doesn't say how loud they are, and so do songs the Spotify app plays.

## Signing in

**Google says the browser or app may not be secure, or the window stays blank.** Google sometimes refuses sign-ins from a window inside an app. Close it and try again a few minutes later; the refusal is often temporary. You can also use YouTube Music without an account.

**Sign in with a browser cookie.** If Google keeps refusing: in a desktop browser signed in to music.youtube.com, open the developer tools, select any request to `music.youtube.com` in the Network tab and copy the value of its `Cookie` request header. Paste it into Songless and choose **Use Cookie**. The field is in Settings › YouTube Music › **Advanced** on the iPhone, and in Settings › Services › **Advanced** on Windows.

> **Warning:** that Cookie header gives full access to your Google account, not only YouTube Music. Paste it only into Songless, never into a chat, an issue, a log or a website. Songless keeps it in the iPhone's Keychain, or encrypted for your Windows user, and sends it only to YouTube. To make a leaked cookie useless, sign out of Google in that browser, or of all sessions in your Google account's security settings.

**Windows: the sign-in window doesn't open or stays empty.** The YouTube and SoundCloud sign-ins use Microsoft's WebView2 runtime. Windows 11 includes it. On Windows 10, install the Evergreen runtime from [Microsoft's WebView2 page](https://developer.microsoft.com/microsoft-edge/webview2/).

**Spotify refuses the sign-in.** Check your own Spotify app: the redirect URI must match exactly, and your account's email must be listed under **User Management** ([Spotify](spotify.md)).

## Spotify

**"No active Spotify device."** Songless plays Spotify songs in the Spotify app, and no device with Spotify open is signed in to the same account. Open Spotify, start and pause any song there, then try again.

**"Spotify Connect playback needs Spotify Premium."** Spotify allows it only with Premium. Let Songless play Spotify songs from YouTube Music instead: Settings › Playback › When a Song Can't Play.

**iPhone: the Spotify app comes to the front for a moment.** That is how Songless wakes it when it is closed. It needs your own Client ID with the redirect `openmusic://spotify-callback` ([Spotify](spotify.md#iphone)).

## Devices and the hub

**The iPhone doesn't find the hub, or can't connect to it.**

1. Both devices must be in the same network (or both in your Tailscale network). Guest Wi-Fi often keeps devices apart.
2. iPhone: Settings › Privacy & Security › Local Network › Songless must be on.
3. Windows as the hub: the first start asks about the Windows Firewall. Allow Songless on **private** networks; if you said no, allow it in Windows Security › Firewall. The hub uses TCP port 7843, and runs only while Songless is open.
4. Finding the hub by itself uses mDNS, which some routers block. Enter the address by hand or scan the QR code.

**Songless says the hub's certificate doesn't match.** The hub that answered isn't the one the pairing link or the earlier pairing belongs to. If you set the hub up anew (or lost its data folder), remove the old pairing and pair again. If you didn't, don't pair.

**Another device can't control the iPhone.** iOS stops an app's connections in the background unless it plays audio. A short while after you pause and leave Songless, the other devices show it as offline until you open it again.

**Playlists, plays or lyrics translations don't reach the other device.** Both need **Share Playlists, Plays and More** on (Settings › Devices & Hub). It is off when you pair a device and don't turn it on.

**Play in Sync or Party isn't offered, or a device "needs the latest Songless".** The hub and every device have to be up to date. A hub on a computer or in Docker is updated on its own ([Updating](#updating)).

**Play in Sync: one device is heard a little late.** That is usually a Bluetooth speaker or headphones. Move **Delay of This Device** (Windows: **Delay of This PC**) on the Play in Sync page until both sound as one. Songs only the Spotify app can play don't play along.

### A party's page doesn't open on a guest's phone

1. The phone has to be in the same Wi-Fi as the PC or the hub, not on mobile data and not in a guest Wi-Fi that keeps devices apart. A VPN on the phone can be in the way too.
2. **Started on Windows** (Devices › Party): the first party makes the Windows Firewall ask. Allow Songless on **private** networks; if you said no, allow it in Windows Security › Firewall. Your Wi-Fi has to be set as a private network in Windows. The page uses TCP port 7847, or one of the next four when it is taken.
3. If the PC is in more than one network, choose another one under **Doesn't the page open? Try another address**. The QR code changes with it.
4. **Started on an iPhone** (Settings › Devices & Hub › Party): your hub serves the page, so the hub's computer needs TCP port 7847 open in its firewall. A hub in Docker also needs three lines in `compose.yaml` ([Docker](../hub/README.md#docker)).
5. While the iPhone sleeps with the music paused, guests can't search.

## Siri (iPhone)

**Siri doesn't find a song you ask for.** Any free title in one sentence needs a permission Apple gives only to paid developer accounts. So it takes two steps: say "Play music in Songless", and when Siri asks, name a song, an artist, an album or a playlist. Your Songless playlists and what you play most also work in one sentence ([Siri and Shortcuts](siri.md)).

**Siri doesn't know Songless.** Open Songless once after installing it, so iOS learns the sentences. Every sentence needs "Songless" in it, in the language Siri is set to. Settings › Shortcuts & Action Button lists some.

## Stream Deck and OBS (Windows)

**A button does nothing, or the overlay stays empty.**

- Songless has to run, with **Local Interface** on in Settings › Stream Deck & OBS.
- "a token is needed" (401): the key is missing or old. Copy the link again in Settings; after **New Keys…** or another port, the old links stop working.
- "this token may only look" (403): the link has the view key. Buttons need the control key, which the links under **Link for a Button** have.
- "only for programs on this PC" (403): a web page or another address asked. Only programs on the same PC may, through `127.0.0.1` or `localhost`.
- "not possible right now" (409): for example a like with nothing playing.
- During a Private Session the overlay and the text files stay empty on purpose.

**The key was visible in your stream.** Make new ones: Settings › Stream Deck & OBS › **New Keys…**. Then copy the links for your buttons and OBS again. Show only the overlay, never a link with the control key. More: [the local interface](local-api.md).

## Installing

**Windows: "Windows protected your PC".** The installer isn't signed, so SmartScreen asks. Check that the file came from [this repository's releases](https://github.com/yourShika/songless/releases), then **More info › Run anyway**.

**iPhone: Songless doesn't open any more ("Unable to verify", or it closes at once).** Apps signed with a free Apple ID run for 7 days. Refresh it in SideStore or AltStore, or install it again with Sideloadly over the old one. Your data stays.

**iPhone: "maximum number of apps".** A free Apple ID can have three sideloaded apps at a time. Remove one.

## Logs

| App | Where |
| --- | --- |
| iPhone | Settings › About Songless › Diagnostics Log, with copy and share. A crash iOS reports is in there after the next start. |
| Windows | Settings › Diagnostics Log, or the file `%LOCALAPPDATA%\Songless\logs\songless.log` (paste the path into File Explorer). |
| Hub | Its console output; as a systemd service `journalctl --user -u songless-hub`, in Docker `docker compose logs hub`. Inside the Windows app it writes to the app's log. |

**Before you share a log**, read it and remove anything personal: your email address, account and device names, addresses in your network, and anything that looks like a token, cookie, pairing code or long random string. Songless never writes tokens or cookies to its logs on purpose and blanks what it recognizes, but check anyway. Share only the lines around the problem.

## Updating

- **iPhone:** SideStore and AltStore show new versions of the [source](../README.md#iphone); Songless also says so in its Settings. With Sideloadly, install the new IPA over the old one. Keep the same Apple ID, or iOS installs a second, empty app.
- **Windows:** Settings › About Songless › Check for Updates, or install the newer MSI over the old one.
- **Hub:** replace the program files or rebuild the image, and keep its data folder. The hub inside Songless for Windows is updated with the app.

Playlists, history, settings and sign-ins stay. Settings › Backup saves playlists, history and settings as a file first, if you want to be sure; **Automatic Backup** there does it every week into a folder you choose.

## Uninstalling

**iPhone:** sign out of your services in Settings first: iOS keeps an app's Keychain items after it is deleted. Then delete the app.

**Windows:** Settings › Apps › Installed apps › Songless › Uninstall. Your data stays in `%LOCALAPPDATA%\Songless` (playlists, history, downloads, settings, sign-ins, logs) for the next install; delete that folder to remove it too.

**Hub:** stop it and delete its data folder. Every paired device then needs a new pairing.
