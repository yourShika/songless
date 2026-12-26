using System.Text.Json;
using System.Text.Json.Serialization;

namespace Songless.Hub.Protocol;

/// <summary>
/// Every WebSocket message: <c>{ "type": "...", "id": "...", "re": "...", "data": { ... } }</c>.
/// <c>id</c> is set by the sender of a request that wants a reply; <c>re</c> is set on the reply (<c>ok</c> or <c>error</c>).
/// </summary>
public sealed record Envelope
{
    public string Type { get; init; } = "";
    public string? Id { get; init; }
    public string? Re { get; init; }
    public JsonElement? Data { get; init; }

    public static Envelope Create<T>(string type, T data, string? id = null, string? re = null) => new()
    {
        Type = type,
        Id = id,
        Re = re,
        // Serialise by the runtime type, so callers holding the data as `object` work with source-generated metadata too.
        Data = data is null ? null : JsonSerializer.SerializeToElement(data, data.GetType(), HubProtocol.Json),
    };

    public static Envelope Create(string type, string? id = null, string? re = null) => new() { Type = type, Id = id, Re = re };

    /// <summary>The data as <typeparamref name="T"/>; null when the message carries none.</summary>
    public T? DataAs<T>() where T : class =>
        Data is { ValueKind: JsonValueKind.Object } element ? element.Deserialize<T>(HubProtocol.Json) : null;

    public string ToJson() => JsonSerializer.Serialize(this, HubProtocol.Json);

    public static Envelope Parse(string json) =>
        JsonSerializer.Deserialize<Envelope>(json, HubProtocol.Json) ?? throw new JsonException("null message");
}

// ---------------------------------------------------------------------------------------------------------------
// Shared shapes

public sealed record ArtistRef
{
    public string Name { get; init; } = "";
    public string? Id { get; init; }
}

public sealed record AlbumRef
{
    public string Title { get; init; } = "";
    public string? Id { get; init; }
}

/// <summary>A playable track. <c>id</c> is the provider-native id (YouTube videoId, Spotify track id, SoundCloud id).</summary>
public sealed record Track
{
    public string Id { get; init; } = "";
    public string Provider { get; init; } = "";
    public string Title { get; init; } = "";
    public List<ArtistRef> Artists { get; init; } = [];
    public AlbumRef? Album { get; init; }
    public string? ArtworkUrl { get; init; }
    public long? DurationMs { get; init; }
    /// <summary>Provider-specific values the provider needs to play the track (for example a Spotify <c>uri</c>).</summary>
    public Dictionary<string, string>? Extra { get; init; }
    /// <summary>In a queue: what the entry is on the device that sent it, <c>playlist</c>, <c>pick</c> (Autoplay or Shuffle
    /// &amp; Discover brought it) or <c>listener</c> (queued by hand). Missing: something else, or an older app.</summary>
    public string? Origin { get; init; }
}

/// <summary>A window of a device's queue: <c>tracks[index]</c> is the current track.</summary>
public sealed record QueueSnapshot
{
    public List<Track> Tracks { get; init; } = [];
    public int Index { get; init; }
    /// <summary>Length of the whole queue on the device, when the window is cut.</summary>
    public int? Total { get; init; }
    /// <summary>The place of <c>tracks[0]</c> in the device's whole queue, for commands that name an entry.</summary>
    public int? Start { get; init; }
}

