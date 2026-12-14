# YouTube playback and your account

Why Songless plays YouTube Music songs without your Google account, what that means for "Sign in to confirm you're not a bot" and "Sign in to confirm your age", and what playing with the account would take. State of December 2026.

## How playback works today

`YouTubeStreamResolver` (Sources/YouTubeMusicKit/Playback) asks three InnerTube clients for a song, in order: `VISIONOS`, `ANDROID_VR` 1.60.19 and `IOS`. They are the clients that still hand out audio AVPlayer can play as it is: unciphered googlevideo URLs or an HLS manifest, with no PO token and no YouTube player JavaScript. The `/player` requests go out **without** your cookies (`player(videoId:profile:)`, `authenticated: false`), and to `www.youtube.com`, where `InnerTubeClient.post` never attaches them anyway.

Your sign-in (the Google pages in the in-app web view, saved as cookies in the Keychain, `YTMCredentials`) is used for music.youtube.com's own web client, `WEB_REMIX`: home, library, likes, playlists, history, the account switcher. Those requests carry the cookies and a `SAPISIDHASH` authorization header.

## Can playback use the account?

Not cleanly. Every InnerTube client that accepts cookies needs YouTube's player JavaScript to produce a playable URL, and none of the clients that work without it accept cookies.

From yt-dlp's client table (`yt_dlp/extractor/youtube/_base.py`, `INNERTUBE_CLIENTS`, master as of 2026-12-06):

| Client | Takes cookies | Needs player JS | PO token for direct (HTTPS/DASH) audio |
| --- | --- | --- | --- |
| `VISIONOS` | no | no | no |
| `ANDROID_VR` | no | no | listed as required, enforced only intermittently since 2026-07; yt-dlp's 1.65.10 is refused entirely since 2026-08-17 |
| `IOS`, `ANDROID` | no | no | required (HLS works without for VOD) |
| `WEB`, `WEB_SAFARI`, `MWEB` | yes | yes | required unless YouTube Premium |
| `WEB_REMIX` (music.youtube.com) | yes | yes | required unless YouTube Premium |
| `WEB_EMBEDDED_PLAYER` | yes | yes | required unless YouTube Premium |
| `WEB_CREATOR` | yes, sign-in required | yes | required unless YouTube Premium |
| `TVHTML5` (tv, tv_downgraded) | yes | yes | not listed as required |

"Needs player JS" means the formats come back with a `signatureCipher` and/or an `n` parameter that must be transformed by functions inside YouTube's `base.js`; without the transform the URL is refused or throttled. Even the web clients' HLS manifests (which `WEB_SAFARI` only returns to some signed-in sessions since 2026-07) carry an `n` challenge in their path (`_video.py`, `get_manifest_n_challenge`).

What yt-dlp itself does when it has cookies (`_video.py`, `_get_requested_clients`): it uses `_DEFAULT_AUTHED_CLIENTS = ('tv_downgraded', 'web')` (the same for Premium), adds `web_music` for music.youtube.com links, and drops every client that doesn't support cookies ("Skipping client … since it does not support cookies"). It solves the signature and `n` challenges by running YouTube's player JS in an external runtime (Deno by default, through its EJS solver scripts); "YouTube extraction without a JS runtime has been deprecated". Without a runtime and without cookies it falls back to `visionos` alone, which is what Songless does.

So the only signed-in route would be `TVHTML5` with cookies plus a player-JS challenge solver: download `base.js`, find the signature and `n` functions in it and run them (yt-dlp parses the script with a JavaScript parser to find them), for example in JavaScriptCore. Songless doesn't run any JavaScript today. Such a solver would be a large, fragile piece (YouTube changes `base.js` every few days and has repeatedly reshaped it to break solvers), and the TV client has had an experiment that puts DRM on every video for some accounts (yt-dlp issue #12563). It is not a bot-check bypass, since it does what the official player does, but it is not a small fallback either. That is why the "Use My YouTube Account for Playback" setting was not built. If it ever is, it belongs behind an off-by-default switch, only after the account-less clients refused, and never for bulk downloads.

