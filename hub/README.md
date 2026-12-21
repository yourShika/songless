# Songless Hub

A small, self-hosted relay that lets your Songless devices (the iPhone app, the Windows app) see each other and control
playback across devices, like Spotify Connect's "play on this device":

- a list of your devices, online or offline and when they were last seen;
- what each one is playing (track, position, volume, queue), live on the others;
- remote control of any device: play, pause, next, previous, seek, volume, play a track or queue;
- **transfer**: move what one device plays to another, at the same position; the first one pauses;
- which device is the active one;
- a party: guests in the same Wi-Fi scan a QR code, wish for songs and vote on a small page the hub serves for the phone
  that plays (the Windows app serves it itself);
- for devices that play in sync: one queue and one clock;
- if a device shares them: the same Songless playlists, folders, plays, Flow transitions, songs' settings and more on every
  device ([the whole list](#what-the-hub-stores)).

No accounts, no cloud, no telemetry, no third-party services. It replaces the hosted Convex + Clerk sync of OpenMusic
for presence and remote control. Devices pair with a one-time code; everything else is in [PROTOCOL.md](PROTOCOL.md).

Written in C# on .NET 10. Runs on Linux, Windows and macOS, in Docker or directly, or inside the Windows app.

| Project | What |
| --- | --- |
| `src/Songless.Hub.Protocol` | Wire types, constants, pairing links, a small DNS codec (no dependencies) |
| `src/Songless.Hub` | The hub: pairing, registry, state fan-out, commands, transfer, persistence, Kestrel host, mDNS responder |
| `src/Songless.Hub.Server` | The console host and its admin commands |
| `src/Songless.Hub.Client` | Client library for .NET apps (the Windows app): pairing, pinning, reconnects, discovery |
| `tests/Songless.Hub.Tests` | xunit tests |
| `tests/Songless.Hub.Smoke` | End-to-end smoke test against the real server binary |

No NuGet packages beyond the .NET 10 SDK and the ASP.NET Core shared framework (tests use xunit).

## Quick start (run directly)

```bash
cd hub
dotnet run --project src/Songless.Hub.Server -- run --data ./data --tls self-signed
```

The log shows a pairing code (8 digits, valid 5 minutes, one use), the hub's address, the certificate fingerprint and a
`songless://pair?…` link while no device is paired. Later, make a code with:

```bash
dotnet run --project src/Songless.Hub.Server -- pair --data ./data
```

Other admin commands: `devices` (list), `remove <id>` (revoke a device), `info` (hub id, certificate pin). They talk to
the running hub over loopback with a key derived from `data/hub.secret`, so they work only on the hub's machine, for a
user who can read its data directory (and only while the hub listens on loopback: `--bind` `*`, `localhost` or `127.0.0.1`).

### Options

Each option can also come from an environment variable.

| Option | Environment | Default | |
| --- | --- | --- | --- |
| `--data DIR` | `SONGLESS_HUB_DATA` | `./data` | `hub.json`, `hub.secret`, `tls.pfx` |
| `--port N` | `SONGLESS_HUB_PORT` | `7843` | |
| `--bind ADDR` | `SONGLESS_HUB_BIND` | `*` | `127.0.0.1` behind a reverse proxy |
| `--tls MODE` | `SONGLESS_HUB_TLS` | `none` | `none`, `self-signed`, or a path to a `.pfx` |
| `--tls-password PW` | `SONGLESS_HUB_TLS_PASSWORD` | | for a `.pfx` |
| `--name NAME` | `SONGLESS_HUB_NAME` | `Songless Hub (<machine>)` | shown on devices and in mDNS |
| `--public-url URL` | `SONGLESS_HUB_PUBLIC_URL` | first LAN address | what pairing links point to |
| `--away-url URL` | `SONGLESS_HUB_AWAY_URL` | the machine's Tailscale addresses | where devices reach the hub away from home |
| `--trusted-proxy IP` | `SONGLESS_HUB_TRUSTED_PROXIES` | loopback | whose `X-Forwarded-For` counts for rate limits |
| `--no-mdns` | `SONGLESS_HUB_MDNS=0` | on | LAN discovery as `_songless._tcp` |
| `--no-party` | `SONGLESS_HUB_PARTY=0` | on; in a container off until set to `1` | no party pages for guests |
| `--party-port N` | `SONGLESS_HUB_PARTY_PORT` | `7847` | open only while a party runs; a firewall may have to allow it |
| `--log-level L` | `SONGLESS_HUB_LOG_LEVEL` | `Information` | |

## Away from home (Tailscale)

Install [Tailscale](https://tailscale.com) on the hub's computer and on your phones and PCs, and sign in to the same
account on all of them. Nothing else to set up and no port to open on the router: the hub sees its Tailscale address
and tells every device at its next connection. At home they keep using the local address; away from home, when that
doesn't answer, they reach the hub through Tailscale. Settings › Devices & Hub shows it under "Away from Home".

A hub in a container doesn't see the machine's Tailscale address: pass it with `--away-url https://100.x.y.z:7843`
(or the machine's `*.ts.net` name).

## Which TLS setup?

The device token is what lets a device control your others, so it should not travel in clear text.

1. **Tailscale Serve (recommended if you use Tailscale).** The hub listens on loopback with plain HTTP; Tailscale gives
   it a real certificate on `https://<machine>.<tailnet>.ts.net`, which the iPhone trusts like any website, from home and
   away. No pinning, no App Transport Security exceptions.
   ```bash
   Songless.Hub.Server run --bind 127.0.0.1 --tls none --public-url https://<machine>.<tailnet>.ts.net
   tailscale serve --bg --https=443 http://127.0.0.1:7843
   ```
   (`tailscale serve` as a normal user needs `sudo tailscale set --operator=$USER` once.) Tailscale Serve passes
   WebSockets through. There is no mDNS over Tailscale; enter the URL or use the pairing link.
2. **A reverse proxy you already run** (Caddy, nginx, Traefik) with a real certificate: same as above; proxy `/` with
   WebSocket upgrade to `127.0.0.1:7843`. If the proxy runs elsewhere, pass its address with `--trusted-proxy`.
   Caddy: `hub.example.org { reverse_proxy 127.0.0.1:7843 }`.
3. **Self-signed (`--tls self-signed`, good on the LAN).** The hub makes an ECDSA P-256 certificate on first run and
   devices pin its public key when they pair. Pair from the pairing link (QR code) and the pin comes with it; typing the
   address and code by hand, the app shows the fingerprint (`4EA3 D723 457A F949`) to compare with the hub's log. The
   key never changes (renewals reuse it), so the pin stays valid.
4. **Plain HTTP (`--tls none`) on the LAN.** Works (the iPhone app needs `NSAllowsLocalNetworking`), but anyone on the
   network can read the tokens. Only on a network you trust.

Details for app developers, including the Swift pinning code: [PROTOCOL.md, section 3](PROTOCOL.md#3-tls-and-what-an-iphone-can-trust).

## On a Linux server without root (systemd user service)

The server needs no root and no system packages: publish a self-contained build (it carries the .NET runtime) on any
machine with the .NET 10 SDK, copy it over, and run it as a user service.

```bash
# On the build machine (Windows or Linux), from hub/:
dotnet publish src/Songless.Hub.Server -c Release -r linux-x64 --self-contained -o publish/linux-x64
scp -r publish/linux-x64 server:songless-hub        # or: tar it, copy, untar

# On the server:
chmod +x ~/songless-hub/Songless.Hub.Server
mkdir -p ~/.config/systemd/user
cp songless-hub.service ~/.config/systemd/user/     # hub/deploy/songless-hub.service
systemctl --user daemon-reload
systemctl --user enable --now songless-hub
journalctl --user -u songless-hub -f                # the pairing code is in here
~/songless-hub/Songless.Hub.Server pair --data ~/.local/share/songless-hub
```

- A user service stops when you log out unless lingering is on: `loginctl enable-linger $USER` (on some systems this
  needs an administrator once).
- Port 7843 is above 1024, so no privileges are needed; a firewall (`ufw`) may still have to allow it for the LAN.
- Edit `ExecStart` in the unit for other options (for example `--tls none --bind 127.0.0.1` behind Tailscale Serve).
- Framework-dependent instead: install the ASP.NET Core 10 runtime into your home directory with Microsoft's
  `dotnet-install.sh --channel 10.0 --runtime aspnetcore --install-dir ~/.dotnet`, publish without `-r`/`--self-contained`,
  and run `~/.dotnet/dotnet ~/songless-hub/Songless.Hub.Server.dll run …`.
- Back up `~/.local/share/songless-hub`. Losing `hub.secret` invalidates every device token (pair again); losing `tls.pfx`
  changes the pin.

## Docker

```bash
cd hub
docker compose up -d
docker compose logs hub                                   # pairing code
docker compose exec hub dotnet Songless.Hub.Server.dll pair
```

The image (`Dockerfile`) is multi-stage, runs as the non-root `app` user and keeps its data in the `/data` volume.

**Before the first start, edit `compose.yaml`:** put your machine's address into `SONGLESS_HUB_PUBLIC_URL` (the file has
the example `https://192.168.1.10:7843`). In Docker's default bridge network the container can't see the LAN, so pairing
links and the party's QR code take the address from there, and mDNS is off. With `network_mode: host` (Linux) the hub finds
the address itself and mDNS works; then leave that variable and `ports:` out and set `SONGLESS_HUB_MDNS: "1"`.

**Parties** (opened on an iPhone) need three things, all in `compose.yaml`. A file of your own from before needs them
added; until then the iPhone doesn't offer parties.

| In `compose.yaml` | Why |
| --- | --- |
| `SONGLESS_HUB_PARTY: "1"` | In a container parties are off until you set this. |
| `SONGLESS_HUB_PUBLIC_URL: https://192.168.1.10:7843` | Has to name the machine's private IP address, not a host name. With the host's network it can be left out. |
| `ports:` with `"7847:7847"` | The guests' page. The firewall of the machine has to allow it too. |

Docker may show the hub its own gateway instead of the guests' addresses, so use the host's network if strangers could
reach the machine. Why a hub offers no parties is in its log (`docker compose logs hub`).

For Tailscale Serve or a reverse proxy set `SONGLESS_HUB_TLS: none` and publish the port on `127.0.0.1` only. To update,
get the newer source and run `docker compose up -d --build`; the `/data` volume stays, and with it the pairings.

## Embedding (the Windows app)

```csharp
await using var hub = await SonglessHub.StartAsync(new HubOptions
{
    DataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Songless", "Hub"),
    Tls = HubTlsMode.SelfSigned,
    Name = "Songless Hub (Desktop)",
}, loggerFactory);
hub.PairingCodeCreated += code => ShowPairingQr(code.Uri!);   // or hub.CreatePairingCode() on demand
// hub.Devices, hub.RemoveDevice(id), hub.Port, hub.Fingerprint, hub.StopAsync()
```

`Songless.Hub` references the ASP.NET Core shared framework (`Microsoft.AspNetCore.App`); a self-contained app publish
carries it. On first start Windows Defender Firewall asks whether to allow incoming connections; the app should explain
why. The app's own client then connects to its own hub like any other device (`HubPairing.PairAsync(hub.LocalUrl, hub.CreatePairingCode().Code, …)`).

The client side, for any .NET app:

```csharp
if (!PairingUri.TryParse(scannedOrPastedLink, out var link)) return;     // songless://pair?…
var credentials = await HubPairing.PairAsync(link!, new DeviceInfo { Name = "Desktop", Kind = DeviceKinds.Pc });
// store credentials (the token is a secret), then on every start:
var client = new HubClient(credentials, new HubClientOptions
{
    Device = new DeviceInfo { Kind = DeviceKinds.Pc, AppVersion = "1.0" },
    CommandHandler = async (command, ct) => await player.RunAsync(command, ct),   // returns CommandResultData
});
client.PlaybackChanged += (deviceId, state) => …;   // events fire on background threads
client.Revoked += _ => ForgetCredentials();
client.Start();
await client.PublishStateAsync(current);                  // on every play/pause/seek/track/volume/queue change
await client.TransferAsync(fromDeviceId, client.DeviceId); // "play here"
var hubs = await HubDiscovery.BrowseAsync(TimeSpan.FromSeconds(3));   // LAN discovery
```

## Tests

```bash
dotnet test tests/Songless.Hub.Tests
dotnet build && dotnet tests/Songless.Hub.Smoke/bin/Debug/net10.0/Songless.Hub.Smoke.dll \
    --server src/Songless.Hub.Server/bin/Debug/net10.0/Songless.Hub.Server.dll [--tls] [--skip-mdns]
```

The unit tests drive the engine with a manual clock (pairing limits, expiry, auth, presence timeout, fan-out, command
routing, transfer) and the real host over loopback (pairing over HTTP, pinned TLS, reconnect after a hub restart). The
smoke test starts the real server binary, pairs two fake devices through the `pair` command and the client library, and
walks through state, commands, transfer, mDNS discovery, `devices` and `remove`.

## What the hub stores

| File | Contents |
| --- | --- |
| `hub.secret` | 32 random bytes made on first run. Keys the token hashes, the admin key and the certificate file's password. |
| `hub.json` | Hub id and name; per device: id, name, kind, model, app version, paired and last-seen times, `HMAC-SHA256(secret, token)` |
| `library.json` | What devices that share it have in common (never a sign-in): Songless playlists with their rules (smart ones) and service address (linked ones), folders and pins with the names of the services' playlists and albums in them, plays, Flow transitions, songs and artists not to suggest, Finds, Your Mix of the last days, songs' start, end, tempo, Canvas, lyrics choice and translation, the equalizer, measured beats and silences |
| `tls.pfx` | The self-signed certificate and its key (self-signed mode only) |
| `runtime.json` | Port and TLS of the running hub, for the admin commands; deleted on shutdown |

A damaged `library.json` doesn't stop the hub: it is moved to `library.broken-<date>-<time>.json` (for whoever wants to
look into it), the hub starts with a new, empty library, and the devices that share send what they have again (they see
the new library id). A damaged `hub.json` or `hub.secret` stops the start with a message and is left as it is: put back a
copy from a backup, or move it away to start a new hub with which every device pairs again. The hub doesn't take an older
copy by itself, because a device removed since would come back with it.

What goes from one device to another (downloaded and played songs, lyrics, Canvas clips, playlists, albums; on by default, only encrypted and in the local network; each app's
Get What’s Saved From Your Devices turns it off) are passed on and never stored.

Playback states, the queue of devices that play in sync, and a party's guests, wishes and votes live in memory only;
devices publish their states again when they reconnect. On Unix every file is readable by
its owner only.

## License

MIT, like the rest of Songless.