/// <summary>
/// What a device is playing. Position is an anchor: <c>positionMs</c> was true at hub time <c>positionAt</c>; while
/// playing, the live position is <c>positionMs + (hubNow - positionAt) × rate</c>, clamped to the track's duration.
/// </summary>
public sealed record PlaybackState
{
    public Track? Track { get; init; }
    public long PositionMs { get; init; }
    /// <summary>Hub time (Unix ms) at which <see cref="PositionMs"/> was true. Set by the hub.</summary>
    public long? PositionAt { get; init; }
    public bool IsPlaying { get; init; }
    /// <summary>The device loads the song to play it as soon as it can (it doesn't say <see cref="IsPlaying"/> until it
    /// sounds); false: it doesn't, it stands paused there. Missing: an older app, whose load the others guess.</summary>
    public bool? Loading { get; init; }
    /// <summary>How fast the position moves while playing (0.25…4), when the song plays at another tempo. Missing: 1.</summary>
    public double? Rate { get; init; }
    /// <summary>0…1.</summary>
    public double? Volume { get; init; }
    public bool? Shuffle { get; init; }
    /// <summary><c>off</c>, <c>all</c> or <c>one</c>.</summary>
    public string? Repeat { get; init; }
    public QueueSnapshot? Queue { get; init; }
    /// <summary>Whether the track is liked there; missing when the device can't like it.</summary>
    public bool? Liked { get; init; }
    /// <summary>The device paused and offers its playback to the others (its screen was locked).</summary>
    public bool? Offered { get; init; }
    /// <summary>Hub time (Unix ms) at which the listener last used this device for playback; a device that doesn't play takes
    /// over what was used last (<see cref="SessionFollow"/>). Missing: not to be taken over (a Private Session, an older app).</summary>
    public long? PlayedAt { get; init; }
    /// <summary>Hub time (Unix ms) of the publish. Set by the hub.</summary>
    public long? UpdatedAt { get; init; }

    /// <summary>The position at hub time <paramref name="hubNow"/>.</summary>
    public long LivePositionMs(long hubNow)
    {
        var position = PositionMs;
        if (IsPlaying && PositionAt is { } at) position += Moved(hubNow - at, Rate);
        if (Track?.DurationMs is { } duration && duration > 0) position = Math.Min(position, duration);
        return Math.Max(0, position);
    }

    /// <summary>How far a song playing at <paramref name="rate"/> gets in that much time.</summary>
    public static long Moved(long milliseconds, double? rate)
    {
        var passed = Math.Max(0, milliseconds);
        return rate is { } tempo ? (long)(passed * Math.Clamp(tempo, 0.25, 4)) : passed;
    }
}

/// <summary>A device as every client sees it.</summary>
public sealed record DeviceView
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Kind { get; init; } = DeviceKinds.Other;
    public string? Model { get; init; }
    public string? AppVersion { get; init; }
    public bool Online { get; init; }
    /// <summary>Unix ms.</summary>
    public long LastSeenAt { get; init; }
    /// <summary>Unix ms.</summary>
    public long PairedAt { get; init; }
    /// <summary>The announced commands (<see cref="CommandKinds.Announced"/>) the device runs, while it's online. Missing
    /// for a device or a hub that doesn't know them.</summary>
    public List<string>? Commands { get; init; }
    /// <summary>The device is connected only to sync (<see cref="HubAccess.Library"/>); <see cref="Online"/> stays false,
    /// so nobody offers it for playback. Missing otherwise.</summary>
    public bool? Syncing { get; init; }

    /// <summary>Whether the device runs <paramref name="kind"/>: everyone runs the first seven, the others only when it
    /// said so.</summary>
    public bool Runs(string kind) => CommandKinds.All.Contains(kind) || Commands?.Contains(kind) == true;
}

/// <summary>What a device says about itself when pairing, when signing in and in hello.</summary>
public sealed record DeviceInfo
{
    public string Name { get; init; } = "";
    public string Kind { get; init; } = DeviceKinds.Other;
    public string? Model { get; init; }
    public string? AppVersion { get; init; }
    /// <summary>In hello: the commands beyond the first seven this device runs.</summary>
    public List<string>? Commands { get; init; }
    /// <summary>Made once per installation (16–64 letters, digits and dashes): signing in again reuses the device's entry
    /// instead of adding another.</summary>
    public string? InstallId { get; init; }
}

public sealed record HubInfo
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
}