## Would a signed-in request help?

- **"Sign in to confirm you're not a bot"**: usually yes. This refusal is given to guest sessions from networks YouTube distrusts, and the standard advice (yt-dlp, MeTube, Pinchflat) is to pass a signed-in session's cookies. A signed-in account has its own, higher limits (the yt-dlp wiki estimates about 300 videos or 1000 player requests an hour for a guest, about 2000 videos or 4000 requests an hour for an account). It is not a guarantee: the account then carries the reputation instead of the network.
- **"Sign in to confirm your age"**: only for an adult account whose age Google has verified. In the EU (and so in Germany), YouTube requires account age verification for age-restricted videos; for an unverified account the signed-in clients still answer with an age gate (yt-dlp: "This video is age-restricted and YouTube is requiring account age-verification", and it then tries `web_creator`, which needs a PO token).

## Risk to the Google account

yt-dlp's wiki warns that using your account with it means "you run the risk of it being banned", and recommends keeping the request rate and volume low (5 to 10 seconds between downloads) or using a throwaway account. Requests from an app that isn't an official client, carrying your cookies, are exactly what that warning is about: the account, not only the network, can be flagged, rate-limited or suspended, and that would hit YouTube, YouTube Music and possibly other Google services. Signed-in playback would at least be one request per song you actually listen to; bulk downloads of liked songs with the account are the case to avoid.

## What Songless does instead

