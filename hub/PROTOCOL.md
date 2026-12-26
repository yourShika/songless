# Songless Hub protocol, version 1

This is the contract between the hub (`hub/src/Songless.Hub`) and every Songless client: the C# client library
(`hub/src/Songless.Hub.Client`, used by the Windows app) and the Swift client for the iPhone app, which is to be written
from this page. Where this page and the code disagree, the code is wrong; the message types and constants are in
`hub/src/Songless.Hub.Protocol/HubProtocol.cs` and `Messages.cs`.

The hub is a relay. It knows which devices are paired, which are online, what each one says it is playing, and it routes
remote commands between them. It talks to no third party. Devices are paired with a code, or sign in to an account that
exists only on this hub ("Songless Server", section 4a).

## 1. Conventions

- JSON in UTF-8. Field names are camelCase. A field that has no value is **left out** (never `null`), except where this
  page shows `null` explicitly (`state` in `state.changed`, `deviceId` in `active.changed`).
- **Readers ignore fields they don't know**, and clients ignore message types they don't know. This is how the protocol
  grows within version 1: new optional fields and new hub-to-client message types may appear at any time.
- Times are Unix milliseconds (`Int64`) on the **hub's clock** ("hub time"). Durations and positions are milliseconds.
- Ids (`deviceId`, `commandId`, `transferId`, hub id) are opaque strings. Today they are lowercase hex with a prefix;
  don't parse them.
- Enumerated strings (`kind`, `provider`, `reason`) may gain values. Treat an unknown one as "other"/generic.

## 2. Transport and endpoints

One TCP port at home, default **7843**, plain HTTP or HTTPS (see 3).

| Method | Path | Auth | Purpose |
| --- | --- | --- | --- |
| `GET` | `/v1/info` | none | Hub id, name, version, protocols, TLS pin |
| `POST` | `/v1/pair` | pairing code | Exchange a one-time code for a device token |
| `GET` | `/v1/login` | none | `204`: a hub that knows signing in (4a) |
| `POST` | `/v1/login` | name and password | Exchange them for a device token (4a) |
| `GET` (upgrade) | `/v1/ws` | device token in `hello` | The WebSocket session (everything else) |
| `GET` | `/healthz` | none | `ok` |
| `POST` | `/v1/admin/pairing-code` | admin key, loopback only | Make a pairing code (the CLI) |
| `GET` / `DELETE` | `/v1/admin/devices[/{id}]` | admin key, loopback only | List / remove devices (the CLI) |
| `GET` / `POST` / `PUT` / `DELETE` | `/v1/admin/accounts[/{name}[/password\|logout\|unlock]]` | admin key, loopback only | The account (the CLI) |
| `POST` | `/v1/admin/backup` | admin key, loopback only | Back up now (the CLI) |
| `GET` | `/v1/admin/status` | admin key, loopback only | What `info` shows (the CLI) |

**The internet port** (default 7844) is a second one, open only when the hub has an internet address (`--internet-url`). It
speaks plain HTTP for a proxy beside the hub that ends TLS, and knows two paths: `/v1/login` and `/v1/ws`. Everything else,
`/v1/info` and `/v1/pair` too, and every request without `X-Forwarded-Proto: https`, gets the same empty `404`. It believes no
`X-Forwarded-For`. Which port a connection came through decides what it may do (section 5), never a header.

The WebSocket URL is the hub URL with `ws`/`wss` instead of `http`/`https` and the path `/v1/ws`, for example
`wss://hub.tailnet.ts.net/v1/ws` or `ws://192.168.1.20:7843/v1/ws`. A plain `GET /v1/ws` answers `426`.

The version is in the path (`/v1/…`) and in `hello.protocol`. A future incompatible version gets new paths; a hub may
serve several. `GET /v1/info` lists them in `protocols`.

### `GET /v1/info`

```json
{"id":"0123456789abcdef0123456789abcdef","name":"Songless Hub (living-room)","version":"0.1.0","protocols":[1],"tls":true,"fingerprint":"TqPXI0V6+Umw+12BEk3eGBbYpbu0WNtEFSWYl1aBSqo="}
```

`signIn` (optional) says whether the hub has an account; missing, it is an older hub that can't sign anyone in.

`tls` and `fingerprint` describe the hub's **own** TLS. Behind a reverse proxy the hub itself speaks plain HTTP, so `tls`
is `false` there even though the client uses `https`.

## 3. TLS and what an iPhone can trust

The hub can run three ways. All three use the same protocol; only the URL scheme and the trust check differ.

| Setup | URL | How the client trusts it |
| --- | --- | --- |
| **Behind Tailscale Serve or a reverse proxy** (recommended) | `https://name.tailnet.ts.net` | Normal system trust. The proxy's certificate is publicly trusted (Let's Encrypt via Tailscale or Caddy). No pin. |
| **Self-signed** (`--tls self-signed`) | `https://192.168.1.5:7843` | **Pin**: the hub made an ECDSA P-256 certificate on first run; the client accepts exactly that public key and nothing else (no chain, no host-name check). |
| **Plain HTTP on the LAN** (`--tls none`, the default) | `http://192.168.1.5:7843` | Nothing: anyone on the network can read the token. Only on a network you trust. |

A hub with an internet address (`--internet-url`) has that one besides: always `https`, always normal system trust, **never
the pin**, also when the name is a Tailscale Funnel one (`*.ts.net`).