/// <summary>A remote command. Fields beyond <c>kind</c> depend on the kind (see PROTOCOL.md).</summary>
public sealed record HubCommand
{
    public string Kind { get; init; } = "";
    /// <summary><c>seek</c>, <c>playTrack</c>: position in ms.</summary>
    public long? PositionMs { get; init; }
    /// <summary><c>playTrack</c>: hub time at which <see cref="PositionMs"/> was true (added by the hub on transfers).</summary>
    public long? PositionAt { get; init; }
    /// <summary><c>playTrack</c>: how fast the position moved on since (0.25…4; added by the hub on transfers). Missing: 1.</summary>
    public double? Rate { get; init; }
    /// <summary><c>setVolume</c>: 0…1.</summary>
    public double? Volume { get; init; }
    /// <summary><c>playTrack</c>: the track to play. <c>like</c>: the song. <c>playIndex</c>, <c>queueRemove</c>: the song
    /// expected at <see cref="Index"/>.</summary>
    public Track? Track { get; init; }
    /// <summary><c>playTrack</c>: the queue to load, with <see cref="Index"/> the track's place in it.</summary>
    public List<Track>? Queue { get; init; }
    /// <summary><c>playTrack</c>: the track's place in <see cref="Queue"/>. <c>playIndex</c>, <c>queueRemove</c>: the
    /// entry's place in the device's whole queue.</summary>
    public int? Index { get; init; }
    /// <summary><c>playTrack</c>: start playing (default true) or only cue paused.</summary>
    public bool? Play { get; init; }
    /// <summary><c>setShuffle</c></summary>
    public bool? Shuffle { get; init; }
    /// <summary><c>setRepeat</c>: <c>off</c>, <c>all</c> or <c>one</c>.</summary>
    public string? Repeat { get; init; }
    /// <summary><c>like</c>: like the song, or take the like back.</summary>
    public bool? Liked { get; init; }
    /// <summary><c>queueNext</c>, <c>queueAdd</c>: the songs, in order.</summary>
    public List<Track>? Tracks { get; init; }
    /// <summary>Set by the hub when the command is part of a transfer.</summary>
    public string? TransferId { get; init; }
}

// ---------------------------------------------------------------------------------------------------------------
// Message data, client to hub

public sealed record HelloData
{
    public string Token { get; init; } = "";
    public int Protocol { get; init; }
    /// <summary>Optional updates of the device's model and app version (the name changes with device.rename).</summary>
    public DeviceInfo? Device { get; init; }
}

public sealed record StatePublishData
{
    public PlaybackState State { get; init; } = new();
}

public sealed record CommandSendData
{
    public string Target { get; init; } = "";
    public HubCommand Command { get; init; } = new();
    /// <summary>Client-chosen id (1–64 chars) that makes a retry after a reconnect run once.</summary>
    public string? CommandId { get; init; }
}

public sealed record CommandResultData
{
    public string CommandId { get; init; } = "";
    public bool Ok { get; init; }
    public string? Reason { get; init; }
    public string? Message { get; init; }
}

public sealed record TransferData
{
    public string From { get; init; } = "";
    public string To { get; init; } = "";
    /// <summary>Overrides the position (ms) the target starts at. Default: the source's live position.</summary>
    public long? PositionMs { get; init; }
    /// <summary>Start playing on the target (default true) or only cue it paused there.</summary>
    public bool? Play { get; init; }
}

public sealed record DeviceRenameData
{
    public string DeviceId { get; init; } = "";
    public string Name { get; init; } = "";
}

public sealed record DeviceRemoveData
{
    public string DeviceId { get; init; } = "";
}

// ---------------------------------------------------------------------------------------------------------------
// Message data, hub to client

public sealed record DeviceStateEntry
{
    public string DeviceId { get; init; } = "";
    public PlaybackState? State { get; init; }
}

public sealed record Snapshot
{
    public List<DeviceView> Devices { get; init; } = [];
    public List<DeviceStateEntry> States { get; init; } = [];
    public string? ActiveDeviceId { get; init; }
}

