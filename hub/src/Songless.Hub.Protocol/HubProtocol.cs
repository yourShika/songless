using System.Text.Json;
using System.Text.Json.Serialization;

namespace Songless.Hub.Protocol;

/// <summary>Constants of protocol version 1. hub/PROTOCOL.md is the normative description.</summary>
public static class HubProtocol
{
    /// <summary>The protocol version this library speaks.</summary>
    public const int Version = 1;

    public const int DefaultPort = 7843;

    /// <summary>The port a proxy or tunnel reaches from the internet. Plain HTTP, so never published itself.</summary>
    public const int DefaultInternetPort = 7844;

    /// <summary>DNS-SD service type the hub advertises over mDNS.</summary>
    public const string ServiceType = "_songless._tcp";

    public const string WebSocketPath = "/v1/ws";
    public const string InfoPath = "/v1/info";
    public const string PairPath = "/v1/pair";
    /// <summary>POST signs a device in with the hub's account; GET answers 204, so an app can ask before it sends a password.</summary>
    public const string LoginPath = "/v1/login";
    public const string AdminPairingCodePath = "/v1/admin/pairing-code";
    public const string AdminDevicesPath = "/v1/admin/devices";
    public const string AdminAccountsPath = "/v1/admin/accounts";
    public const string AdminBackupPath = "/v1/admin/backup";
    public const string AdminStatusPath = "/v1/admin/status";

    /// <summary>Largest text message either side accepts (1 MiB).</summary>
    public const int MaxMessageBytes = 1024 * 1024;

    /// <summary>Prefix of every device token, so secret scanners can recognise leaked ones.</summary>
    public const string TokenPrefix = "slh1_";

    /// <summary>The JSON settings of the wire format: camelCase names, nulls left out, unknown fields ignored.</summary>
    public static readonly JsonSerializerOptions Json = CreateJsonOptions();

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false,
            NumberHandling = JsonNumberHandling.Strict,
            // Plain UTF-8 and '+' instead of \u escapes: this JSON never ends up inside HTML.
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            // Source-generated metadata only: works in trimmed and Native AOT apps (the Windows app may be one).
            TypeInfoResolver = HubJsonContext.Default,
        };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}

/// <summary>Message types (the envelope's <c>type</c>).</summary>
public static class MessageTypes
{
    // Client to hub
    public const string Hello = "hello";
    public const string Ping = "ping";
    public const string StatePublish = "state.publish";
    public const string StateClear = "state.clear";
    public const string CommandSend = "command.send";
    public const string CommandResult = "command.result";
    public const string Transfer = "transfer";
    public const string DeviceRename = "device.rename";
    public const string DeviceRemove = "device.remove";
    public const string PairingCreate = "pairing.create";
    public const string LibrarySync = "library.sync";
    public const string LibraryPut = "library.put";
    public const string PartyOpen = "party.open";
    public const string PartyUpdate = "party.update";
    public const string PartyAct = "party.act";
    public const string PartyResult = "party.result";
    public const string PartyClose = "party.close";
    public const string SyncStart = "sync.start";
    public const string SyncJoin = "sync.join";
    public const string SyncLeave = "sync.leave";
    public const string SyncSet = "sync.set";
    public const string SyncQueue = "sync.queue";
    public const string SyncReport = "sync.report";
    public const string SongAsk = "song.ask";
    public const string SongPart = "song.part";

    // Hub to client
    public const string Welcome = "welcome";
    public const string Ok = "ok";
    public const string Error = "error";
    public const string DeviceUpdated = "device.updated";
    public const string DeviceRemoved = "device.removed";
    public const string StateChanged = "state.changed";
    public const string ActiveChanged = "active.changed";
    public const string Command = "command";
    public const string Revoked = "revoked";
    public const string LibraryChanged = "library.changed";
    public const string LibraryComing = "library.coming";
    public const string PartyChanged = "party.changed";
    public const string PartySearch = "party.search";
    public const string PartyEnded = "party.ended";
    public const string SyncChanged = "sync.changed";
    public const string SongAsked = "song.asked";
}

