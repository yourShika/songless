# Spotify in Songless

How Songless signs in to Spotify on each app, how to make the Client ID it needs, and how Spotify songs play.

## A Client ID of your own

Spotify's Web API only takes sign-ins through a registered app, known by its Client ID. Make your own; it takes two minutes, once, and works for both apps:

1. Open the [Spotify Developer Dashboard](https://developer.spotify.com/dashboard), sign in and click **Create app**. Any name and description will do; tick **Web API**.
2. Add the **Redirect URIs** of the apps you use, exactly, and save:
   - iPhone: `openmusic://spotify-callback`
   - Windows: `http://127.0.0.1:43827/callback`
3. In the app's **Settings**, copy its **Client ID**. Songless never needs the client secret.
4. Under **User Management**, add the email address of every Spotify account that will sign in.

Apps in Spotify's development mode need an owner with Premium and allow up to 5 accounts. For them Spotify removed some endpoints in February 2026 (an artist's top songs, related artists, new releases); Songless builds those lists from searches instead.

### iPhone

Settings › Spotify › **Advanced**: turn on **Use my own Client ID**, paste it, set **Redirect** to the in-app sheet (`openmusic://spotify-callback`) and sign in again.

Without your own Client ID the iPhone app signs in with the public Client ID of Spotify's desktop client, as [librespot](https://github.com/librespot-org/librespot) and other open-source players do. It works without any setup, but the ID isn't Songless's: Spotify can refuse it at any time, and Songless can't wake the Spotify app with it (below).

### Windows

Settings › Services › Spotify: paste the Client ID and click **Sign In**. Spotify's page opens in your browser and hands the sign-in back to Songless on this PC (`127.0.0.1`). Windows has no built-in Client ID.

On every app the sign-in is OAuth with PKCE. The tokens stay on the device: in the Keychain on the iPhone, sealed with DPAPI on Windows, sealed with Android's key store on Android. They are never in a backup and never go to the hub.

## How Spotify songs play

Songless doesn't play Spotify's audio itself. It keeps the queue and plays each Spotify song through **Spotify Connect**: in the Spotify app on a device signed in to the same account. That needs Premium.

- **Spotify is closed:** Songless opens it with the song. On the iPhone Spotify comes to the front for a moment and hands back (this needs your own Client ID with `openmusic://spotify-callback`); on Windows Songless starts the Spotify app on this PC.
- **Spotify can't play** (no Premium, no device, offline): the same song plays from YouTube Music, matched by title, artist and length. Settings › Playback sets this. On Windows it has three choices: Spotify Connect, then YouTube Music; Spotify Connect only; always YouTube Music.
- Crossfade, Flow, the Equalizer, Skip Silence and downloads work on songs Songless plays itself. They don't touch a song the Spotify app plays, but do apply when it plays from YouTube Music.

More in [Troubleshooting](troubleshooting.md#spotify). The macOS app's extra way, playing through the Mac's Spotify app with Apple Events, is in [upstream/mac-app.md](upstream/mac-app.md#spotify-on-the-mac).