public sealed record WelcomeData
{
    public int Protocol { get; init; }
    public string DeviceId { get; init; } = "";
    public HubInfo Hub { get; init; } = new();
    /// <summary>Hub clock, Unix ms.</summary>
    public long ServerTime { get; init; }
    public int HeartbeatSeconds { get; init; }
    public int PresenceTimeoutSeconds { get; init; }
    public Snapshot Snapshot { get; init; } = new();
    /// <summary>See <see cref="HubFeatures"/>.</summary>
    public List<string> Features { get; init; } = [];
    /// <summary>Where the hub answers away from home: its addresses in a Tailscale network (<see cref="Tailnet"/>) with its
    /// scheme and port, or what its owner named (<c>--away-url</c>). Devices keep the first and try it when the others don't
    /// answer. Null when there is none.</summary>
    public List<string>? AwayUrls { get; init; }
    /// <summary>True when this connection came in through the internet port, else missing.</summary>
    public bool? Internet { get; init; }
    /// <summary>What this connection may do (<see cref="HubAccess"/>). Missing: everything.</summary>
    public string? Access { get; init; }
    /// <summary>Where the hub answers at home; only told through the internet port.</summary>
    public HomeAddress? Home { get; init; }
    /// <summary>The hub's https address on the internet, with a certificate the system trusts. Never one of
    /// <see cref="AwayUrls"/>: older apps would pin it and take it for the own network. Null when it has none (any more).</summary>
    public string? InternetUrl { get; init; }
}

/// <summary>The hub's address at home. It counts only with https and the certificate's pin: without them an app would hand its
/// token to whatever has that private address in somebody else's network.</summary>
public sealed record HomeAddress
{
    public string Url { get; init; } = "";
    public string? Fingerprint { get; init; }
}

// ---------------------------------------------------------------------------------------------------------------
// Library: records every device shares (Songless playlists, plays, …)

/// <summary>
/// One shared record. <c>collection</c> names its kind (<c>"mix"</c>, <c>"play"</c>, …; the hub doesn't look inside),
/// <c>id</c> is unique within it. The newest <c>updatedAt</c> wins; a removal keeps a record with <c>deleted</c> and no
/// data, so other devices learn of it. <c>revision</c> is the hub's counter at the record's last change.
/// </summary>
public sealed record LibraryRecord
{
    public string Collection { get; init; } = "";
    public string Id { get; init; } = "";
    /// <summary>Unix ms, the device's clock at the change.</summary>
    public long UpdatedAt { get; init; }
    public bool Deleted { get; init; }
    public JsonElement? Data { get; init; }
    /// <summary>Set by the hub.</summary>
    public long Revision { get; init; }
    /// <summary>The device that made the change (set by the hub).</summary>
    public string? DeviceId { get; init; }
}

public sealed record LibrarySyncData
{
    /// <summary>The revision the device has; 0 for everything.</summary>
    public long Since { get; init; }
    public int? Limit { get; init; }
    /// <summary>About how many bytes the page may have, less than usual, for a slow line. One record alone may be bigger.</summary>
    public int? MaxBytes { get; init; }
}

public sealed record LibrarySyncResult
{
    public List<LibraryRecord> Records { get; init; } = [];
    /// <summary>The newest revision in <c>records</c> (or <c>since</c> when there are none): the next <c>since</c>.</summary>
    public long Revision { get; init; }
    /// <summary>More records follow: ask again from <c>revision</c>.</summary>
    public bool More { get; init; }
    /// <summary>This library's id: another one than before means it was started again (its file was lost), also when the new
    /// one's revisions have passed the old ones. Null from a hub from before.</summary>
    public string? Library { get; init; }
}

public sealed record LibraryPutData
{
    public List<LibraryRecord> Records { get; init; } = [];
}

public sealed record LibraryPutResult
{
    /// <summary>The hub's revision after the put.</summary>
    public long Revision { get; init; }
    /// <summary>How many records were newer than the hub's and taken.</summary>
    public int Applied { get; init; }
}

public sealed record LibraryChangedData
{
    public List<LibraryRecord> Records { get; init; } = [];
    public long Revision { get; init; }
}

/// <summary>To a device that asked for small pages: the next message is a large one. Not every platform sees it come in, so this
/// says how long that may take.</summary>
public sealed record LibraryComingData
{
    /// <summary>About how many bytes it has.</summary>
    public int Bytes { get; init; }
}

public sealed record ErrorData
{
    public string Code { get; init; } = "";
    public string? Message { get; init; }
    public long? RetryAfterMs { get; init; }
    /// <summary><c>commandFailed</c>: the target's reason.</summary>
    public string? Reason { get; init; }
}

