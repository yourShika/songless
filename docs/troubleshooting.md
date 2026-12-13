# Troubleshooting

Fixes for the problems people hit most, then where the logs are and how to update or remove Songless. For a problem not listed here, [open a bug report](https://github.com/yourShika/songless/issues/new?template=bug-report.yml) with your app, its version and a log excerpt.

## Songs don't play

**"Sign in to confirm you're not a bot" (YouTube Music).** YouTube refuses your network for a while because it saw many requests from it. Signing in doesn't help: songs always play without your account ([why](youtube-playback.md)). Songless then asks YouTube for one song every 3 minutes and stops everything that can wait (Canvas, downloads, measuring for Flow) until YouTube answers again, usually within half an hour. Meanwhile songs can play from SoundCloud instead when that is on in Settings › Playback. Another network (mobile data instead of Wi-Fi, or a VPN off) often works at once.

**One song never plays but others do.** Some songs are blocked in your country, removed, age-restricted or only for YouTube Premium. Songless shows the reason the service gives. With the stand-ins on in Settings › Playback, the same song plays from another service.

**A SoundCloud song stops after 30 seconds.** SoundCloud only gives a preview of Go+ songs. Settings › Playback can play the full song from YouTube Music instead.

**Every song stops or skips after a few seconds.** YouTube changes its streams from time to time. Look for a newer version ([Updating](#updating)) and at the [open issues](https://github.com/yourShika/songless/issues).

**Lyrics are missing or out of time.** Lyrics come from the song's service first and LRCLIB second. Not every song has synced lyrics in either. Lyrics that run early or late can be moved: open the lyrics, then Lyrics Options (…) › Lyrics Timing. Choose Lyrics… there picks another version. Both are remembered for the song.

## Signing in

**Google says the browser or app may not be secure, or the window stays blank.** Google sometimes refuses sign-ins from a window inside an app. Close it and try again a few minutes later; the refusal is often temporary. You can also use YouTube Music without an account.

**iPhone: sign in with a browser cookie.** If Google keeps refusing: in Settings › YouTube Music, open **Advanced**. In a desktop browser signed in to music.youtube.com, open the developer tools, select any request to `music.youtube.com` in the Network tab, copy the value of its `Cookie` request header, paste it into Songless and tap **Use Cookie**.

> **Warning:** that Cookie header gives full access to your Google account, not only YouTube Music. Paste it only into Songless, never into a chat, an issue, a log or a website. Songless stores it in the iPhone's Keychain and sends it only to YouTube. To make a leaked cookie useless, sign out of Google in that browser, or of all sessions in your Google account's security settings.

**Windows: the sign-in window doesn't open or stays empty.** The YouTube and SoundCloud sign-ins use Microsoft's WebView2 runtime. Windows 11 includes it. On Windows 10, install the Evergreen runtime from [Microsoft's WebView2 page](https://developer.microsoft.com/microsoft-edge/webview2/).

**Spotify refuses the sign-in.** Check your own Spotify app: the redirect URI must match exactly, and your account's email must be listed under **User Management** ([Spotify](spotify.md)).

## Spotify

**"No active Spotify device."** Songless plays Spotify songs in the Spotify app, and no device with Spotify open is signed in to the same account. Open Spotify, start and pause any song there, then try again.

**"Spotify Connect playback needs Spotify Premium."** Spotify allows it only with Premium. Let Songless play Spotify songs from YouTube Music instead: Settings › Playback.

**iPhone: the Spotify app comes to the front for a moment.** That is how Songless wakes it when it is closed. It needs your own Client ID with the redirect `openmusic://spotify-callback` ([Spotify](spotify.md#iphone)).

## Devices and the hub

**The iPhone doesn't find the hub, or can't connect to it.**

1. Both devices must be in the same network (or both in your Tailscale network). Guest Wi-Fi often keeps devices apart.
2. iPhone: Settings › Privacy & Security › Local Network › Songless must be on.
3. Windows as the hub: the first start asks about the Windows Firewall. Allow Songless on **private** networks; if you said no, allow it in Windows Security › Firewall. The hub uses TCP port 7843, and runs only while Songless is open.
4. Finding the hub by itself uses mDNS, which some routers block. Enter the address by hand or scan the QR code.

**Songless says the hub's certificate doesn't match.** The hub that answered isn't the one the pairing link or the earlier pairing belongs to. If you set the hub up anew (or lost its data folder), remove the old pairing and pair again. If you didn't, don't pair.

**Another device can't control the iPhone.** iOS stops an app's connections in the background unless it plays audio. A short while after you pause and leave Songless, the other devices show it as offline until you open it again.

## Installing

**Windows: "Windows protected your PC".** The installer isn't signed, so SmartScreen asks. Check that the file came from [this repository's releases](https://github.com/yourShika/songless/releases), then **More info › Run anyway**.

**iPhone: Songless doesn't open any more ("Unable to verify", or it closes at once).** Apps signed with a free Apple ID run for 7 days. Refresh it in SideStore or AltStore, or install it again with Sideloadly over the old one. Your data stays.

**iPhone: "maximum number of apps".** A free Apple ID can have three sideloaded apps at a time. Remove one.

## Logs

| App | Where |
| --- | --- |
| iPhone | Settings › Diagnostics Log, with copy and share. A crash iOS reports is in there after the next start. |
| Windows | Settings › Diagnostics Log, or the file `%LOCALAPPDATA%\Songless\logs\songless.log` (paste the path into File Explorer). |
| Hub | Its console output; as a systemd service `journalctl --user -u songless-hub`, in Docker `docker compose logs hub`. Inside the Windows app it writes to the app's log. |

**Before you share a log**, read it and remove anything personal: your email address, account and device names, addresses in your network, and anything that looks like a token, cookie, pairing code or long random string. Songless never writes tokens or cookies to its logs on purpose and blanks what it recognizes, but check anyway. Share only the lines around the problem.

## Updating

- **iPhone:** SideStore shows new versions of the [source](../README.md#iphone); Songless also says so in its Settings. With Sideloadly or AltStore, install the new IPA over the old one. Keep the same Apple ID, or iOS installs a second, empty app.
- **Windows:** Settings › About Songless › Check for Updates, or install the newer MSI over the old one.
- **Hub:** replace the program files or rebuild the image, and keep its data folder.

Playlists, history, settings and sign-ins stay. Settings › Backup saves playlists, history and settings as a file first, if you want to be sure.

## Uninstalling

**iPhone:** sign out of your services in Settings first: iOS keeps an app's Keychain items after it is deleted. Then delete the app.

**Windows:** Settings › Apps › Installed apps › Songless › Uninstall. Your data stays in `%LOCALAPPDATA%\Songless` (playlists, history, downloads, settings, sign-ins, logs) for the next install; delete that folder to remove it too.

**Hub:** stop it and delete its data folder. Every paired device then needs a new pairing.
