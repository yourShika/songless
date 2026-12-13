# The local interface

Songless for Windows can tell other programs **on the same PC** what plays and take commands from them: a Stream Deck,
OBS, a hotkey tool, your own scripts. It is off until you switch it on in **Settings › Stream Deck & OBS**.

- It listens on `127.0.0.1` only (port 7845 unless you change it). Nothing on your network or the internet reaches it.
- Every request needs a key (in the links it is called `token`). The **control key** can do everything. The **view key** can
  only look; the overlay uses it. Both are in Settings, and **New Keys…** makes the old ones worthless at once.
- Web pages can't use it, even with a key: a request with another site's `Origin`, or for another host name than
  `127.0.0.1:<port>` or `localhost:<port>`, is refused, and no answer may be read by another site.
- During a Private Session the view key and the text files get no song, also when only a device this PC plays in sync with
  is in one. The control key still gets it; its `"private"` is this PC's own Private Session, the one the `private` command
  switches.
- It is about the music on this PC. Playback on another device of your hub isn't shown or controlled here.

A link with the control key lets anyone on this PC control Songless, so keep it out of your stream and your screenshots.

## Stream Deck

In the Stream Deck app, put the action **System › Website** on a button, paste a link and switch on **GET request in
background**, so no browser opens. Settings › Stream Deck & OBS makes these links with your port and key and copies them:

| Button | Link |
|---|---|
| Play or pause | `http://127.0.0.1:7845/api/command/toggle?token=KEY` |
| Next song | `http://127.0.0.1:7845/api/command/next?token=KEY` |
| Like, or take it back | `http://127.0.0.1:7845/api/command/like?on=toggle&token=KEY` |
| Louder by 5 | `http://127.0.0.1:7845/api/command/volume?by=5&token=KEY` |
| Mute | `http://127.0.0.1:7845/api/command/mute?token=KEY` |
| Back 10 seconds | `http://127.0.0.1:7845/api/command/seek?by=-10&token=KEY` |
| Shuffle your liked songs | `http://127.0.0.1:7845/api/command/liked?shuffle=1&token=KEY` |
| A playlist | `http://127.0.0.1:7845/api/command/playlist?name=Road%20Trip&shuffle=1&token=KEY` |
| Sleep timer, 30 minutes | `http://127.0.0.1:7845/api/command/sleep?minutes=30&token=KEY` |

Without the local interface, a `songless://` link in the same action works too (Settings › Shortcuts & Links lists them);
those need no key, but know no seeking, muting or volume steps.

## Commands

`GET` or `POST /api/command/<name>?<parameters>`, with the control key. A `POST /api/command` with JSON does the same:
`{"command": "volume", "level": 40}`.

| Command | What it does |
|---|---|
| `toggle` (`playpause`), `play`, `resume`, `pause` | Play or pause |
| `next`, `previous` (`back`) | Skip |
| `seek?seconds=90`, `seek?by=-10` | Go to a position, or forward and back |
| `volume?level=40`, `volume?by=5` | Volume, 0 to 100 |
| `mute`, `mute?on=1`, `mute?on=0` | Mute (without `on`: switch over); unmuting brings the volume back |
| `like`, `like?on=0`, `like?on=toggle` | Like the song, take it back, or switch over |
| `shuffle`, `shuffle?on=1`, `shuffle?on=0` | Shuffle |
| `repeat`, `repeat?mode=off`, `all` or `one` | Repeat (without `mode`: the next one) |
| `flow`, `flow?on=1`, `flow?on=0` | Flow |
| `private`, `private?on=1`, `private?on=0` | Private Session |
| `sleep?minutes=30`, `sleep?end=song`, `sleep?minutes=0` | Sleep timer: minutes, at the end of the song, off |
| `radio` | The radio of the song that's playing |
| `liked`, `liked?shuffle=1` | Your liked songs |
| `downloads`, `downloads?shuffle=1` | Your downloads |
| `playlist?name=Road%20Trip` | A Songless playlist (`&shuffle=1` shuffles) |
| `mix?name=Discover%20Weekly&service=spotify` | A playlist or mix of one service (`spotify`, `youtube`, `soundcloud`) |
| `play?q=Blinding%20Lights` | Plays the best match |
| `search?q=Daft%20Punk` | Opens Search in the window |
| `open?url=…` | Opens a Spotify, YouTube or SoundCloud link in the window |