**The pin** is `base64(SHA-256(SubjectPublicKeyInfo DER))` of the hub's certificate, as in HPKP's `pin-sha256`. The
self-signed key never changes: the certificate is renewed with the same key 30 days before it expires (validity 825
days, within Apple's limit), so a pin stays valid for the life of the data directory. People compare the first 8 bytes in
hex, `4EA3 D723 457A F949` (`Fingerprints.Short`).

Computing the pin in Swift for a P-256 key (the hub's own certificate is always P-256):

```swift
// In URLSessionDelegate.urlSession(_:didReceive:completionHandler:), authenticationMethod == NSURLAuthenticationMethodServerTrust
let trust = challenge.protectionSpace.serverTrust!
let leaf = (SecTrustCopyCertificateChain(trust) as! [SecCertificate])[0]
let key = SecCertificateCopyKey(leaf)!
let raw = SecKeyCopyExternalRepresentation(key, nil)! as Data          // 04 || X || Y, 65 bytes
let header = Data([0x30,0x59,0x30,0x13,0x06,0x07,0x2a,0x86,0x48,0xce,0x3d,0x02,0x01,
                   0x06,0x08,0x2a,0x86,0x48,0xce,0x3d,0x03,0x01,0x07,0x03,0x42,0x00])
let pin = Data(SHA256.hash(data: header + raw)).base64EncodedString()
if pin == storedPin { completionHandler(.useCredential, URLCredential(trust: trust)) }
else { completionHandler(.cancelAuthenticationChallenge, nil) }
```

Use the same delegate for the pairing request and for the `URLSessionWebSocketTask`. With no stored pin (proxy setup),
call `completionHandler(.performDefaultHandling, nil)`. `ProtocolTests.The_pin_is_what_the_swift_recipe_computes_from_the_raw_p256_key`
checks this recipe against the hub's code.

App Transport Security on the iPhone:
- `https` with a publicly trusted certificate (Tailscale Serve, Caddy): nothing to add.
- `https` with a self-signed certificate and the pin check above: the custom trust decision replaces the system's. The
  hub's certificate meets ATS's other requirements (TLS 1.2+ with forward secrecy, ECDSA P-256, SHA-256 signature).
- `http`/`ws` to a LAN address: needs `NSAppTransportSecurity` → `NSAllowsLocalNetworking = YES` (covers `.local` names
  and local addresses). Never add `NSAllowsArbitraryLoads`.
- Any LAN access (and Bonjour) on iOS 14+ needs `NSLocalNetworkUsageDescription`, and browsing needs
  `NSBonjourServices = ["_songless._tcp"]`. Over Tailscale the hub is not "local network".

## 4. Pairing

A device becomes a member of the hub by redeeming a **pairing code** once and receives its own **device token**, which it
presents on every connection. No account is needed. A hub that has one also takes a sign-in (4a), with the same result.

1. Someone makes a code: the hub's log shows one whenever no device is paired yet (a fresh one every 5 minutes); the CLI
   `Songless.Hub.Server pair` makes one; any paired device can ask with `pairing.create` (and show it, ideally as a QR
   code of the pairing link).
2. The new device sends the code with `POST /v1/pair`.
3. The hub answers with the device id and token. The token is shown only this once; the hub stores only
   `HMAC-SHA256(hub secret, token)`.

A code is **8 digits**, displayed `1234 5678` (spaces and dashes are ignored on input), valid for **5 minutes**, usable
**once**. At most 5 codes are valid at a time.

### Pairing link (QR code)

```
songless://pair?hub=<url>&code=<8 digits>&fp=<pin>&name=<hub name>
```

All values percent-encoded. `hub` is the hub's base URL (`https://192.168.1.20:7843`), `fp` is present only when the
hub terminates TLS itself, `name` is for display. A link carries everything needed to pair **securely**: a client that
pairs from a link must pin `fp` from the start and never ask the user to compare fingerprints. Example:

```
songless://pair?hub=https%3A%2F%2F192.168.1.20%3A7843&code=12345678&fp=TqPXI0V6%2BUmw%2B12BEk3eGBbYpbu0WNtEFSWYl1aBSqo%3D&name=Songless%20Hub
```

A link can come from anywhere (a web page, a message, a QR code someone else shows), so a client never pairs from one
by itself: it shows where the link leads (the hub's address, its `name` and short fingerprint when present) and, when
the device is already paired, which pairing it replaces, and pairs only when the user confirms. The Songless apps do
this for links that open the app, scanned QR codes and pasted links alike.

Typed by hand instead (address + code), a client facing a self-signed hub first reads the certificate's pin (connect,
accept any certificate, compute the pin, send nothing), shows `Fingerprints.Short` of it ("4EA3 D723 457A F949") and asks
the user to check it against the hub's console or the device that made the code, and only then sends the code with that
pin enforced. mDNS results (section 14) may carry the pin as a hint; they are not authenticated.

### `POST /v1/pair`

Request (`Content-Type: application/json`, at most 64 KB):

```json
{"code":"12345678","device":{"name":"Riley's iPhone","kind":"iphone","model":"iPhone17,1","appVersion":"1.4.0"}}
```

| Field | Rules |
| --- | --- |
| `code` | The 8 digits; spaces and dashes ignored |
| `device.name` | 1–64 characters after trimming, no control characters |
| `device.kind` | `iphone`, `ipad`, `mac`, `pc`, `android` or `other` (a short word; unknown words are kept as given) |
| `device.model`, `device.appVersion` | Optional, ≤ 64 characters |

Answers:

| Status | Body |
| --- | --- |
| `200` | `{"deviceId":"d1e1…","token":"slh1_…","hub":{"id":"0123…","name":"Songless Hub (living-room)","version":"0.1.0"}}` |
| `400` | `{"error":{"code":"badRequest","message":"name must be 1–64 characters"}}` |
| `403` | `{"error":{"code":"invalidCode","message":"the code is wrong or has expired"}}` |
| `409` | `{"error":{"code":"tooManyDevices",…}}` (64 devices per hub) |
| `429` | `{"error":{"code":"rateLimited","message":"too many attempts","retryAfterMs":42000}}` and a `Retry-After` header in seconds |

The token is `slh1_` followed by 43 base64url characters (256 random bits). Store it like a password (iOS: Keychain,
`kSecAttrAccessibleAfterFirstUnlock`; Windows: Credential Locker or DPAPI), together with the hub URL, the device id and
the pin.

Limits on guessing (all in the hub's memory):
- One source address may fail 5 times a minute; then it gets `429` without its code being looked at.
- Every wrong attempt counts against every valid code; a code that collected 10 wrong attempts is withdrawn. So one code
  is guessed with probability at most 10 in 10^8.
- More than 30 wrong attempts within 10 minutes from anywhere lock pairing for 10 minutes.

Behind a reverse proxy the source address is taken from `X-Forwarded-For`, trusted only from loopback and from proxies
given with `--trusted-proxy`.

## 4a. Signing in (Songless Server)

A hub may have **one account**: a name and a password that its owner made with `user add` on the hub's machine. It exists
only on that hub. Signing in is a second way to become a device and ends with the same `slh1_…` token as pairing; nothing
after that differs, except the wording in the apps. A hub without an account refuses every sign-in.

### `GET /v1/login`

`204` without a body, on both ports. A client asks before it sends a password, so a mistyped address never gets one.

### `POST /v1/login`

At most 4 KiB. The answer carries `Cache-Control: no-store`.

```json
{"name":"anna","password":"…","device":{"name":"Phone","kind":"iphone","model":"iPhone17,1","appVersion":"1.4.0","installId":"0123456789abcdef0123456789abcdef"}}
```

`name` is trimmed and lowercased by the hub. `device` is as in `POST /v1/pair`, with `installId` (optional, 16–64 characters
`[0-9a-zA-Z-]`): a random id the app makes once per installation and also sends in every `hello`. A device with the same
`installId` is the same device: it keeps its id and name and gets a new token, the old one is void. A connection it still has
open stays open until its new `hello` replaces it with `4409`.

```json
{"deviceId":"d1e1…","token":"slh1_…","hub":{"id":"0123…","name":"Songless Server","version":"0.2.0"},
 "internet":true,"access":"library","home":{"url":"https://192.168.1.10:7843","fingerprint":"TqPX…"},
 "awayUrls":["https://100.101.102.103:7843"],"internetUrl":"https://songless.example.org"}
```

| Field | Meaning |
| --- | --- |
| `internet` | `true` when the request came through the internet port, else left out |
| `access` | `library`: a connection through this port only syncs (section 5). Left out: everything |
| `home` | Only through the internet port: the hub's address at home and its pin. Sent only when both are there and the address is `https`; clients ignore any other. Otherwise an app that signed in over a valid certificate would send its token in plain text to whatever has that private address in a foreign Wi-Fi |
| `awayUrls`, `internetUrl` | As in `welcome` |

| Status | `error.code` | When |
| --- | --- | --- |
| `400` | `badRequest` | Not JSON, a field is missing or outside its limits, a password over 128 characters |
| `403` | `invalidCredentials` | Wrong name or password, **also when there is no account at all**: always the same message, after the same time |
| `403` | `insecureAddress` | Home port only: plain `http` from anywhere but loopback |
| `409` | `tooManyDevices` | The password was right, but this would be the 65th device |
| `413` | none | The body is too large |
| `429` | `rateLimited` | With `retryAfterMs` and `Retry-After` |

A client sends a password only over `https` (or to loopback), and to a pinned hub only after the listener confirmed the
fingerprint. It keeps the password nowhere.

Limits on guessing, in the hub's memory and **counted apart for home and the internet**, so an attack from outside never
blocks signing in at home, and never a device that has its token:
- per name (known or not, alike): 5 wrong ones are free, then the next has to wait 30 s, 1, 2, 4, 8 and from then on 15
  minutes. A try during the wait isn't looked at and doesn't lengthen it. Forgotten after 24 h or by a right password.
- from the internet, together: 60 wrong ones in 10 minutes refuse every sign-in from there until they are fewer.
- at home, per address: 20 in 10 minutes.
- one password is checked at a time for each door, and only a few wait (4 at home, 8 from the internet); more get `429` with
  one second, which doesn't count.

## 5. The WebSocket session

### Envelope

Every message in both directions is one text frame holding one JSON object:

```json
{"type":"command.send","id":"r12","data":{ … }}
{"type":"ok","re":"r12","data":{ … }}
```

| Field | Meaning |
| --- | --- |
| `type` | The message type (sections 6 and 7) |
| `id` | Set by the sender of a **request** that wants a reply. Any string up to 64 characters, unique among the sender's open requests. |
| `re` | Set on a reply: the `id` it answers |
| `data` | The payload object; left out when empty |

Rules:
- A client message **with** an `id` gets exactly one reply: `ok` (with `data` depending on the request) or `error`.
  A message **without** `id` gets no `ok`, but it can still get an `error` without `re`.
- Replies may come out of order: `command.send` and `transfer` reply only when the other device has answered.
- The hub sends `error` without `re` for problems it can't tie to a request.
- Binary frames are a protocol error. Text frames may be fragmented; a whole message is at most 1 MiB.

### Opening

1. Connect to `/v1/ws`.
2. Send `hello` within **10 seconds** (5 through the internet port, at most 16 KiB there), before anything else.
3. The hub answers `welcome` (with `re` = the hello's `id`) carrying a full **snapshot**, or an `error` and a close.
4. After every `welcome`, the client **replaces** everything it knew about the hub with the snapshot and then publishes
   its own state again (`state.publish`, or `state.clear` if nothing is loaded). The hub keeps playback in memory only, so
   after a hub restart this is how it learns it again.

```json
→ {"type":"hello","id":"hello","data":{"token":"slh1_…","protocol":1,"device":{"kind":"iphone","model":"iPhone17,1","appVersion":"1.4.0",
     "commands":["setShuffle","setRepeat","like","queueNext","queueAdd","playIndex","queueRemove"]}}}
← {"type":"welcome","re":"hello","data":{"protocol":1,"deviceId":"d1e1…","hub":{"id":"0123…","name":"Songless Hub (living-room)","version":"0.1.0"},
     "serverTime":1765396800000,"heartbeatSeconds":15,"presenceTimeoutSeconds":45,
     "snapshot":{"devices":[{"id":"d1e1…","name":"Riley's iPhone","kind":"iphone","model":"iPhone17,1","appVersion":"1.4.0","online":true,"lastSeenAt":1765396800000,"pairedAt":1765300000000},
                            {"id":"9e41…","name":"Desktop","kind":"pc","online":true,"lastSeenAt":1765396790000,"pairedAt":1765300100000}],
                 "states":[{"deviceId":"9e41…","state":{"track":{…},"positionMs":133000,"positionAt":1765396795000,"isPlaying":true,"volume":0.5,"updatedAt":1765396795000}}],
                 "activeDeviceId":"9e41…"}}}
```

`hello.device` is optional; when present, its `kind`, `model` and `appVersion` update the stored device (the name changes
only with `device.rename`), and its `installId` is kept, so signing in later from a paired device reuses its entry (4a; an
invalid one is ignored here). If the same device is already connected, the older connection is closed with `4409`.

`hello.device.commands` announces the commands beyond the first seven (section 8) this app runs. The hub keeps it with the
connection and shows it to the others as `DeviceView.commands`; a hello without it announces none. A hub that is older
than this field leaves it out, so its clients offer none of them and everything works as before.

### Away from home (`welcome.awayUrls`)

`welcome.awayUrls` (optional, an array of base URLs) names where the hub answers away from home: its addresses in a
Tailscale network (100.64.0.0/10, fd7a:115c:a1e0::/48) with its scheme and port, or what its owner named with
`--away-url` (a hub in a container doesn't see the machine's Tailscale address). Hubs outside a tailnet and older hubs
leave it out. A client keeps the first usable one with its credentials (`awayUrl`) and, when the hub doesn't answer,
tries its addresses in turn: where it was found, what it was paired with, then this one. The pinned key still decides
whether it is the right hub, so any address is safe to try.

Tailscale's addresses and its MagicDNS names (`*.ts.net`) count as the own network, like the LAN: plain `http` is
allowed there, and what waits for the own network (song files, the whole library at once) goes through it.

### From the internet (`welcome.internetUrl`, `access`, `home`)

Four optional fields, with the meaning of section 4a: `internetUrl`, `internet`, `access`, `home`. `internetUrl` and
`awayUrls` go out through both ports, so a device learns the internet address at home.

A connection with `access: "library"` **only syncs**:
- `features` is exactly `["library","pages"]`. The snapshot lists every device with `online: false` and without `commands`, no states
  and no active device.
- It may send `ping`, `library.sync`, `library.put`, and `device.rename` and `device.remove` **of itself**. `state.publish` and
  `state.clear` are answered `ok` and thrown away. Everything else gets `libraryOnly`; the connection stays open.
- It receives only replies, `library.changed`, `library.coming` and `revoked`.
- For the others the device stays `online: false`, with `syncing: true` in its `DeviceView`, so nobody offers it for playback.
  A device that played at home and comes back through the internet counts as gone there.

The hub's owner can allow more with `--internet-control`: then `access` is left out and `features` is
`["library","pages","sync"]`.
What stays at home anyway gets `homeOnly`: `pairing.create`, `party.*`, `song.*`, and renaming or removing any device but
itself. A `song.ask` for such a device gets `targetOffline`, and its `songFile` and `pack` commands aren't shown.

What a client does with the addresses (`HubCredentials`; shared cases in
`Tests/SonglessLogicTests/Fixtures/server-sign-in.json`):
- It keeps `internetUrl` when it is `https`, apart from `awayUrls`, and tries it **last**: found, paired, away, internet. While
  it has one, the others get 3 s to connect.
- The pin is for the hub's own certificate only. The internet address is always checked by the system's trust, never by the pin.
- From a `welcome` over the internet address with a valid `home` it takes the pin and the address at home.
- A `welcome` over the internet address from a hub with another `id` is dropped before anything is taken or sent: the name on
  the internet belongs to the tunnel's operator, not to the hub's owner.
- Over the internet address nothing counts as the own network, whatever its name says (a `*.ts.net` name may be Tailscale
  Funnel): song files and the whole library's measurements wait for home.
- It goes back by itself: 10 s after such a `welcome`, then every 5 minutes, and when the network changes, it asks the
  other addresses for `/v1/info` (no token) and moves to the one that answers with the hub's `id`.

### Clock

`welcome.serverTime` and each `ping` reply carry hub time. Keep an offset `hubNow = localNow + offset`; refresh it from
pings, preferring the fastest round trips (`offset = serverTime + rtt/2 − localReceiveTime`). All anchors are on hub time.

## 6. Data shapes

### `Track`

| Field | Type | |
| --- | --- | --- |
| `id` | string, 1–256 | The provider's own id (YouTube `videoId`, Spotify track id, SoundCloud id) |
| `provider` | string | `youtubeMusic`, `spotify`, `soundcloud`, `local` (a file of the listener's own; its id is 40 hex digits made from the sound, never a path or a name) (more may come) |
| `title` | string, ≤ 500 | |
| `artists` | `[{ "name": string, "id"?: string }]`, ≤ 20 | Same shape as OpenMusicCore's `ArtistRef` |
| `album` | `{ "title": string, "id"?: string }`? | Same shape as `AlbumRef` |
| `artworkUrl` | string? | Absolute `https`/`http` URL, ≤ 2048. Pick a rendition of about 600 px. |
| `durationMs` | int? | |
| `extra` | `{ string: string }`?, ≤ 16 entries | What the provider needs to play it (Spotify `uri`, YouTube `setVideoId`, …) |
| `origin` | string?, ≤ 32 | Only for a song in a queue (since 2026-12-24): what the entry is on the device that sent it. `playlist`: of a playlist (the listener's own, a service's, the liked songs), `pick`: Autoplay or Shuffle & Discover brought it, `listener`: queued by hand |

From the Swift `Track`: `id` = `providerID`, `durationMs` = `duration × 1000`, `artworkUrl` = `artwork?.url(minPixels: 600)`.

Over a limit the hub **cuts** a track instead of refusing the message it is in (since 2026-12-20; before, one song with 21
artists made the whole state or queue `badRequest`): the first 20 artists, titles and names cut to 500 (never inside a
character), an artist or album id over 256, an `artworkUrl` over 2048 and an `origin` over 32 left out, `extra` without invalid entries and
then the first 16 by key (ordinal). The `id` is never cut, it would name another song: an `id` over 256 is still
`badRequest`. Clients cut the same way before sending, so an older hub takes their songs too (`TrackLimits.Fit`,
`HubTrack.withinLimits()`, shared cases in `Tests/SonglessLogicTests/Fixtures/hub-track-limits.json`). An `artworkUrl`
that isn't `http`/`https` is still refused.

`origin` lets the device that takes a queue over (`playTrack`, `sync`, a queue followed as in 9a) know that a playlist
plays: while it repeats (`repeat: "all"`), nothing but its songs and the queued ones play, so that device adds no songs of
its own and drops the picks. Missing (an older app, an older hub, which leaves it out) or unknown, the entry counts as
something else and Autoplay and Shuffle & Discover work as ever.

### `PlaybackState`

| Field | Type | |
| --- | --- | --- |
| `track` | `Track`? | Missing: nothing loaded (prefer `state.clear`) |
| `positionMs` | int ≥ 0 | Position at `positionAt` |
| `positionAt` | int? | Hub time at which `positionMs` was true. The client may set it (`hubNow` at the moment it read the position); the hub clamps it into `[now − 10 s, now]` and fills in `now` when missing. |
| `isPlaying` | bool | `true` only while the song sounds (or waits for data in the middle of it). A device that still loads a song says `false`, even when it will play it, and says `loading` instead. |
| `loading` | bool? | `true`: the device loads the song to play it as soon as it can (since 2026-12-21). `false`: it doesn't, it plays or stands paused there, also at a song it moved on to without playing it (the sleep timer's "after this song"). Remotes show a device that loads as playing (`RemotePlaying`), for at most 15 s. Missing: an older app, or a state passed on by an older hub; then the others guess the load from the song having changed while the device played, which takes a stop after this song for a load too. A device that goes offline while loading gets `loading: false` from the hub, as `isPlaying`. |
| `rate` | number 0.25…4? | How fast the position moves while playing, when the song plays at another tempo: the one set for it (Tempo & Pitch), or for the moment the one a Flow transition plays it at (a bend towards the last song's beat, which a song may keep until it ends). Missing: 1. A device that doesn't know it is corrected by the next publish. |
| `volume` | number 0…1? | |
| `shuffle` | bool? | |
| `repeat` | `off` \| `all` \| `one`? | |
| `queue` | `QueueSnapshot`? | Optional; needed for a transfer to carry the queue |
| `liked` | bool? | Whether the track is liked on the device. Missing when it can't like it (not signed in to the service), or from an older app |
| `offered` | bool? | `true`: the device paused because its screen was locked and offers its playback to the others, who may show "Continue from …" until it plays again or takes the offer back |
| `playedAt` | int? | When the listener last used the device for playback (section 9a). The hub makes it `now` while `isPlaying` and never takes a later time than `now`. Missing: an older app, or a Private Session |
| `updatedAt` | int | Set by the hub |

**Live position** while playing: `min(durationMs, positionMs + max(0, hubNow − positionAt) × rate)`; while paused,
`positionMs`.
Publish on changes (track, play/pause, loading, seek, tempo or `rate`, volume, queue), not as a stream of ticks; a playing device need not
publish while nothing changes.

### `QueueSnapshot`

`{ "tracks": [Track], "index": int, "total"?: int, "start"?: int }`: a window of the queue with `tracks[index]` the
current track (`index` 0 when `tracks` is empty), at most 500 tracks; `total` is the length of the whole queue on the
device when the window is cut; `start` is the place of `tracks[0]` in the whole queue, so `start + i` names an entry for
`playIndex` and `queueRemove` (missing: from an older app, which has neither). Suggested window: up to 20 before and 100
after the current track, and up to 250 after it while paused, as the queue may go on elsewhere (section 9a). Publish again
when songs of the window change, also while paused.

### `DeviceView`

`{ "id", "name", "kind", "model"?, "appVersion"?, "online": bool, "syncing"?: bool, "lastSeenAt": int, "pairedAt": int, "commands"?: [string] }`

`syncing`: `true` while the device is connected from the internet and only syncs (section 5); `online` is `false` then.

`commands`: the announced commands (section 8) the device runs; only while it is online. Missing: the device or the hub
doesn't know them. Accept names you don't know. `songFile` in it says that the device gives its downloaded songs (7d).

### `HubCommand`

`{ "kind": string, … }` with fields per kind (section 8).

## 7. Messages

### Client to hub

| Type | `data` | Reply `ok` data | Errors |
| --- | --- | --- | --- |
| `hello` | `{ token, protocol: 1, device?: { kind?, model?, appVersion?, commands? } }` | `welcome` instead of `ok` | `unauthorized` (close 4401), `unsupportedProtocol` (close 4426) |
| `ping` | none | `{ serverTime }` | |
| `state.publish` | `{ state: PlaybackState }` | none | `badRequest` |
| `state.clear` | none | none | |
| `command.send` | `{ target: deviceId, command: HubCommand, commandId?: string(1–64) }` | `{ commandId }` once the target ran it | `notFound`, `targetIsSelf`, `targetOffline`, `badRequest`, `commandFailed` (+ `reason`), `timeout` |
| `command.result` | `{ commandId, ok: bool, reason?, message? }` | none | |
| `transfer` | `{ from: deviceId, to: deviceId, positionMs?: int, play?: bool }` | `{ transferId, from, to, positionMs, sourcePaused }` | `notFound`, `targetIsSelf`, `targetOffline`, `nothingPlaying`, `commandFailed`, `timeout` |
| `device.rename` | `{ deviceId, name }` | none | `notFound`, `badRequest` |
| `device.remove` | `{ deviceId }` | none | `notFound` |
| `pairing.create` | none | `{ code, expiresAt, uri?, fingerprint?, hubUrl? }` | |
| `library.sync`, `library.put` | see 7a | | |
| `party.open`, `party.update`, `party.act`, `party.result`, `party.close` | see 7b | | |
| `sync.start`, `sync.join`, `sync.leave`, `sync.set`, `sync.queue`, `sync.report` | see 7c | | |
| `song.ask`, `song.part` | see 7d | | |

Send `command.send` and `transfer` **with** an `id`: their outcome arrives only as the reply, so without one a failure
goes unreported. Over a connection that only syncs (section 5) all but a few of these get `libraryOnly`. `commandId` in `command.send` is the client's idempotency key: send the same one again (after a reconnect) within 60
seconds and the hub doesn't run the command twice; it answers with the first command's outcome. Every paired device may
rename or remove any device, and make pairing codes: all devices are equal.

### Hub to client

| Type | `data` | When |
| --- | --- | --- |
| `welcome` | see 5 | After `hello` |
| `ok` / `error` | reply data / `{ code, message?, reason?, retryAfterMs? }` | Replies |
| `device.updated` | `{ device: DeviceView }` | A device paired, connected, went offline, was renamed, or updated its model |
| `device.removed` | `{ deviceId }` | A device was removed (its token is gone) |
| `state.changed` | `{ deviceId, state: PlaybackState \| null }` | Another device published or cleared its state, or went offline while playing or loading (then `isPlaying` is `false`, and `loading` too when it was there). Not sent back to the publisher. |
| `active.changed` | `{ deviceId: string \| null }` | The active device changed (section 9). Sent to everyone. |
| `command` | `{ commandId, from, command: HubCommand, expiresAt }` | Another device wants this one to do something |
| `library.changed` | see 7a | Another device put records that are newer |
| `library.coming` | see 7a | The next message is a large one |
| `party.changed`, `party.search`, `party.ended` | see 7b | To the device that opened the party |
| `sync.changed` | see 7c | The devices that play in sync, or what they play, changed. Sent to everyone |
| `song.asked` | see 7d | Another device wants a part of a song that is downloaded here |
| `revoked` | `{ reason }` | This device was removed; the connection closes with 4403 right after |

Examples:

```json
← {"type":"state.changed","data":{"deviceId":"9e41…","state":{"track":{"id":"4uLU6hMCjMI75M1A2tKUQC","provider":"spotify","title":"Get Lucky","artists":[{"name":"Daft Punk"}],"durationMs":369000},"positionMs":133000,"positionAt":1765396795000,"isPlaying":true,"volume":0.5,"updatedAt":1765396795000}}}
→ {"type":"command.send","id":"r7","data":{"target":"9e41…","commandId":"6F1C…","command":{"kind":"seek","positionMs":60000}}}
   (the target receives) ← {"type":"command","data":{"commandId":"c_1a2b…","from":"d1e1…","command":{"kind":"seek","positionMs":60000},"expiresAt":1765396820000}}
   (the target answers)  → {"type":"command.result","data":{"commandId":"c_1a2b…","ok":true}}
← {"type":"ok","re":"r7","data":{"commandId":"c_1a2b…"}}
← {"type":"error","re":"r8","data":{"code":"commandFailed","reason":"providerUnavailable","message":"Spotify isn't signed in on Desktop"}}
```

## 7a. Library (shared records)

Hubs that send `"features":["library"]` in `welcome` keep records every device shares: the Songless playlists
(`collection: "mix"`), plays for Stats and Recap (`"play"`), Flow's transitions (`"transition"`) and small records of other kinds
(`"folder"`, `"place"`…, "Further collections" below). The hub doesn't look inside `data`; it only keeps the newest version of each
`collection`/`id`. The one exception is the `play` record `cleared` (below).

A client takes part only while the user shares the library with that hub: the Songless apps ask when pairing ("Share
Playlists, Plays and More", off by default; the same switch covers every collection) and keep the answer per hub id; without it they neither send nor apply records
(and keep their revision, so turning it on later catches up). Pairings made before the apps asked share, as before; the
Windows app's own hosted hub shares by default.

```
LibraryRecord = { collection: string(1–32), id: string(1–256), updatedAt: unix ms, deleted?: bool,
                  data?: object|array (≤ 512 KiB, required unless deleted), revision: long (hub), deviceId: string (hub) }
```

| Type | `data` | Reply `ok` data |
| --- | --- | --- |
| `library.sync` | `{ since: revision, limit?: 1–500, maxBytes? }` | `{ records, revision, more, library? }` |
| `library.put` | `{ records: LibraryRecord[] (≤ 500) }` | `{ revision, applied }` |
| `library.changed` (hub to client) | `{ records, revision }` | |
| `library.coming` (hub to client) | `{ bytes }` | |

- **Data has to be whole.** A record whose data has a text with half a character in it (an escaped surrogate without its other
  half, `"\ud83d"`) couldn't go out again and ended every device's sync. The put is refused with `badRequest`.
- **Newest wins.** A put record replaces the hub's only if its `updatedAt` is later (on a tie only a removal replaces
  it). Older and equal records are dropped silently (`applied` counts the rest), so sending a record again is harmless.
- **`ok` means it is on the hub's disk**, and other devices hear of a record only then. So a hub that is killed or loses its
  power has everything a device counts as sent, under the same revisions. (Hubs up to 2026-12-26 wrote it up to 5 s later and could
  come back without it, with the same library id.) If its disk was full, such a hub comes back without what it couldn't write, but
  with a new library id (below), so the devices send it again. Only a hub that could open no file in its folder any more
  (a disk that turned read-only) can't leave a sign of that, and comes back with the old id.
- **Removals stay** as `deleted: true` without data, so devices that were away learn of them.
- **Catching up.** After `welcome`, a device sends `library.sync` with the last `revision` it saw (0 the first time)
  and repeats from the reply's `revision` while `more` is true; then it puts what changed on it while it was away.
  A `since` past the hub's counter (the hub's data was reset) returns everything from the start.
- **A library that was started again** (its file was lost, or the hub can't tell whether everything it confirmed is in it): `library` is the id of the hub's library, a new one for a new
  library. A device that sees another id than before, or a `revision` lower than the `since` it asked for (hubs from before
  send no id), reads everything from 0 and then puts the playlists, removals, plays and transitions that didn't come. Until
  that is done it keeps the old `revision` and id, so one that was closed in between finds out again.
- **The first sync with a hub** (no `revision` and no library id kept for its hub id) counts as such a new library too: marks
  like "this play was sent" may come from another hub.
- **Live.** Every applied put goes to the other online devices as `library.changed` (not back to the sender), in
  pieces under the message limit. Its `revision` is the one of its last record, so a device that loses the connection
  between two pieces asks for the rest.
- **Slow lines.** A page has at most 768 KiB. `maxBytes` asks for less: 16 KiB to 768 KiB, anything else is taken as the nearest
  of the two. A single record always goes out, alone, even when it is larger (up to 512 KiB of data and its frame). From then on
  this connection's `library.changed` keeps to that size too (rounded down to 16 KiB times a power of two). A hub that knows
  `maxBytes` says `"pages"` in `welcome.features`; one from before ignores it, so a client asks it for fewer records instead (`limit`).
  To a device whose last `library.sync` asked for less than 768 KiB, such a hub also sends `library.coming` right before a page or
  a `library.changed` with more than 64 KiB of records: `bytes` is about how large that next message is (section 10).
  The apps start with pages of 192 KiB and puts of 175 KiB, take four times as much after one that came within 4 s, and
  what the line carries in 8 s after one that took over 12 s. One that didn't come through (after at least 10 s) makes the
  next a quarter as large, down to 16 KiB. The numbers and cases are in `Tests/SonglessLogicTests/Fixtures/hub-line-pace.json`.
  A page or a put has no time limit of its own while the line works on it: section 10.
- Collections used by Songless: `mix` (id: the playlist's UUID; data `{ title, tracks: Track[], created, updated,
  about?, cover?, pinned?, gone? }`, dates as Unix ms; the optional fields are left out when unset: `about` the playlist's
  description (string), `cover` the listener's own cover as a square JPEG of at most 600 px in base64 (as Swift's
  JSONEncoder writes `Data`), `pinned` when it was pinned to the top of Library (Unix ms; pinned playlists list first,
  in that order), `gone` below. A device that doesn't know a field keeps the rest, but writing the playlist back drops it, so every
  device that edits playlists must carry all three) and `play` (id: `<provider>:<trackId>@<unix seconds>`, `updatedAt` the play's time; data `{ track: Track, at: unix ms,
  seconds }`).
- **A playlist changed on two devices.** A `mix` may carry `base` (Unix ms): the version (`updatedAt`) it was made from,
  the last one its device and the hub had in common. A device that gets a newer version while its own also changed since
  that common version, and that the new one wasn't made from, merges both instead of taking the newer one, and puts the
  result with a later `updatedAt` than either. The merge goes by song: removed on either side is gone, added on either
  side is there once; the order is that of the side that moved songs (both: the newer one's), the other side's new songs
  go behind the song they stood behind there; `title`, `about`, `cover` and `pinned` come from the side that changed
  them (both: the newer one). For that each device keeps, per hub, the song ids and fields of the common version. The
  version that is replaced stays on the device for 30 days. Both apps run the same cases
  (`Tests/SonglessLogicTests/Fixtures/mix-merge.json`). Without `base` (an app from before) the same rule applies.
- **Songs of `local`** (the listener's own files) are skipped by apps from before, which then send the playlist without them. So a device never takes
  a missing one as removed: `gone` (`[song id]`, only ids of `local`, sorted, left out when empty; also in the `mix` of a playlist in parts)
  names the ones a listener removed. A version that lacks others is merged, and they go back to the hub with it. The rules are in
  [docs/own-files.md](../docs/own-files.md#playlists-and-older-versions), the cases in `mix-merge.json` (`ownSongs`) and `own-playlists.json`.
- **Dates.** A change is dated at least a second after the version before it, also when the device's clock is behind. A
  change dated more than five minutes ahead of the hub's clock (`serverTime`) gets the hub's time before it is sent, but
  still later than the version the hub has: a date days ahead would win over everyone's later changes for as long. The hub
  limits what comes in all the same: a record dated more than 10 minutes ahead of its clock gets its time plus 10 minutes (a
  `mix` in `data.updated` too), or, when the version it has is itself further ahead, that one's time plus a second. Apps that
  do the above never get there. A device that doesn't keeps its own later date and refuses others' changes to that record
  until then. `play` is left out: there the time is part of the play.
- **Size.** The whole library has at most 64 MiB. A put that would make it larger is refused as a whole with `libraryFull`;
  one that only removes or shrinks always goes, so a device then sends its removals of that put on their own, and those of the
  puts it had after it; the rest waits. Removals of `mix.part` wait too, unless their playlist is deleted: until its new `mix`
  is there, the one the hub has needs them. A larger library from before still opens, it only can't grow.
- **A restored backup** is a library with a new id (above), so every device reads it all and sends what is missing. Restored
  over a library that is still there, its records (not plays, not removals) are dated anew so that they win, a `mix` with its
  former `updated` as `base`. What the devices added since stays; a restore deletes nothing on a device.
- **Playlists too large for one record** (512 KiB). Parts go first, as `mix.part` records with the same `updatedAt` as
  their `mix`, which goes last:
  - Too large only with its cover: part `<playlist>/cover` with `{ cover }`, and the `mix` without `cover` but with
    `coverApart: true`. A cover that doesn't fit at all has no part; a device that misses the part keeps the cover it has.
  - Too large without it: parts `<playlist>/0`, `<playlist>/1` … with `{ tracks: Track[] }` (about 400 KiB each, at most
    64), and a `mix` with `{ name, parts, count, created, updated, about?, pinned?, base?, coverApart?, gone? }`. It has no
    `title`, so an app that doesn't know parts skips the record and keeps the playlist as it has it.
  - Such an app later sends its own, shorter copy (or one without the cover). It has no `base`, and the hub still has parts
    of the version before: a device that knows parts merges it, also when nothing changed there. Songs the copy doesn't
    have count as never seen, not as removed; so does the cover. The result goes back to the hub.
  - A device keeps parts until their `mix` arrives; parts count only with the same `updatedAt`. If some are missing (it
    was closed in between) it fetches everything from revision 0 once. Parts a new version doesn't need any more, and
    the parts of a deleted playlist, are put as removals.
  - A playlist too large even for this stays on its device, which names it in its settings. Whatever happens to a
    playlist never holds up plays and transitions.
- **Plays taken out of the statistics.** A play removed on a device is put as `deleted: true` with the time of the
  removal; the other devices take the play out (the same song within 90 s is the same play). Put back (Undo, a restored
  backup), it is put again with the time of that as `updatedAt`, later than `data.at`.
  "Clear History and Statistics" puts one `play` record with the id `cleared` and data `{ before: unix ms }`
  (`updatedAt` the same): every play with an `updatedAt` up to then is gone. The hub deletes those records when it gets
  it, and drops such plays that come in later from a device that was away. A time more than a minute ahead of the hub's
  clock is limited to that, in the record it keeps and passes on too, so it doesn't swallow the plays to come; the plays it
  has from after that and up to the time as sent (the same wrong clock dated them) become removals. Devices limit the time
  to their own clock the same way. A hub from before only stores the record, and an app from before ignores it.
- `transition`: a Flow transition the listener picked for one song (how it goes into whatever comes next; id
  `song:<song id>`) or made in the editor for one pair of songs (id `pair:<song id>><song id>`, the pair's key as the
  apps keep it), where a song id is `<provider>:<trackId>` (`song:youtubeMusic:dQw4w9WgXcQ`,
  `pair:youtubeMusic:a>spotify:b`). `data` is the transition in the one JSON form both apps already write in settings
  and backups ([docs/backup.md](../docs/backup.md), Swift's `TransitionChoice`, C#'s `TransitionChoice`): `{ style:
  "auto"|"blend"|"filter"|"echo"|"cut"|"fade", beats: 0|4|8|16|32, outShift?, inShift?, mix? }` (0 beats: Flow picks the length; the shifts only when not
  0, `mix` only when it was picked part by part in the editor; `flow: "classic"|"experimental"` and `blend` only when
  the pair was kept with that Flow and way, an app that doesn't know them ignores them), e.g. `{"style":"echo","beats":4,"outShift":-2}`.
  A pair may hold places too: `outAt` and `inAt`, whole ms (0 to 86400000) in each song's own time, where the first song is
  left and where the next one comes in at that moment; each may be there alone, and the shift of its side doesn't count
  beside it. `exactBeats` (1 to 64) is the length when it isn't one of the numbers above; `beats` then holds the nearest of
  them (the shorter one of two), and an `exactBeats` whose nearest isn't what `beats` says doesn't count. `recipe` is Flow
  Classic's way kept for the places, as `blend` is Flow Experimental's: `{"style":"auto","beats":16,"exactBeats":14,
  "outAt":90100,"inAt":60397,"recipe":"wash","flow":"classic","fixedLength":true}` (`fixedLength`: automatic style with 16 in `beats` and
  nothing else an older app knows would read as the automatic length there). A value that can't be is left out and costs nothing else.
  How fast the next song plays in the transition of a pair, against the tempo it plays at otherwise, may be picked too:
  `tempoMatch: true` (it always meets the first song's beat, counted in halves or doubles where that is nearer) or
  `tempoRate`, a number from 0.70 to 1.43 (1: its own tempo, not bent; kept to five decimals). Beside a `tempoMatch` the rate
  doesn't count; with neither the app bends the song where the two are near enough. Only written when picked:
  `{"style":"auto","beats":0,"tempoRate":1.2}`.
  A pair with shifts and no place (kept before there were places) is counted back from the length the service states for the
  first song in whole seconds, where that is at most 2 s off its real one: the iPhone's player went by it for YouTube's
  files, whose length it reads doubled. On the iPhone itself only for a song that plays from such a file, streamed or kept: HLS, and a
  flat file another device sent, it always counted from the real end, and still does. (The start and end the listener set and quiet at the end count as ever. An app
  that has never shared with a hub keeps counting from the real end, as it always did.) Everything else goes by the real
  end. Once such a pair has played on an iPhone exactly as planned, neither song through a stand-in, the iPhone writes down where, so it lies there on every
  device: it puts it again with `outAt` and `inAt` (and the `flow`, `recipe` or `blend` and length it came to), keeps the
  shifts for apps from before, and gives it the `updatedAt` it had plus 1 ms, so a change made anywhere meanwhile stays the later one.
  No other app writes places down by itself.
  Shifts are counted on the songs' beats as they were when the pair was moved: a song whose beat is found elsewhere now (`introNow`,
  `tailNow` in the collection `beats`) is planned with the first one, and only the result moves to the beat of now, by no more than half
  a beat and only so far that the two songs' beats meet (neither song where both moved, else the one whose beat did; halfway
  between two beats to the one that puts the bars together, else the next song later or the first one sooner). An app from
  before 2026-12-24 reads only the first ones and plays such a pair as it always did. What the iPhone writes down is where it
  played by this rule. Places already written down stay where they are, whatever beat is found.
  An app from before skips these fields and plays its own transition in the length `beats` says. Once it is updated it reads
  the library from revision 0 one more time (its state for the hub has no `transitionPlaces`, or no `transitionTempo`, yet),
  since it took such records without them. Installing an app from before again for a while makes it read once more too. The hub knows nothing
  of this.
  `updatedAt` is when the transition last changed on the device that sends it. A transition set back to the default
  (no transition of its own) is a removal (`deleted: true`), so the other devices reset it too.
  - Each app keeps, per transition, when it last changed there and which ones were reset (the iPhone in UserDefaults
    `hub.transitions.*`, the PC in settings.json `transitionSync`; at most 7000 resets, the oldest forgotten first), and
    per hub the time of each one the hub has (as for playlists). A change made while away goes out after the catch-up.
  - Taking a record follows the hub's rule: a later `updatedAt` replaces the transition there; on a tie a removal wins,
    and otherwise the hub's copy (the one it sends) is taken. A record taken from the hub isn't sent back, and a change
    made later on the device keeps a later time than any record it took (a clock that runs behind still wins).
    One exception on a tie: a copy that is what an app from before has left of the transition here (no `tempoMatch`
    and `tempoRate`, or neither those nor `outAt`, `inAt`, `exactBeats` and `recipe`, all else equal; a library started again got it from there first) isn't taken. The one
    here gets the time plus 1 ms and is sent.
  - Transitions saved before this existed get `updatedAt` 1000 (just after 1970): they go to the hub once but lose to
    any change made anywhere since. The apps' caps (2000 songs, 5000 pairs) push out the oldest only to make room for
    one that comes in; that is not a reset and isn't sent. A reset never pushes one out, so it is sent as one even while
    a restored backup has left the list over the cap. An id longer than 256 characters stays on the device.

### Further collections

Everything else that is the same on every device is a collection of small records with one set of rules, kept in one
place in each app (`SharedRecordStore`, Swift in `Sources/SonglessHubKit`, C# in `windows/src/OpenMusic.Core/Library`);
a new kind of data is a new collection there and needs nothing from the hub. Both apps run the same cases
(`Tests/SonglessLogicTests/Fixtures/shared-records.json`).

| `collection` | id | `data` | At most |
| --- | --- | --- | --- |
| `folder` | UUID, uppercase | `{ name, created: unix ms, order? }`: a folder of playlists. Folders are listed by `order`, or by `created` while they have none (same scale; `order` may have a fraction), then by id | 500, refuses |
| `place` | `mix:<UUID>` or `<provider>:<playlistId>`; `<provider>:album:<albumId>` for a pinned album | `{ folder?, pinned?: unix ms, title?, cover? }`: where a playlist stands. `folder` is the folder's id (an album has none); `pinned` only for a service's playlist or album (a Songless playlist's is in its `mix`); `title` and `cover` (a URL) as they were when it was put there, for devices that can't ask the service | 5000, refuses |
| `rule` | the Songless playlist's UUID, uppercase | `{ all, rules: [{ kind, days?, count?, text?, from?, to?, not? }], order, limit?, unit?: "minutes", without?: [song id], filled?: unix ms }`: a playlist that fills itself ("Smart playlists" below) | 500, refuses |
| `link` | the Songless playlist's UUID, uppercase | `{ source: { provider, id, title }, removed: "ask"\|"keep"\|"remove", daily?, checked?: unix ms, version?, songs?: [song id], own?: [song id], gone?: [song id] }`: a playlist that follows one on a service ("Linked playlists" below) | 200, refuses |
| `block` | `song:<provider>:<trackId>` or `artist:<name>` (lowercase, without accents, brackets and punctuation) | `{ track?, name?, at: unix ms }`: a song or artist that isn't suggested any more. `track` (section 6) is a song's, `name` an artist's as written | 2000, refuses |
| `find` | `<provider>:<trackId>` | `{ track, at: unix ms, state: "new" \| "kept" \| "gone" }`: a song Songless suggested and the listener heard to the end, and what they made of it. An unknown `state` counts as `kept`. Written automatically | 500, drops the oldest |
| `daily` | the day, `YYYY-MM-DD` (it starts at four in the morning) | `{ tracks: [Track], fresh: ["<provider>:<trackId>"], at: unix ms }`: Your Mix of that day; `fresh` are the songs new to the listener. Whichever device makes it first, the others show the same. A device whose listener chose another Main Service since may replace it, once for each change. Written automatically, not in the backup | 4, drops the oldest |
| `lyrics` | `<provider>:<trackId>` | `{ offsetMs?, choice? }`: how the listener wants a song's lyrics. `offsetMs` shows them later by so many ms (earlier when negative, at most 600 000 either way); `choice` is `lrclib:<id>` for a version picked by hand or `none` for no lyrics at all. No record: as Songless finds them. The lyrics themselves are never in a record | 5000, refuses |
| `translation` | `<language>:<provider>:<trackId>` | `{ from?, lines: { <key>: text } }`: a song's lines in another language, made by an iPhone on the iPhone itself, so a device that can't translate shows them too. The key is made from the original line (`LyricsTranslation.key`), `from` the language it was sung in. Not written in a Private Session, not in a backup | 400, the oldest goes |
| `trim` | song id | `{ startMs?, endMs? }`: where the song starts and ends for the listener | 5000, oldest go |
| `speed` | song id | `{ rate, keepPitch }`: the song's own tempo, 0.5 to 2 | 5000, oldest go |
| `canvas` | song id | the Canvas the listener chose, as in the backup's `canvas.choices.v1`: `{ "off": {} }` or `{ "video": { id, start, length, pan } }`. No record: automatic | 5000, refuses |
| `setting` | `eq` | `{ on, preset?, gains }`: the equalizer (ten gains in dB, 32 Hz to 16 kHz), written and taken only by devices on which "Same Equalizer on All Devices" is on | 50, refuses |
| `beats` | the audio's id, `<provider>:<track id>` | `{ v, by, intro?, tail?, lead, length?, analyzer?, introNow?, tailNow? }`: Flow's beats at the song's start and end. `intro` and `tail` are the beat as it was first found; `introNow` and `tailNow`, of the same shape, where it is found now, only when that is elsewhere (since 2026-12-24: mix on these, and count a transition's shifts on the first ones, see `transition`). `v` the record's version (2; 1 had no `bands`, `chroma` and `barSure`), `analyzer` which analyzer of that version measured (3: since 2026-12-24, a beat isn't taken half a beat off any more; missing: before that), `by` the app that measured (`ios` or `windows`), `lead` and `length` in seconds, `intro`/`tail` `{ bpm, firstBeat, barPhase, confidence, energy, bands?, chroma?, barSure? }` with `energy` one byte a beat in base64: 255 times the square root of its loudness, `bands` three bytes a beat (bass, middle, top) and `chroma` 12 bytes (how much of each note is heard) in base64, `barSure` how sure the bar's first beat is | 3000, oldest go |
| `silence` | the audio's id | `{ v, by, leading, trailing?, soundEnd?, length? }`: Skip Silence's seconds; the last two only when the whole file was measured | 4000, oldest go |
| `own` | `local:<40 hex digits>` | `{ song?: Track, by: "auto" \| "hand", none?: true, at: unix ms }`: which service's song a file of the listener's is, for its picture and lyrics and to play it where the file is missing. `none`: no match, on purpose. One made by hand goes before a found one, whichever is later: a device that has one and gets a found one puts its own again ([docs/own-files.md](../docs/own-files.md#matching)). A found one is only written where there is no record, and not in a Private Session | 5000, oldest go |

A song's id is `<provider>:<trackId>` (a stand-in's is the one of the song it stands in for).

- **Data** is always an object, with fields that don't apply left out. An app that writes a record keeps the fields it
  doesn't know. A record it can't read is kept and passed on, but not shown. A name never gets another meaning.
- **Who wins**: the hub's rule, on the device too. A later `updatedAt` replaces the record; on a tie a removal wins, and
  between two records the hub's copy. An older copy doesn't bring back what was removed: a device keeps the times of the
  last 1000 removals of a collection (or as many as the collection may have records, if that is more).
- **Dates**: a change gets the device's time, but at least 1 ms after the version before it (a clock that is behind still
  wins with a later change). One dated more than five minutes ahead of the hub's clock gets the hub's time before it is
  sent, still later than the version the hub has, as for playlists. An `updatedAt` above 9 000 000 000 000 000 isn't a real time
  (nothing could ever be later): such a record is ignored.
- **Numbers** in `data` are checked when they are read: a time or an order that isn't a number within ±9 000 000 000 000 000
  counts as not there, and the rest of the record is used.
- **What is sent**: each device keeps which records the hub doesn't have, and the id of the hub that is about. Another
  hub, or one that answers `library.sync` with a lower `revision` than the one asked for (its library was started again),
  gets everything once more, removals included; what it has already changes nothing.
- **A collection the device didn't know before** (an update of Songless, or another hub in between): the hub's records of
  it may be older than the device's `revision`. It then reads the library once from revision 0 up to its `revision` and
  applies only these collections. That comes after the usual catch-up and the puts of playlists, plays and transitions,
  which don't wait for it. The device keeps per collection how far it got, so a reading that broke off goes on there after
  the next `welcome`. Its own changes in these collections are put after it, also when it broke off.
- **Revision**: the device keeps a new `revision` only once the records that came with it are on disk.
- **Too many**: over a collection's cap, either the oldest records go on that device only (no removal is sent: what the
  apps collect by themselves), or a new one is refused there (what the listener made; records of other devices still come
  in). **Too large**: an id over 256 characters or data over 500 KiB isn't written in the first place. Records the hub
  refuses (`badRequest`) are sent one by one, so one bad record holds up no other; nothing here holds up playlists and
  plays. A message has at most 400 records and about 700 KiB, counted in the UTF-8 bytes that are sent: the hub closes the
  connection over one of more than 1 MiB.
- **Not shared** (the library isn't shared with this hub, or the hub has no library): changes wait on the device.
  **Private Session**: what the apps write by themselves while music plays isn't written at all; what the listener does
  by hand is, and records of other devices still come in.
- **`beats` and `silence`** are measurements, so a song one device measured isn't fetched and measured again on the others. A
  device writes one only where there is none, an older `v` or an older `analyzer` (for `silence` also a whole file's over a
  stream's two pieces), uses only its own `v` (and any `analyzer`), and prefers what it measured itself unless a newer
  analyzer measured the other. They go last, at most 100 records every 10 seconds, only while
  the hub is reached over the local network, never from a Private Session, and are in no backup. The analysis is the same on
  both apps, but their decoders may put a song's first sample some milliseconds apart. Silence measured by the other app
  therefore counts 0.05 s shorter at each end. Beats measured by the other app show the tempo at once, but are only mixed on
  after three songs of the same service, measured by both, agreed on how far apart the apps are (within 12 ms); every time is
  moved by that much. Until then the song is measured as before.
- **`trim`, `speed` and `canvas`** have stores of their own in the apps. Tempo, start and end keep the time of each change and
  removal there, so what was set before the library was shared goes out with that time. A Canvas has none: the choices
  from before are dated 1000 (long ago) and lose to any choice made since. Cases for the JSON of all four:
  `Tests/SonglessLogicTests/Fixtures/setting-records.json`.
- **Deleting a folder** removes only the `folder` record. A `place` whose `folder` isn't there counts as in no folder, on
  every device: its playlist is in Library as before. The `place` keeps the id, so undoing the deletion, or a change of
  the folder made later on another device (the later one wins), brings it back with everything in it. A playlist put into
  a folder that was deleted elsewhere meanwhile is in no folder. Deleting a playlist leaves its `place` alone, so it is in
  its folder again when it is restored. Places of deleted folders go when the collection is full.
- A `place` with neither `folder` nor `pinned` is removed.

#### Smart playlists

A `rule` record makes the Songless playlist with its id fill itself. The songs found are written into the playlist itself
(section 7a's `mix`), so an app that doesn't know the collection has a normal playlist with the songs last found.

- `kind` is one of `played`, `unheard`, `yearAgo` (played 365 days ago, at most `days` days before or after), `liked`,
  `artist`, `service`, `length` (seconds), `tempo` (BPM), `added`, `downloaded`, `title`, `key` (`text` a Camelot key such
  as `8A`; `count` 1: also the keys that go with it, one step around the wheel or its relative major/minor), `energy`
  (0…100, `SongTraits`); `order` one of `mostPlayed`,
  `newest`, `longestUnheard`, `random`, `tempo`. What each finds is in
  `Tests/SonglessLogicTests/Fixtures/smart-playlists.json`. `random` is the same on every device for a day: it is mixed by
  the day, the playlist's id and the song's id.
- **Who writes**: the device whose listener opens the playlist or changes its rules, and nobody when the songs found are
  the ones already there. When it writes, it sets `filled` to now. By itself, in the background, only the device that wrote
  the `filled` the record has now looks again, every few hours at most. So there is one device that keeps a playlist up to
  date, and two never answer each other. A change that came from another device never makes a device look.
- **Who doesn't write**, except after its listener changed the rules or chose "Fill on This Device" (which sets `filled`,
  so that device keeps the playlist up to date from then on):
  - a device that found nothing, in a playlist another device filled;
  - any device while the liked songs aren't known in full: a list that wasn't read to its end yet, or a service that was
    signed out and whose list was read in the last 30 days. Rules about other things choose from the liked songs too; only
    when every song has to have been played (`played`, `yearAgo`) or downloaded don't they matter. With no service signed
    in, nobody writes a playlist with a `liked` rule;
  - another device than the one that filled it last, when the rules ask for what only each device knows: its downloads
    (`downloaded`), the day it first saw a song (`added`, `newest`) and the tempos it measured (`tempo`), or when it has no
    liked songs to choose from. It may once `filled` is more than 14 days old.
- A song the listener takes out goes into `without` and doesn't come back.
- A record with a `kind` or `order` the app doesn't know is left alone, and so are the playlist's songs.
- Removing the record makes it a normal playlist.
- Deleting a playlist leaves its `rule` or `link` alone, so it is as before when it is restored. When the collection is full
  and another one is wanted, the records of playlists that were deleted and can't be restored anymore are removed, and
  those of playlists the device never had once they are 30 days old.

#### Linked playlists

A `link` record lets the Songless playlist with its id follow a playlist on a service, `source`. It goes one way: nothing
is ever written to the service.

- `songs` are the ids that were there when a device last looked (`checked`), `version` what the service calls that version
  of its playlist. A song there that isn't in `songs` is new and comes in at the end. One of `songs` that is no longer
  there was removed there: `removed` says whether it stays (`keep`), goes (`remove`) or waits in `gone` for the listener
  (`ask`). Every other song in the playlist is the listener's own and stays. A song the listener took out of the Songless
  playlist is in `songs` and not in the playlist, so it doesn't come back.
- `own` are ids that are there too, but were in the Songless playlist already when they appeared there: they stay the
  listener's own, never go and are never asked about. They are in `own` while they are there, and not in `songs`.
- Changing `removed` answers for the songs in `gone`: with `remove` they go at once, with `keep` they stay.
- When only a part of the playlist could be loaded, or it is empty all of a sudden, songs come in but none counts as
  removed.
- A device looks when its listener opens the playlist (not again within 30 minutes), and by itself when `daily`
  is on: once a day, also when looking failed (each device remembers when it tried). The cases are in `Tests/SonglessLogicTests/Fixtures/linked-playlists.json`.
- Removing the record ends the link; the songs stay.

## 7b. Party (guests wish for songs)

A hub that can serve a party says so with `"party"` in `welcome.features`. Then a paired device that can't serve a page
itself (the iPhone) may open one: the hub serves a small page to guests in the same Wi-Fi, who need no app and no
account; the device searches, plays and decides. The Windows app serves the same page itself, without a hub. One party at
a time; its messages go only between the hub and the device that opened it.

| Type | `data` | Reply `ok` data | Errors |
| --- | --- | --- | --- |
| `party.open` | `{ options: PartyOptions, now?: PartyNow }` | `{ party: PartyState }`. Again from the same device: its party goes on | `partyBusy` (another device's), `partyUnavailable` (no private network, no free port) |
| `party.update` | `{ now?: PartyNow, options?: PartyOptions }` | none | `noParty`, `badRequest` |
| `party.act` | `{ action: accept \| decline \| remove \| block \| unblock, id }` (a wish's id, or a guest's for the last two) | none | `noParty`, `notFound` |
| `party.result` | `{ searchId, tracks?: [Track] }` (without `tracks`: the search failed) | none | `noParty` |
| `party.close` | none | none | `noParty` |

| From the hub | `data` | When |
| --- | --- | --- |
| `party.changed` | `{ party: PartyState }` | A guest came or went, a wish, a vote, the options; also after the device's `welcome` |
| `party.search` | `{ searchId, query }` | A guest searches. Answer with `party.result` within 20 s |
| `party.ended` | `{ reason: host \| time \| hostAway \| stopped }` | It is over; everything about it is gone |

- `PartyOptions`: `approve` (a wish needs the host's OK; default false), `limit` (open wishes per guest, 0 for none;
  default 3), `votes` (default true), `hours` (1–24, default 6).
- `PartyNow`: what guests see: `{ current?: PartyQueueEntry, isPlaying, queue: [PartyQueueEntry] }` (at most 150), each
  entry `{ track, wishId? }`. The hub reads from it whether a wish plays, was played or was taken out.
- `PartyState`: `{ url, otherUrls, options, endsAt, guests: [{ id, name, here, blocked, open }], wishes: [{ id, guestId,
  guest, track, status, votes, at }] }`; `status` is `waiting`, `queued`, `playing`, `played`, `declined`, `removed` or
  `withdrawn`. The device puts a `queued` wish into its queue itself and takes a `removed` or `withdrawn` one out.
- A device that drops off keeps its party for 15 minutes; a removed device's ends at once.

### The page

Plain HTTP on its own port (7847, or one of the next four), open only while the party runs. The address carries the
party's key (128 random bits) after `#`, so it is never sent in a URL or logged; the page sends it as `X-Party`, and the
guest's own key (from joining) as `X-Guest`. No cookies.

| Request | Body | Answer |
| --- | --- | --- |
| `GET /`, `/party.js`, `/party.css`, `/icon.svg` | | The page. It knows nothing without the key |
| `POST /api/join` | `{ name }` | `{ key, name }` |
| `GET /api/state?v=N` | | What plays, the next 30 songs, own wishes; waits up to 25 s for something newer than `v` |
| `POST /api/search` | `{ query }` | `{ songs }`, each with a `ref` that only this party understands |
| `POST /api/wish` | `{ ref }` | `{ status: queued \| waiting \| vote }` |
| `POST /api/vote` | `{ wish, on }` | 204 |
| `POST /api/withdraw` | `{ wish }` | 204 |

Refusals are `{ error }`: `ended` (410), `link`, `join` (401), `blocked` (403), `slow` (429), `search` (502), `bad`,
`name` (400), else 409 (`full`, `limit`, `already`, `declined`, `gone`).

- Connections from outside private networks are dropped before they are read, whatever the router forwards. `Host` must
  be a private IP literal with the party's port (DNS rebinding); another site's `Origin` or `Sec-Fetch-Site` is refused.
- Nothing else of the hub is on that port, and the page reaches nothing of the library, the devices or the settings.
  Guests see titles, artists and https pictures, never a service's song ids.
- Limits: 50 guests, names of 24 characters, searches of 2–100, bodies of 4 KB, 20 open wishes per guest at most and 100
  in all, per address 20 joins in 10 minutes and 10 wrong keys a minute, 20 searches a minute for everyone together
  (the same words are answered from memory for 30 minutes).
- A blocked guest can't come back under another name from the same address. Names, wishes and votes live in memory only
  and are gone with the end: by the host, after the chosen hours, or when the hub stops.

## 7c. Playing in sync

Paired devices can play the same song at the same time. A hub that can do it says so with `"sync"` in
`welcome.features`; with an older one, show nothing of it. The hub keeps the queue, the song, the place and the moment;
every device loads the songs itself with its own account. No sound passes through the hub. One group at a time, with up
to 16 devices; it starts only when somebody asks for it.

| Type | `data` | Reply `ok` data | Errors |
| --- | --- | --- | --- |
| `sync.start` | `{ queue, index, positionMs, isPlaying, repeat?, delayMs, private? }` | `{ sync: SyncState }` | `syncBusy` (others play together: join them), `badRequest` |
| `sync.join` | `{ delayMs, private? }` | `{ sync: SyncState }` with the queue. A member may ask again | `noSync` |
| `sync.leave` | none | none | |
| `sync.set` | `{ baseRev?, queue?, index?, positionMs?, isPlaying?, repeat? }`: another song or place, play or pause, for everyone; what isn't there stays | none | `noSync`, `syncStale`, `badRequest` |
| `sync.queue` | `{ baseRev, queue, index, repeat? }`: the queue around the song changed, it plays on. `baseRev`: the `queueRev` it was made from | none | `noSync`, `syncStale`, `badRequest` |
| `sync.report` | `{ rev, status: loading \| ready \| cannot, reason?, delayMs, private? }`: how this device gets on with cue `rev`; again when `delayMs` or `private` changes | none | `noSync` |

The hub sends `sync.changed` `{ sync: SyncState | null }` to **every** device at each change, and after the `welcome`
when a group is open. `null`: nobody plays together any more.

`SyncState`: `{ id, seq, rev, phase, index, positionMs, at?, repeat, queueRev, queue?, track?, lead, members }`.

- `seq` grows with every state sent: drop one that isn't newer than the last one read. `rev` grows with every cue (another
  song or place, play, pause); reports and a `baseRev` that belong to an older one don't count.
- `queue` comes only to members, and only when they don't have this `queueRev` yet (at most 500 songs).
- `members`: `[{ deviceId, status, reason?, delayMs, private? }]`; `status` is `loading`, `ready`, `cannot` (`reason`: `service`,
  `notTimed`, `otherVersion`, `failed`; it waits for the next song) or `away` (not connected; back in when it returns
  within 5 minutes). When all of them are away (the hub's own network was gone) the timeline runs on as the devices play
  on; it doesn't turn to `paused`.
- `private` is true while that device is in a Private Session. As long as one member's is, **no** member remembers what
  the group plays: no history, statistics, earlier queue, shared records Songless writes by itself, nor a Discord status.
- `lead` is the member that fills the queue up (Autoplay). The others don't, or the songs would come twice.

One cue:

1. `phase: cueing`: the song at `index` is to play from `positionMs`. Every member loads it, stands at that place without
   a sound and reports `ready` (or `cannot`).
2. When all of them have answered, or 6 s after the first `ready`, the hub sends `phase: playing` with `at`, 400 ms ahead
   and in hub time: `positionMs` is **heard** at `at`. A device that gets ready later comes in at
   `positionMs + (hubNow − at)`.
3. `phase: paused`: everyone stands still at `positionMs`.

A cue for the place where the song was cued before is a cue all the same (back to 0:00, Repeat One): once started, the
song isn't there any more.

At the end of a song, every device sends `sync.set` with the next `index` and `baseRev`; the first one counts, the others
get `syncStale` and follow the next `sync.changed`. A device whose sleep timer stops there sends it with `isPlaying: false`
and without `baseRev`, so it counts also after another device went on; a device whose song was nearly over when the next one
came pauses everybody the same way. When nobody reports anything the hub itself goes on 8 s after the
song's length. A song nobody can play is skipped.

**The clocks.** `ping`s give the offset: `serverTime − (sent + received) / 2` on a clock of the device's own that never
jumps. Take several, keep the faster half and use their median (`SyncClock`): about five before the start, then one every
5 s. `delayMs` (the listener's setting for a speaker that sounds late) makes the device play that much ahead; the others
only see it.

**Staying together.** Four times a second compare the place with `positionMs + hubNow − at + delayMs` (`SyncCorrector`).
Under 40 ms: nothing. More: play at most 2 % faster or slower until it fits, or hop when the player can't change its
speed without a gap (Windows). Over 800 ms (Windows: 400): jump. What would move the songs' lengths apart rests meanwhile
on every device: crossfades, Flow, Skip Silence, a song's own tempo and its own start and end.

Two more commands (section 8) are for the group: `syncJoin` asks a device to play along, `syncLeave` to stop. Both
clients test the same cases in `Tests/SonglessLogicTests/Fixtures/sync.json`.

## 7d. Song files (a downloaded song from device to device)

A device can fetch a song that is downloaded on another one instead of streaming it from its service: the iPhone asks the PC,
or the PC the iPhone. Available when `welcome.features` contains `songFiles`; only a device with the word `songFile` in
`DeviceView.commands` is asked (it isn't a command, it says that the device gives songs). An older hub has neither, so
nothing changes there.

| Type | Direction | `data` |
| --- | --- | --- |
| `song.ask` | client → hub, with an `id` | `{ target: deviceId, song: "provider:trackId", formats: [string], offset: int, hash?: string }` |
| `song.asked` | hub → the target | `{ askId, from: deviceId, song, formats, offset, hash?, expiresAt }` |
| `song.part` | the target → hub | `{ askId, offset, size, hash, format, data, source?: Track, durationMs?, loudnessDb? }` or `{ askId, reason }` |

The hub answers `song.ask` with the part as its `ok` data, or with `commandFailed` and the `reason`, `targetOffline`,
`notFound`, `targetIsSelf`, `badRequest`, or `timeout` after 20 s. It passes parts on and keeps nothing of them.

```json
→ {"type":"song.ask","id":"r9","data":{"target":"9e41…","song":"youtubeMusic:abc","formats":["m4a","mp3"],"offset":393216,"hash":"5f2c…"}}
   (the target receives) ← {"type":"song.asked","data":{"askId":"s_1a…","from":"d1e1…","song":"youtubeMusic:abc","formats":["m4a","mp3"],"offset":393216,"hash":"5f2c…","expiresAt":1765396820000}}
   (the target answers)  → {"type":"song.part","data":{"askId":"s_1a…","offset":393216,"size":3400000,"hash":"5f2c…","format":"m4a","data":"AAAA…"}}
← {"type":"ok","re":"r9","data":{"askId":"s_1a…","offset":393216,"size":3400000,"hash":"5f2c…","format":"m4a","data":"AAAA…"}}
```

- `song` is the song as the listener chose it. `source` comes with the first part when the file holds another song's audio (a
  Spotify song's copy on YouTube Music), so the asking device keeps it as its own download of that copy would be kept.
- `formats` are the file extensions the asking device plays. An iPhone names `m4a`, `mp3`, `aac` and `wav`; it plays no
  Opus and no WebM, and a file in another format is refused with `format`, never converted.
- A part is at most 393 216 bytes (384 KiB) before base64, a file at most 120 MiB. `size` and `hash` (SHA-256 of the whole
  file, lower-case hexadecimal) are the same in every part.
- The asking device asks for one part after the other, each time with the offset it has reached and the `hash`. A part with
  another offset, size or hash than expected ends the transfer. After a lost connection it goes on at the same offset. At the
  end the file's hash has to be right, or the file is thrown away.
- Reasons: `notThere`, `off` (turned off there, or that device isn't at home), `format`, `tooLarge`, `changed` (another file
  than the one begun: once again from the start), `busy` (a moment later), `failed`. Whatever the reason, the asking device
  then downloads the song from its service as before.
- **Only at home and only encrypted.** The apps ask and answer only while they reach the hub over the local network (a
  private or link-local address, on the iPhone not over a mobile connection) and with TLS, which is what a hub in the Windows
  app has; a hub on the same machine (loopback) counts as both. The hub itself, which is the listener's, could read the parts
  (section 15).
- Limits: a device has at most 4 asks open; a device gives at most 13 parts a second (5 MB/s) after a first burst of 26.

Besides downloads, a device gives the songs of YouTube Music it has kept after playing them (never ones from a Private
Session, and none while one is on). The asking device keeps such a song with its own played ones.

## 7e. Packs (what one device already has, so the other needn't ask a service)

Lyrics, a Canvas clip, a playlist or an album go from device to device as a *pack*, the way song files do: `song.ask` with
`song` = `pack:<key>` and `formats` = `["slp1"]`. A device that gives packs has the word `pack` in `DeviceView.commands`. The
hub knows nothing about them and needs no change; the limits, the reasons and "only at home and only encrypted" of 7d hold.

A pack is one file:

| Bytes | What |
| --- | --- |
| 4 | `SLP1` |
| 4 | the length of the list, an unsigned 32-bit number, little-endian (at most 1 MiB) |
| that many | the list, UTF-8 JSON: `{ key, items: [{ kind, size, at?, info? }] }` |
| the rest | the items' bytes, one after the other |

`at` is when the item was found (Unix ms), `info` an object of strings. Unknown kinds and info are skipped. JSON items are the
apps' own model types (`Lyrics`, `Playlist`, `Album`, `Track`), the same on every device.

| Key | Items |
| --- | --- |
| `lyrics:<provider>:<trackId>` | `lyrics` (JSON, `at`). `info.choice`: the version picked by hand (`lrclib:<id>`). `info.words` = `1`: with a time for each word; a device that doesn't read those leaves the pack |
| `canvas:<provider>:<trackId>` | `canvas` (MP4). `info.video`: the video it is from. `info.choice`: the name of the picked stretch, `<video>-<start×10>-<length×10>-<pan×100>`. `info.start`, `info.length` (s): where the stretch lies when the file holds more. `info.cropped` = `1`: already cut to the picked slice |
| `playlist:<provider>:<id>` | `playlist` (JSON, `at`; `info.own` = `1` when the account can change it, `info.entries`: how many entries the service counts), `tracks` (JSON list) |
| `album:<provider>:<id>` | `album` (JSON, `at`; `info.summary`, `info.footnote`), `tracks`, `more` (further albums of the artist) |

- The asking device takes a pack only if it would have kept the same thing itself: lyrics that are synced and at most 30 days
  old, or the very version picked; a Canvas of the same choice; a playlist at most 30 minutes old (10 when it is the
  account's own), an album at most 7 days. The age goes along, so nothing gets younger by travelling.
- A playlist is given only whole, and only for the account signed in on both devices' side of the key. Liked songs, mixes a
  service makes anew, and playlists with songs that can't be listed aren't kept at all.
- Refreshing a page asks the service (iPhone: pull down; Windows: Refresh; Android: More › Refresh).
- A device that doesn't begin to answer within 1.5 s isn't waited for, and isn't asked again for two minutes.
- Nothing is asked for or given in a Private Session.

## 8. Commands

| `kind` | Fields | The target should |
| --- | --- | --- |
| `play` | | Resume |
| `pause` | (`transferId` when part of a transfer) | Pause |
| `next` / `previous` | | Skip |
| `seek` | `positionMs` (required) | Seek |
| `setVolume` | `volume` 0…1 (required) | Set its own volume |
| `playTrack` | `track` (required), `queue`?, `index`? (required with `queue`, inside it), `positionMs`?, `positionAt`?, `rate`? (0.25…4), `play`? (default true), `transferId`?, `shuffle`? bool, `repeat`? `off` \| `all` \| `one` | Load the queue (or just the track) at `index`, cue at the position, play unless `play` is `false`. With `shuffle` / `repeat` take them on (the queue is already in the order it plays: don't mix it again); without them keep its own |

Every device runs these seven, or refuses one itself with `unsupported`. The following ones are **announced**: a device
runs them only when they are in its `DeviceView.commands`. Never send one to a device that doesn't announce it, and don't
show a button for it. The hub refuses one with `commandFailed` and reason `unsupported` without passing it on.

| `kind` | Fields (all required) | The target should |
| --- | --- | --- |
| `setShuffle` | `shuffle` bool | Switch shuffle on or off |
| `setRepeat` | `repeat` `off` \| `all` \| `one` | Set repeat |
| `like` | `track`, `liked` bool | Like the song with its own account, or take the like back |
| `queueNext` | `tracks` (1–500) | Put the songs right after the current one, in this order |
| `queueAdd` | `tracks` (1–500) | Put the songs where its own "Add to Queue" puts them, but before songs of the list that wait behind its end because something further down was picked (or the list started there): a long list's later songs come this way, and nothing tells them from songs added by hand |
| `playIndex` | `index` ≥ 0, `track` | Play that entry of its queue |
| `queueRemove` | `index` ≥ 0, `track` | Take that entry out of its queue, never the current one |
| `syncJoin` | | Play along with the group (section 7c). The result says only that it was told |
| `syncLeave` | | Stop playing along |

`index` is the entry's place in the device's **whole** queue (`queue.start + i`) and `track` the song the sender saw there.
The queue may have moved on since: the target takes the entry at `index` when it is that song, else the same song nearest
to it, else it answers `notInQueue` (`QueuePlaces.Find`, `HubQueuePlaces.find`). Songs of a service the target doesn't
know are left out; when none is left it answers `providerUnavailable`.

A list longer than 500 songs goes in several commands, each after the last one's answer: `queueAdd` from the first piece
to the last, `queueNext` from the last to the first, so the songs end up in order (`QueuePlaces.Pieces`,
`HubQueuePlaces.pieces`). A sender doesn't repeat a `queueRemove` before it has seen the queue without the entry
(`PendingRemovals`, `HubPendingRemovals`): the second one would find the next copy of the song.

Starting position of a `playTrack`: `positionMs + max(0, hubNow − positionAt) × rate` (`rate` missing: 1) when `positionAt`
is present and `play` is not `false`, else `positionMs` (else 0), clamped to the duration. Compute it **when the stream is ready**, so loading time
doesn't cost position (`HubClient.StartPositionMs`).

The target runs each command and answers **once** with `command.result`:
- `ok: true` once it did it (for `playTrack`: once it plays, or is cued when `play` is `false`).
- `ok: false` with a `reason`: `unsupported`, `nothingToPlay`, `providerUnavailable` (not signed in to that service),
  `playbackFailed`, `notInQueue` (the song isn't in the queue any more), `failed`; optionally a short `message` for people (≤ 500 characters).

The hub waits **20 seconds** (`expiresAt`); a result after that is ignored and the sender gets `timeout`. A target that
goes offline fails its pending commands with `targetOffline`. Commands are never queued for offline devices.

## 9. Transfer and the active device

`transfer { from, to }` moves playback, like Spotify Connect's "play on this device". Any device may ask: the source
("send to"), the target ("play here") or a third one ("move from the PC to the laptop").

1. The hub checks: both exist, they differ, `to` is online, `from` has a state with a track (`from` may be offline: then
   the transfer continues from where it was last seen).
2. It sends `to` a `playTrack` with `from`'s track and queue window, `positionMs` = `from`'s live position (or the
   request's `positionMs`), `positionAt` = now, `rate` = `from`'s, `play` = the request's `play` (default true), and a `transferId`.
   The `playTrack` also carries `from`'s `shuffle` and `repeat`, so the music goes on as it did (since 2026-12-20; a
   target from before ignores them and keeps its own).
3. If `to` fails, the request fails with `to`'s error and **`from` keeps playing**. The target answers only once it
   really plays (section 8), so a song that can't play there never leaves both quiet.
   - When `to` went offline in the middle (`targetOffline`) or didn't answer in time (`timeout`), the request fails the
     same way, but the hub remembers the transfer for **60 seconds**: if `to` then publishes a state that plays the same
     song (same `provider` and `id`), the transfer completes after all: `to` becomes active and `from` gets its `pause`
     (same `transferId`, sent `from` the target). A state with another song, or none in time, forgets it; `from` plays on.
   - A `timeout` while `to` already plays that song counts as done: the reply is the normal one (step 5).
4. Otherwise `to` becomes the active device, and if `from` is online the hub sends it `pause` (same `transferId`) and
   waits for that too. Also when `from`'s last state says it doesn't play: between two songs a device says so while it
   loads the next one, which it then would play alongside (before 2026-12-20 only a playing `from` was paused).
5. Reply: `{ transferId, from, to, positionMs, sourcePaused }`. `sourcePaused` is false only when `from` was playing and
   its pause failed.

The **active device** (`activeDeviceId`) is where playback "is": the device that most recently started playing (published
a state with a track and `isPlaying: true`) or received a transfer. It stays active while paused. It becomes `null` when
it clears its state, goes offline or is removed. The hub doesn't pause other devices when one starts playing; a client
that wants exclusive playback sends `pause` itself.

## 9a. The session goes with the listener

The listener pauses on the PC, picks up the iPhone and presses Play there: it goes on where the PC stopped. For that a
device that doesn't play takes over, **paused**, what was heard last on another one. The hub only passes `playedAt` on; the
rules are the clients' (`SessionFollow` and `SessionClock`, `HubSessionFollow` and `HubSessionClock`, the same tests).

- **`playedAt`** is hub time of the last thing the listener did with what is loaded: play (always `now` while it plays),
  pause, seek, pick a song, change the queue, empty it. What the app does by itself doesn't count: putting the queue back at
  launch, songs the radio adds, taking a session over (then it is the other device's `playedAt`). It is kept between two
  runs of the app. When a device disappears while playing, the hub sets it to the moment it was last heard from.
- **When:** after every `welcome`, when a state, a device or the active device changes, when the app comes to the front and
  when playback pauses here. Only while this device doesn't play, isn't in a Private Session, a sync group or hosting a
  party, and while the listener hasn't turned it off in Settings (Continue on Every Device).
- **From whom:** the device with the latest `playedAt`, when that is later than this device's own; on a tie the smallest
  id. Nobody while any device plays (that one is shown as the remote instead). Offline devices count: their state stays with
  the hub.
- **What:** the queue window, its current song, the position and repeat. When this device's queue holds the window as it
  is, only the place changes; otherwise the window takes the queue's place (songs of a service this device can't play are
  left out, and nothing is taken when the current one is such a song). Nothing is loaded from a service before Play.
- **The device controlled last holds:** one that was paused from here stays the one this device's buttons mean until five
  minutes after the pause (or the last command), so Play goes on there. Only then is its session taken over.

## 10. Presence and heartbeats

- The client sends `ping` (with an `id`) every `heartbeatSeconds` (15), also while the answer to the one before is still
  waiting behind a long message. Any message counts as a sign of life, and so do each further 32 KiB of a message that is
  still coming in (after `hello`; hubs from before count whole messages only, so over 64 kbit/s about 360 KiB in one message is the
  most that gets to them).
- A device is **online** while it has an authenticated connection that sent something in the last
  `presenceTimeoutSeconds` (45). After that the hub closes the connection with `4408`.
- When a device goes offline (close or timeout) the others get `device.updated` with `online: false` and `lastSeenAt`.
  If it was playing, its state is frozen: `isPlaying: false` at the position it had reached when it was last heard from,
  with `positionAt` and `updatedAt` both the moment of the freeze, and the others get `state.changed`. If it was the active device, `active.changed` to `null` follows.
- If a ping isn't answered and nothing else came in for two intervals, the client drops the connection and reconnects. Where a
  client sees parts of messages pass (Windows, Android), they count as well. While a page
  or a put is on its way, the bytes that may be under way unseen give the line more time: a second for each 8 KiB, on top of the
  two intervals. On Windows and Android those are the bytes the system has taken from the app (it may take a whole message at
  once), on the iPhone the whole put and what `library.coming` told, or 513 KiB when it asks a hub without `pages` for a single
  record. After a page or a put that didn't come through all of it is twice as long, four times at most. So the largest
  record arrives with the first try at 64 kbit/s and down to about 12 kbit/s with a later one; from a hub without `pages` the
  iPhone gets it once it asks for single records.
- Whether a page or a put failed on a working line: replies come in order, so it did when a `ping` sent after it was answered and it
  still wasn't 30 seconds after it was sent.
- The hub also sends WebSocket pings every 20 seconds; clients only need to answer them (every WebSocket stack does).

## 11. Close codes and reconnecting

| Code | Meaning | Client |
| --- | --- | --- |
| 1000/1001/1006 | Normal, hub stopping, connection lost | Reconnect with backoff |
| 1009 | A message over 1 MiB (16 KiB before `hello` through the internet port) | Reconnect with backoff; send smaller queue windows |
| 4000 | Protocol error (bad JSON, no hello first, binary frame) | Reconnect with backoff; fix the bug |
| 4001 | No hello within 10 s (5 s through the internet port) | Reconnect with backoff |
| 4401 | Unknown token | **Stop.** Forget the credentials; the user pairs again. |
| 4403 | This device was removed (after a `revoked` message) | **Stop.** Same. |
| 4408 | Presence timeout | Reconnect at once |
| 4409 | Replaced by a newer connection of this device | **Stop** this connection (another one is live) |
| 4426 | Unsupported protocol version | **Stop.** Tell the user to update the app or the hub. |
| 4429 | Too many messages (more than 50/s sustained, 200 burst) or not reading fast enough; with much still waiting to be sent the connection ends without a code | Reconnect with backoff |

Backoff: start at 0.5 s, double each failed attempt up to 30 s, multiply by a random 0.5–1.0; reset after a connection
that stayed up 30 s. On iOS, also reconnect at once when the app comes to the foreground or the network path changes,
and let the socket go when the app is suspended without playing; the hub marks the phone offline (and freezes its state)
until it is back.

The hub's address may have changed (another lease, another network). After three failed attempts (counted across a
suspend until the next `welcome`), and every fifth after that, a client paired with a certificate pin looks for `_songless._tcp` on the local network, takes the hub whose TXT
`id` is the one it is paired with, and asks its `/v1/info` with the pin checked as always; only a hub with that id and
that certificate gets the token. The address found is kept beside the paired one, and the two are tried in turn.
The iPhone, which is often open only for a moment, looks already after the first attempt that got no answer in time.

After a reconnect: replace the local picture with the snapshot, publish the current state again, and retry an unanswered
`command.send` with the **same** `commandId` if it is still wanted. There is no replay of missed events: the snapshot is
the truth.

## 12. Errors

| Code | Where | Meaning |
| --- | --- | --- |
| `badRequest` | any | Malformed message or a field outside its limits (`message` says which) |
| `unsupportedProtocol` | hello | |
| `notAuthenticated` | before hello | |
| `unauthorized` | hello, admin | Unknown token / not allowed |
| `unknownType` | any | The hub doesn't know this message type (the connection stays open) |
| `notFound` | commands, transfer, devices, `song.ask` | No such device |
| `targetOffline` | commands, transfer, `song.ask` | |
| `targetIsSelf` | commands, transfer, `song.ask` | |
| `nothingPlaying` | transfer | The source has no track |
| `commandFailed` | commands, transfer, `song.ask` | The target said no; `reason` is its reason |
| `timeout` | commands, transfer, `song.ask` | The target didn't answer in 20 s |
| `rateLimited` | pairing, login, flood | `retryAfterMs` says when to try again |
| `invalidCode` | pairing | Wrong, used or expired code |
| `tooManyDevices` | pairing, login | |
| `invalidCredentials` | login | Wrong name or password, or no account |
| `insecureAddress` | login | A password over plain http from anywhere but loopback |
| `libraryOnly` | from the internet | This connection only syncs (section 5) |
| `homeOnly` | from the internet | This stays at home, also with remote control allowed |
| `libraryFull` | `library.put` | The library would be over 64 MiB |
| `accountExists` | admin | There is an account already |
| `partyBusy`, `noParty`, `partyUnavailable` | party | Another device has a party here / this device has none / none can open |
| `syncBusy`, `noSync`, `syncStale` | sync | Others already play together / nobody does, or not this device / the group has moved on |
| `internal` | any | A bug in the hub |

## 13. Limits

| What | Limit |
| --- | --- |
| Message | 1 MiB |
| A page of `library.sync` | 768 KiB, less with `maxBytes`; one record alone may be larger |
| Device name | 1–64 characters |
| Track: id 256, title/artist/album 500, artists 20, URL 2048, extra 16 entries (key 64, value 1024) | cut, not refused (section 6); a longer id is refused |
| Queue window, songs of a `queueNext` or `queueAdd` | 500 tracks |
| Announced commands | 64 short words |
| A song file's part / a song file | 384 KiB / 120 MiB |
| Open `song.ask` per connection | 4 |
| Messages per connection | 50/s sustained, bursts of 200 |
| Waiting to be sent to a connection | 1024 messages, 8 Mi characters together |
| Devices per hub | 64 |
| Valid pairing codes at once | 5 |
| The shared library | 64 MiB |
| Accounts per hub | 1 |
| Account name / password | 1–32 of `a-z 0-9 . _ -` / 12–128 printable ASCII characters |
| Internet port: connections / WebSockets / those before `hello` | 256 / 128 / 64 (then the oldest is dropped, not the new one) |
| Internet port: request body / headers | 4 KiB / 16 KiB |

## 14. Discovery (mDNS / DNS-SD)

On the LAN the hub advertises `<hub name>._songless._tcp.local` (RFC 6762/6763) unless started with `--no-mdns`:

- `PTR _songless._tcp.local → <hub name>._songless._tcp.local`
- `SRV <instance> → songless-<first 8 hex of hub id>.local:<port>`
- `A songless-….local → <LAN IPv4 addresses>`
- `TXT`: `v=1`, `id=<hub id>`, `tls=0|1`, `path=/v1/ws`, and `fp=<pin>` with self-signed TLS

The URL is `http(s)://<address>:<port>` with `https` when `tls=1`. iOS: `NWBrowser(for: .bonjour(type: "_songless._tcp", domain: nil), …)`
and resolve the endpoint (needs `NSBonjourServices`). The TXT `fp` is only a hint: mDNS is not authenticated, so either
pair from a pairing link or have the user compare the short fingerprint. Over Tailscale there is no mDNS; enter the
`ts.net` URL.

When the machine's network changes, the hub joins the multicast group on the new interfaces and announces itself again
with its new addresses, and new pairing links use the new address.

## 15. Security model (summary)

- No third parties, no telemetry; an account is optional and only on this hub. The hub keeps `hub.secret` (32 random bytes),
  `hub.json` (hub id, name, devices with **hashed** tokens, the account with its password as PBKDF2-SHA256 with 600,000
  rounds and a salt of its own) and, for self-signed TLS, `tls.pfx` in its data directory, owner-readable only on Unix.
- A device token is 256 random bits, sent only in `hello` over the WebSocket (never in a URL), stored on the hub as
  `HMAC-SHA256(hub secret, token)`. Removing a device deletes its hash, revokes it at once and closes its connection.
- Pairing codes are short-lived, single-use and rate-limited (section 4). Pair from a link/QR to get the pin without
  trust-on-first-use.
- All paired devices are equal: each can control, rename and remove the others and invite new ones. From the internet they
  aren't: such a connection only syncs, and with remote control allowed it still can't invite, rename or remove others, open a
  party or fetch song files. The engine decides that by the port the connection came through.
- From the internet there are two paths, `/v1/login` and `/v1/ws`, and nothing says there is a hub before a right password or
  token. TLS ends in the proxy beside the hub; a tunnel in front of it sees only encrypted bytes, addresses and times.
- Neither a typed name nor a password is ever in the log. Changing the password signs nobody out; `user logout-all` does.
- Someone with a device's token can change and delete what is shared. Remove the device, then restore a backup.
- Whoever has a backup file has `hub.secret` and `tls.pfx` and can pass as this hub. It holds no password in plain text and no
  token. Restoring one never brings a device back, so a removed one stays removed.
- The hub sees what every device plays (titles, positions). Unlike the old Convex sync, nothing is end-to-end encrypted
  between devices: the hub is yours, on your machine.
- A party's guests (section 7b) are not devices: they get no token, and their page runs on a port of its own that closes
  with the party. `--no-party` turns it off.
- Admin endpoints answer only loopback callers that present the admin key (derived from `hub.secret`), so only someone
  with access to the data directory on the hub's machine can use the CLI.