/// <summary>What a hub can do beyond protocol 1's core (<c>welcome.features</c>). Older hubs send none.</summary>
public static class HubFeatures
{
    /// <summary><c>library.sync</c>, <c>library.put</c> and <c>library.changed</c>: data shared by every device.</summary>
    public const string Library = "library";
    /// <summary>The hub keeps to <c>maxBytes</c> in <c>library.sync</c>, and tells of a large message before it (<c>library.coming</c>).</summary>
    public const string Pages = "pages";
    /// <summary><c>party.*</c>: the hub can serve the page guests wish for songs on.</summary>
    public const string Party = "party";
    /// <summary>Playing in sync (section 7c): <c>sync.*</c>.</summary>
    public const string Sync = "sync";
    /// <summary><c>song.ask</c>, <c>song.asked</c> and <c>song.part</c>: a downloaded song from device to device.</summary>
    public const string SongFiles = "songFiles";
}

/// <summary>What a connection may do (<c>welcome.access</c>). Missing means everything.</summary>
public static class HubAccess
{
    /// <summary>It only syncs the shared records: no playback, no commands, nothing about the other devices.</summary>
    public const string Library = "library";
}

/// <summary>The shared records the hub itself understands (PROTOCOL.md section 7a); it only stores all others.</summary>
public static class LibraryRecords
{
    /// <summary>Songless playlists. The devices take a playlist's date from its data (<c>updated</c>), so the hub limits
    /// that one too.</summary>
    public const string Playlists = "mix";
    public const string Plays = "play";
    /// <summary>The record in <see cref="Plays"/> that clears the statistics: every play up to its data's
    /// <c>before</c> (Unix ms) is gone, on the hub too.</summary>
    public const string ClearedId = "cleared";
    /// <summary>What a device measured in a song and any other can measure again: the first to go when the hub is
    /// full.</summary>
    public static readonly IReadOnlySet<string> Measurements = new HashSet<string>(StringComparer.Ordinal) { "beats", "silence" };
}

/// <summary>Error codes carried in <c>error</c> messages and HTTP error bodies.</summary>
public static class ErrorCodes
{
    public const string BadRequest = "badRequest";
    public const string UnsupportedProtocol = "unsupportedProtocol";
    public const string NotAuthenticated = "notAuthenticated";
    public const string Unauthorized = "unauthorized";
    public const string UnknownType = "unknownType";
    public const string NotFound = "notFound";
    public const string TargetOffline = "targetOffline";
    public const string TargetIsSelf = "targetIsSelf";
    public const string NothingPlaying = "nothingPlaying";
    public const string CommandFailed = "commandFailed";
    public const string Timeout = "timeout";
    public const string RateLimited = "rateLimited";
    public const string InvalidCode = "invalidCode";
    public const string TooManyDevices = "tooManyDevices";
    /// <summary><c>party.open</c>: another device has a party on this hub.</summary>
    public const string PartyBusy = "partyBusy";
    /// <summary><c>party.*</c>: this device has no party.</summary>
    public const string NoParty = "noParty";
    /// <summary><c>party.open</c>: the hub is in no private network, or no port was free.</summary>
    public const string PartyUnavailable = "partyUnavailable";
    /// <summary>Others already play together on this hub.</summary>
    public const string SyncBusy = "syncBusy";
    /// <summary>Nobody plays together, or this device doesn't play along.</summary>
    public const string NoSync = "noSync";
    /// <summary>The group is further on than the order thought.</summary>
    public const string SyncStale = "syncStale";
    /// <summary><c>/v1/login</c>: wrong name or password, and also when the hub has no account.</summary>
    public const string InvalidCredentials = "invalidCredentials";
    /// <summary><c>/v1/login</c>: a password over plain http, from anywhere but the hub's own machine.</summary>
    public const string InsecureAddress = "insecureAddress";
    /// <summary>This connection only syncs (<see cref="HubAccess.Library"/>).</summary>
    public const string LibraryOnly = "libraryOnly";
    /// <summary>Only at home, also when the hub lets devices be controlled from the internet.</summary>
    public const string HomeOnly = "homeOnly";
    /// <summary><c>library.put</c>: the shared records would get larger than the hub keeps. Nothing of the put was taken.</summary>
    public const string LibraryFull = "libraryFull";
    /// <summary>The hub has an account already; it takes one.</summary>
    public const string AccountExists = "accountExists";
    public const string Internal = "internal";
}