The answer is `{"ok": true, "error": null, "id": null, "type": "result"}`. `ok` means Songless took the command; what has
to be loaded first (a playlist, a search) starts a moment later.

| Status | Meaning |
|---|---|
| 400 | A parameter is missing or wrong |
| 401 | No key, or a wrong one |
| 403 | The view key sent a command, or the request came from a web page or for another host |
| 404 | No such command or page (for `/api/cover`: no cover) |
| 409 | Not possible right now, such as a like with nothing playing |

## Status

`GET /api/status` with either key. Send it as `Authorization: Bearer KEY` where you can, or as `?token=KEY`.

```json
{
  "type": "status", "app": "Songless", "version": "1.2.1", "api": 1,
  "state": "playing", "playing": true, "private": false,
  "track": {
    "id": "spotify:4uLU6hMCjMI75M1A2tKUQC", "title": "Song", "artist": "Artist", "album": "Album", "service": "spotify",
    "duration": 213.5, "cover": "https://…", "url": "https://open.spotify.com/track/…"
  },
  "position": 42.17, "duration": 213.5, "at": 1797000000000, "rate": 1,
  "volume": 40, "muted": false, "liked": true,
  "shuffle": "off", "repeat": "all", "flow": false,
  "sleep": {"atEnd": false, "until": 1797001800000},
  "color": "#7ecec8",
  "next": [{"id": "…", "title": "…", "artist": "…"}]
}
```

- `state` is `playing`, `loading`, `paused` or `stopped` (nothing loaded; `track` is null).
- `position` and `duration` are seconds. `at` is when the position was right, in Unix milliseconds; while `playing` count on
  from there, `rate` seconds for every second (1 unless the song plays at another tempo).
- `liked` is null when nobody is signed in to the song's service. `shuffle` can also be `discover`. `sleep` is null while
  no sleep timer runs.
- `cover` is the picture on its service's server and can be null. `next` has up to five songs, with the same fields as
  `track`.

`GET /api/cover` is the current cover as a PNG, 640 pixels wide.

More fields may come. `api` rises only when one goes away or changes its meaning.

## WebSocket

`ws://127.0.0.1:7845/api/ws?token=KEY` sends the status at once, then whenever something changes, and every five seconds
while music plays. With the control key it also takes commands as text: `{"command": "next", "id": "1"}`, answered with
`{"type": "result", "ok": true, "error": null, "id": "1"}`. Tell the two apart by `type`.

```js
const ws = new WebSocket('ws://127.0.0.1:7845/api/ws?token=KEY'); // in Node.js; a web page is refused
ws.onmessage = e => {
  const m = JSON.parse(e.data);
  if (m.type === 'status' && m.track) console.log(`${m.track.title} – ${m.track.artist}`);
};
```

In PowerShell:

```powershell
$key = 'KEY'
Invoke-RestMethod http://127.0.0.1:7845/api/status -Headers @{ Authorization = "Bearer $key" }
Invoke-RestMethod -Method Post 'http://127.0.0.1:7845/api/command/volume?level=30' -Headers @{ Authorization = "Bearer $key" }
```

## Overlay for OBS

Settings › Stream Deck & OBS puts the overlay together and copies its link. In OBS add a **Browser** source, paste the link
and enter the width and height Settings names. The background is see-through.

`http://127.0.0.1:7845/overlay?look=bar&next=1#token=VIEWKEY`

| Parameter | Values |
|---|---|
| `look` | `card`, `bar` (the full width), `minimal` (text only), `cover` (a big cover) |
| `theme` | `dark`, `light` |
| `align`, `position` | `left`, `center`, `right`; `top`, `middle`, `bottom` |
| `progress`, `times`, `cover` | `0` takes the part away |
| `next` | `1` shows the next song |
| `hidepaused` | `1` hides everything while paused |
| `scale` | `0.5` to `4` |
| `accent` | A color for the progress bar, `FF8800`; else the cover's |

The key stands after the `#`, which a browser doesn't send along. The overlay waits for Songless: it doesn't matter which of
the two starts first. It asks for nothing outside this PC.

## Text and cover files

**Text and Cover Files** in the same place writes `song.txt` ("Title – Artist"), `title.txt`, `artist.txt`, `album.txt`
and `cover.png` into a folder named `Songless` inside the folder you choose, for OBS text ("Read from file") and image
sources; your own files stay as they are. It works without the local interface. When nothing is loaded, during a Private
Session and after quitting, the text files are empty and the cover is see-through. **Empty While Paused** does the same
for a pause.