public sealed record PongData
{
    public long ServerTime { get; init; }
}

public sealed record DeviceUpdatedData
{
    public DeviceView Device { get; init; } = new();
}

public sealed record DeviceRemovedData
{
    public string DeviceId { get; init; } = "";
}

public sealed record StateChangedData
{
    public string DeviceId { get; init; } = "";
    public PlaybackState? State { get; init; }
}

public sealed record ActiveChangedData
{
    public string? DeviceId { get; init; }
}

public sealed record CommandData
{
    public string CommandId { get; init; } = "";
    /// <summary>The device that sent the command (for a transfer, the device that asked for it).</summary>
    public string From { get; init; } = "";
    public HubCommand Command { get; init; } = new();
    /// <summary>Hub time after which the hub no longer waits for the result.</summary>
    public long ExpiresAt { get; init; }
}

public sealed record CommandAckData
{
    public string CommandId { get; init; } = "";
}

public sealed record TransferResultData
{
    public string TransferId { get; init; } = "";
    public string From { get; init; } = "";
    public string To { get; init; } = "";
    public long PositionMs { get; init; }
    public bool SourcePaused { get; init; }
}

public sealed record PairingCodeData
{
    public string Code { get; init; } = "";
    public long ExpiresAt { get; init; }
    /// <summary><c>songless://pair?…</c>, for a QR code.</summary>
    public string? Uri { get; init; }
    /// <summary>SHA-256 of the TLS certificate's public key (base64), when the hub terminates TLS itself.</summary>
    public string? Fingerprint { get; init; }
    public string? HubUrl { get; init; }
}

public sealed record RevokedData
{
    public string Reason { get; init; } = "";
}

// ---------------------------------------------------------------------------------------------------------------
// HTTP bodies

public sealed record HubInfoResponse
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public List<int> Protocols { get; init; } = [HubProtocol.Version];
    public bool Tls { get; init; }
    public string? Fingerprint { get; init; }
    /// <summary>Whether the hub has an account to sign in with. Missing: a hub from before accounts.</summary>
    public bool? SignIn { get; init; }
}

public sealed record PairRequest
{
    public string Code { get; init; } = "";
    public DeviceInfo Device { get; init; } = new();
}

public sealed record PairResponse
{
    public string DeviceId { get; init; } = "";
    public string Token { get; init; } = "";
    public HubInfo Hub { get; init; } = new();
}

/// <summary>POST <see cref="HubProtocol.LoginPath"/>.</summary>
public sealed record LoginRequest
{
    public string Name { get; init; } = "";
    public string Password { get; init; } = "";
    public DeviceInfo? Device { get; init; }

    // Neither one: a password also ends up in the name field.
    public override string ToString() => "LoginRequest { Name = <redacted>, Password = <redacted> }";
}

public sealed record LoginResponse
{
    public string DeviceId { get; init; } = "";
    public string Token { get; init; } = "";
    public HubInfo Hub { get; init; } = new();
    /// <summary>As in <see cref="WelcomeData"/>, like the fields below.</summary>
    public bool? Internet { get; init; }
    public string? Access { get; init; }
    public HomeAddress? Home { get; init; }
    public List<string>? AwayUrls { get; init; }
    public string? InternetUrl { get; init; }

    public override string ToString() => $"LoginResponse {{ DeviceId = {DeviceId}, Token = <redacted> }}";
}

/// <summary>Admin: a new account, or (without the name) a new password for one.</summary>
public sealed record AccountRequest
{
    public string? Name { get; init; }
    public string Password { get; init; } = "";

    public override string ToString() => "AccountRequest { Password = <redacted> }";
}

public sealed record AccountView
{
    public string Name { get; init; } = "";
    /// <summary>Unix ms.</summary>
    public long CreatedAt { get; init; }
    /// <summary>How many devices are signed in with it.</summary>
    public int Devices { get; init; }
}

public sealed record BackupResult
{
    public string File { get; init; } = "";
}