/// <summary>WebSocket close codes the hub uses (4000–4999 are application codes).</summary>
public static class CloseCodes
{
    /// <summary>The hub is shutting down. Reconnect with backoff.</summary>
    public const int GoingAway = 1001;
    /// <summary>The client broke the protocol (bad JSON, first message not hello). Reconnect with backoff.</summary>
    public const int ProtocolError = 4000;
    /// <summary>No hello within 10 s. Reconnect with backoff.</summary>
    public const int HelloTimeout = 4001;
    /// <summary>Unknown token. Do not reconnect: the device has to pair again.</summary>
    public const int Unauthorized = 4401;
    /// <summary>The device was removed. Do not reconnect: the device has to pair again.</summary>
    public const int Revoked = 4403;
    /// <summary>No message for the presence timeout. Reconnect at once.</summary>
    public const int PresenceTimeout = 4408;
    /// <summary>A newer connection of the same device replaced this one. Do not reconnect from this connection.</summary>
    public const int Replaced = 4409;
    /// <summary>The hub doesn't speak the requested protocol version. Do not reconnect; update the app or the hub.</summary>
    public const int UnsupportedProtocol = 4426;
    /// <summary>Too many messages, or the client didn't read fast enough. Reconnect with backoff.</summary>
    public const int RateLimited = 4429;

    /// <summary>True when a client should not reconnect after this close code without user action.</summary>
    public static bool IsTerminal(int code) => code is Unauthorized or Revoked or Replaced or UnsupportedProtocol;
}

/// <summary>Values of <see cref="Track.Provider"/>. Clients must accept values they don't know.</summary>
public static class Providers
{
    public const string YouTubeMusic = "youtubeMusic";
    public const string Spotify = "spotify";
    public const string SoundCloud = "soundcloud";
}

/// <summary>Values of <see cref="DeviceView.Kind"/>. Clients must accept values they don't know.</summary>
public static class DeviceKinds
{
    public const string IPhone = "iphone";
    public const string IPad = "ipad";
    public const string Mac = "mac";
    public const string Pc = "pc";
    public const string Android = "android";
    public const string Other = "other";

    public static readonly IReadOnlySet<string> Known = new HashSet<string>(StringComparer.Ordinal) { IPhone, IPad, Mac, Pc, Android, Other };
}

/// <summary>Values of <see cref="HubCommand.Kind"/>.</summary>
public static class CommandKinds
{
    public const string Play = "play";
    public const string Pause = "pause";
    public const string Next = "next";
    public const string Previous = "previous";
    public const string Seek = "seek";
    public const string SetVolume = "setVolume";
    public const string PlayTrack = "playTrack";

    /// <summary>The kinds every device runs (or refuses itself with <c>unsupported</c>).</summary>
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Play, Pause, Next, Previous, Seek, SetVolume, PlayTrack };

    // Only for devices that announce them in DeviceView.commands.
    public const string SetShuffle = "setShuffle";
    public const string SetRepeat = "setRepeat";
    public const string Like = "like";
    public const string QueueNext = "queueNext";
    public const string QueueAdd = "queueAdd";
    public const string PlayIndex = "playIndex";
    public const string QueueRemove = "queueRemove";
    /// <summary>Play along with the devices that play together, or stop doing so (section 7c).</summary>
    public const string SyncJoin = "syncJoin";
    public const string SyncLeave = "syncLeave";

    /// <summary>The kinds a device has to announce before anyone sends them to it.</summary>
    public static readonly IReadOnlySet<string> Announced = new HashSet<string>(StringComparer.Ordinal) { SetShuffle, SetRepeat, Like, QueueNext, QueueAdd, PlayIndex, QueueRemove, SyncJoin, SyncLeave };
}

/// <summary>Values of <see cref="CommandResultData.Reason"/> a target reports when it can't run a command.</summary>
public static class CommandFailureReasons
{
    public const string Unsupported = "unsupported";
    public const string NothingToPlay = "nothingToPlay";
    public const string ProviderUnavailable = "providerUnavailable";
    public const string PlaybackFailed = "playbackFailed";
    /// <summary><c>playIndex</c>, <c>queueRemove</c>: the song isn't in the queue any more.</summary>
    public const string NotInQueue = "notInQueue";
    public const string Failed = "failed";
}