- **Keep Played Songs** (Settings › Playback, 1 GB unless set otherwise; `PlayedSongs`, all apps): the audio of a YouTube Music song that was heard for half a minute stays in the app's cache, from the links it played from, so saving it asks YouTube's player nothing. Heard again, it plays from there; also during a bot check and offline. In a log of real listening, two of three plays were repeats. The songs not heard for the longest time make room, songs over 15 minutes aren't kept, 1 GB stays free on the disk, and nothing is saved from a Private Session or during the bot-check pause. Windows and Android save the next song whole while the current one plays (it opens from the file, so it's the only transfer) and the current one when the connection isn't metered; the iPhone saves the current one, over mobile data only with Download over Cellular. A kept file that doesn't play is deleted and the song streams again.
- When a song starts while you are signed in, its like and its lyrics are asked for with one request instead of two.
- **Play from SoundCloud Instead** (Settings › Playback, on by default): a YouTube Music song YouTube refuses (age-restricted, removed or blocked here, or the bot check) plays from SoundCloud when SoundCloud has the same recording and plays it in full. `SoundCloudStandIn` (Sources/SoundCloudKit/Playback) searches "artist title" signed out and takes only a sure match: same length within 10 s, same version words (no sped-up, slowed, live or remix copy), and either `SongMatching.score` (a clean label upload) or `SongMatching.Upload` (a fan's "Artist - Title [Free DL]") above its sure score; the artist's own upload wins over a re-upload. Go+ previews, blocked and protected (encrypted-only) uploads are skipped. The answer, a copy or none, is remembered a week per song. The toast says why ("From SoundCloud. Age-restricted on YouTube."), Now Playing says "Playing from SoundCloud instead of YouTube Music". `scripts/standin-probe` is a Python copy of the matching for trying it on real search results.
- After YouTube's bot check refused a song's stream (even with a fresh visitor id), and while Play from SoundCloud Instead is on, the player leaves YouTube alone for 5 minutes (`YouTubeBotCheck.skipsPlayer`): songs go straight to their SoundCloud copies. A song without one fails at once without a YouTube request, so the "stop after two bot-check failures" rule only applies while YouTube is really being asked; a stand-in that plays counts as a success.
- Downloads: an age-restricted or removed YouTube song saves its SoundCloud copy ("Downloaded from SoundCloud"). On the bot check downloads pause for an hour and don't move to SoundCloud in bulk.
- A song YouTube refuses with an age gate is reported as "Age-restricted on YouTube; Songless can't play those.", a removed one as "Not available on YouTube." (the clients' own answers follow in parentheses in the diagnostics log), instead of the raw client list.
- Settings › YouTube Music (Windows: Settings › Services) says that the account is used for the library, likes and playlists, and that signing in doesn't lift the bot check or age restrictions.
- A bot check stops the player after two refusals (without Play from SoundCloud Instead) and pauses downloads for an hour; the toast suggests waiting or switching between Wi-Fi and mobile data.
- Few requests once the bot check comes (`YouTubeBotCheck`, both platforms): the first client's refusal ends the round (the other clients aren't asked, the network is refused, not the client), a fresh visitor id is tried at most once per one-hour pause, and during the pause YouTube's player is asked for one song at a time, 3, 6, 12, 24 and then every 30 minutes after the last refusal, only for a song the listener plays. The first answer ends the pause. Background work never takes that try, waits the pause out without a request and doesn't count it as the song failing (a song not measured because of it is left alone until the pause is over, not for half an hour). Windows: the next song looked up ahead, Flow and Skip Silence measuring and downloads run inside `YouTubeBotCheck.Background()`; Canvas checks `IsPaused`. iPhone: the next song looked up ahead and Flow measuring run with the task local `YouTubeBotCheck.background`; downloads and Canvas check `isPaused` (Skip Silence asks YouTube nothing there). Reduce Vocals, the equalizer and Flow ask for the direct file first: its bot check doesn't start the pause, the plain lookup right after it does (after its one fresh-visitor try).
- Few requests before it comes (`YouTubeRequests`, both platforms). It counts every request and writes the number to the log every ten minutes. What no song needs to play has a budget: Canvas, and the beats of songs that are only shown in a list, may each ask 12 times in ten minutes and 40 times an hour, not at all while 60 or more requests went out in the last ten minutes, and not for two hours after YouTube refused this network, even when songs play again. Downloads start at least 6 seconds apart.
- Nothing is asked twice after a restart (`YouTubeMemory`): the visitor id, the stream links that still hold (about six hours; the first use checks one with a 2-byte range request to the file server) and a running pause are kept in a file in the app's cache. An answer of YouTube's player is used again for an hour, so a song's stream, its plain file and a Canvas from the same video cost one request.
- Canvas asks YouTube little: only once a song has been on for 8 seconds (a saved clip shows at once), with one search per play (the next wording on a later play) and few player requests per lookup (the best candidate; when it's turned down, the next one is tried, at the latest on a later play; a video YouTube won't give, age-restricted or removed, counts as turned down, and a song whose video has nothing to cut rests 3 days; only a network failure or the bot check is tried again on the next play), the next song's Canvas only in the current song's last 30 seconds (iPhone; Windows doesn't look a Canvas up ahead), only for a song downloaded on its own (queued alone with nothing else waiting or running; in a batch none, not even the last; on the iPhone such a song gets its Canvas, kept with the download, when it plays), and on the iPhone's mobile data clips are cut from 720p instead of 1080p.

## Sources

- yt-dlp client table: https://github.com/yt-dlp/yt-dlp/blob/master/yt_dlp/extractor/youtube/_base.py
- yt-dlp client selection, age verification, manifest `n` challenge: https://github.com/yt-dlp/yt-dlp/blob/master/yt_dlp/extractor/youtube/_video.py
- yt-dlp wiki, YouTube (cookies, ban risk, rate limits, PO tokens): https://github.com/yt-dlp/yt-dlp/wiki/Extractors#youtube
- yt-dlp EJS (JavaScript runtime requirement): https://github.com/yt-dlp/yt-dlp/wiki/EJS
- TV client DRM experiment: https://github.com/yt-dlp/yt-dlp/issues/12563
- Cookies against the bot check, with the same account caution: https://github.com/alexta69/metube/issues/595, https://github.com/kieraneglin/pinchflat/wiki/YouTube-Cookies