/// <summary>What <c>info</c> shows of a running hub.</summary>
public sealed record AdminStatus
{
    /// <summary>The account's name; null when there is none.</summary>
    public string? Account { get; init; }
    public string? InternetUrl { get; init; }
    /// <summary>Unix ms, like the other times here.</summary>
    public long? LastBackupAt { get; init; }
    public long LibraryBytes { get; init; }
    /// <summary>Sign-ins refused since the start, per door.</summary>
    public int RefusedHome { get; init; }
    public int RefusedInternet { get; init; }
    public long? LastRefusedAt { get; init; }
    public string? LastSignInDevice { get; init; }
    public long? LastSignInAt { get; init; }
}

public sealed record HttpError
{
    public ErrorData Error { get; init; } = new();
}

/// <summary>Source-generated JSON metadata for every wire type (no reflection, trim- and AOT-safe).</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(Envelope))]
[JsonSerializable(typeof(HelloData))]
[JsonSerializable(typeof(StatePublishData))]
[JsonSerializable(typeof(CommandSendData))]
[JsonSerializable(typeof(CommandResultData))]
[JsonSerializable(typeof(TransferData))]
[JsonSerializable(typeof(DeviceRenameData))]
[JsonSerializable(typeof(DeviceRemoveData))]
[JsonSerializable(typeof(WelcomeData))]
[JsonSerializable(typeof(ErrorData))]
[JsonSerializable(typeof(PongData))]
[JsonSerializable(typeof(DeviceUpdatedData))]
[JsonSerializable(typeof(DeviceRemovedData))]
[JsonSerializable(typeof(StateChangedData))]
[JsonSerializable(typeof(ActiveChangedData))]
[JsonSerializable(typeof(CommandData))]
[JsonSerializable(typeof(CommandAckData))]
[JsonSerializable(typeof(TransferResultData))]
[JsonSerializable(typeof(PairingCodeData))]
[JsonSerializable(typeof(RevokedData))]
[JsonSerializable(typeof(HubInfoResponse))]
[JsonSerializable(typeof(PairRequest))]
[JsonSerializable(typeof(PairResponse))]
[JsonSerializable(typeof(HttpError))]
[JsonSerializable(typeof(HomeAddress))]
[JsonSerializable(typeof(LoginRequest))]
[JsonSerializable(typeof(LoginResponse))]
[JsonSerializable(typeof(AccountRequest))]
[JsonSerializable(typeof(AccountView))]
[JsonSerializable(typeof(List<AccountView>))]
[JsonSerializable(typeof(IReadOnlyList<AccountView>))]
[JsonSerializable(typeof(BackupResult))]
[JsonSerializable(typeof(AdminStatus))]
[JsonSerializable(typeof(List<DeviceView>))]
[JsonSerializable(typeof(IReadOnlyList<DeviceView>))]
[JsonSerializable(typeof(PlaybackState))]
[JsonSerializable(typeof(HubCommand))]
[JsonSerializable(typeof(LibrarySyncData))]
[JsonSerializable(typeof(LibrarySyncResult))]
[JsonSerializable(typeof(LibraryPutData))]
[JsonSerializable(typeof(LibraryPutResult))]
[JsonSerializable(typeof(LibraryChangedData))]
[JsonSerializable(typeof(LibraryComingData))]
[JsonSerializable(typeof(PartyOpenData))]
[JsonSerializable(typeof(PartyUpdateData))]
[JsonSerializable(typeof(PartyActData))]
[JsonSerializable(typeof(PartyResultData))]
[JsonSerializable(typeof(PartyChangedData))]
[JsonSerializable(typeof(SyncStartData))]
[JsonSerializable(typeof(SyncSetData))]
[JsonSerializable(typeof(SyncQueueData))]
[JsonSerializable(typeof(SyncReportData))]
[JsonSerializable(typeof(SyncChangedData))]
[JsonSerializable(typeof(PartySearchData))]
[JsonSerializable(typeof(PartyEndedData))]
[JsonSerializable(typeof(SongAskData))]
[JsonSerializable(typeof(SongAskedData))]
[JsonSerializable(typeof(SongPartData))]
internal sealed partial class HubJsonContext : JsonSerializerContext;
