using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Songless.Hub.Pairing;
using Songless.Hub.Protocol;
using Songless.Hub.Storage;

namespace Songless.Hub.Engine;

/// <summary>Result of an HTTP pairing request.</summary>
internal readonly record struct PairOutcome(int Status, PairResponse? Response, ErrorData? Error);

/// <summary>
/// The hub's state machine, independent of the transport: devices, sessions, published states, the active device,
/// commands and transfers, pairing and presence. All state is guarded by one lock; nothing awaits while holding it.
/// </summary>
internal sealed partial class HubEngine
{
    private readonly object _gate = new();
    private readonly HubStore _store;
    private readonly HubOptions _options;
    private readonly ILogger _log;
    private readonly PairingManager _pairing;
    private readonly LibraryStore _library;
    private long _lastLibrarySave;

    private readonly Dictionary<string, DeviceRecord> _devices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DeviceRecord> _byTokenHash = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HubSession> _online = new(StringComparer.Ordinal);
    /// <summary>The connections that only sync (<see cref="HubSession.LibraryOnly"/>). Never in <see cref="_online"/>, so whatever
    /// looks for a target or tells everybody leaves them out by itself. A device has one connection in both together.</summary>
    private readonly Dictionary<string, HubSession> _syncing = new(StringComparer.Ordinal);
    private readonly HashSet<HubSession> _sessions = [];
    private readonly Dictionary<string, PlaybackState> _states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PendingCommand> _pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Task<CommandOutcome> Task, string CommandId, long ExpiresAt)> _dedupe = new(StringComparer.Ordinal);
    private readonly SyncRoom _sync;
    /// <summary>Transfers by their target: under way, or failed because the target dropped off or didn't answer in time
    /// (<see cref="OpenTransfer"/>).</summary>
    private readonly Dictionary<string, OpenTransfer> _transfers = new(StringComparer.Ordinal);
    private string? _activeDeviceId;
    private bool _dirty;
    private bool _saidLibraryIsLarge;
    private long _lastSave;

    public static readonly string Version =
        typeof(HubEngine).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    /// <summary>The version and the code it was built from, which changes far more often than the number. The compiler makes both ids
    /// from the sources, so the same code built again has the same.</summary>
    internal static readonly string Build =
        $"{Version}+{typeof(HubEngine).Module.ModuleVersionId.ToString("N")[..8]}.{typeof(HubProtocol).Module.ModuleVersionId.ToString("N")[..8]}";

    public HubEngine(HubStore store, HubOptions options, ILogger log)
    {
        _store = store;
        _options = options;
        _log = log;
        _pairing = new PairingManager(options.PairingCodeLifetime);
        _pairing.CodeWithdrawn += _ => _log.LogWarning("A pairing code was withdrawn after {Count} wrong attempts. Create a new one.", PairingManager.FailuresPerCode);
        foreach (var device in store.Data.Devices)
        {
            _devices[device.Id] = device;
            _byTokenHash[device.TokenHash] = device;
        }
        _lastSave = Now;
        _library = LibraryStore.Open(store.Directory, Now);
        if (_library.SetAside is { } aside)
            _log.LogWarning("{File} couldn't be read and was kept as {Aside}. The library starts again; the devices send what they have once more.",
                LibraryStore.FileName, Path.GetFileName(aside));
        if (_library.Skipped > 0) _log.LogWarning("Left {Count} damaged record(s) out of {File}: no device could have got them.", _library.Skipped, LibraryStore.FileName);
        SaveLibraryLocked();
        _lastLibrarySave = Now;
        _sync = new SyncRoom(() => Now, () => _online.Keys, (id, state) =>
        {
            if (_online.TryGetValue(id, out var session)) SendLocked(session, Envelope.Create(MessageTypes.SyncChanged, new SyncChangedData { Sync = state }));
        });
    }

    /// <summary>SHA-256 pin of the TLS certificate when the hub terminates TLS itself.</summary>
    public string? Fingerprint { get; set; }

    /// <summary>The URL put into pairing links.</summary>
    public Uri? PublicUrl { get; set; }

    /// <summary>Where devices reach the hub away from home (<see cref="WelcomeData.AwayUrls"/>); empty when nowhere.</summary>
    public IReadOnlyList<Uri> AwayUrls { get; set; } = [];

    /// <summary>Raised outside the lock whenever a pairing code is made (the host logs it).</summary>
    public event Action<PairingCodeData, string>? PairingCodeCreated;

    /// <summary>The party a device has open here. Null when this hub can't serve one; then nobody is told of the feature.</summary>
    public Party.PartyRelay? Party { get; set; }

    /// <summary>Sends a party's host something, if it is connected at home.</summary>
    public void SendTo(string deviceId, Envelope envelope)
    {
        lock (_gate)
            if (_online.TryGetValue(deviceId, out var session) && session.Door == HubDoor.Home) SendLocked(session, envelope);
    }

    public long Now => _options.TimeProvider.GetUtcNow().ToUnixTimeMilliseconds();

    public HubInfo Info => new() { Id = _store.Data.HubId, Name = _store.Data.Name, Version = Version };

    public IReadOnlyList<DeviceView> Devices
    {
        get
        {
            lock (_gate) return _devices.Values.OrderBy(d => d.PairedAt).Select(ViewLocked).ToList();
        }
    }

    public string? ActiveDeviceId
    {
        get
        {
            lock (_gate) return _activeDeviceId;
        }
    }

    // -----------------------------------------------------------------------------------------------------------
    // Pairing

    public PairingCodeData CreatePairingCode(string createdBy)
    {
        PairingCodeData data;
        lock (_gate)
        {
            var (code, expiresAt) = _pairing.Create(Now);
            data = PairingDataLocked(code, expiresAt);
        }
        PairingCodeCreated?.Invoke(data, createdBy);
        return data;
    }

    private PairingCodeData PairingDataLocked(string code, long expiresAt) => new()
    {
        Code = code,
        ExpiresAt = expiresAt,
        Fingerprint = Fingerprint,
        HubUrl = PublicUrl?.ToString().TrimEnd('/'),
        Uri = PublicUrl is null ? null : new PairingUri(PublicUrl, code, Fingerprint, _store.Data.Name).ToString(),
    };

    public PairOutcome Pair(PairRequest? request, string source)
    {
        lock (_gate)
        {
            var now = Now;
            if (request is null || request.Code is null) return Fail(400, ErrorCodes.BadRequest, "code and device are required");
            DeviceInfo info;
            try
            {
                info = Validation.Device(request.Device);
            }
            catch (HubRequestException e)
            {
                return Fail(400, e.Code, e.Message);
            }
            if (_devices.Count >= _options.MaxDevices)
                return Fail(409, ErrorCodes.TooManyDevices, $"the hub has {_options.MaxDevices} devices; remove one first");

            var outcome = _pairing.Redeem(request.Code, source, now);
            if (!outcome.Ok)
            {
                _log.LogWarning("Pairing attempt from {Source} refused: {Code}", source, outcome.ErrorCode);
                return outcome.ErrorCode == ErrorCodes.RateLimited
                    ? new PairOutcome(429, null, new ErrorData { Code = ErrorCodes.RateLimited, Message = "too many attempts", RetryAfterMs = outcome.RetryAfterMs })
                    : Fail(403, ErrorCodes.InvalidCode, "the code is wrong or has expired");
            }

            var token = HubProtocol.TokenPrefix + HubStore.Base64Url(RandomNumberGenerator.GetBytes(32));
            var record = new DeviceRecord
            {
                Id = NewId(16),
                Name = info.Name,
                Kind = info.Kind,
                Model = info.Model,
                AppVersion = info.AppVersion,
                TokenHash = _store.HashToken(token),
                PairedAt = now,
                LastSeenAt = now,
            };
            _devices[record.Id] = record;
            _byTokenHash[record.TokenHash] = record;
            SaveLocked();
            _log.LogInformation("Paired {Name} ({Kind}) from {Source} as {DeviceId}", record.Name, record.Kind, source, record.Id);
            BroadcastLocked(Envelope.Create(MessageTypes.DeviceUpdated, new DeviceUpdatedData { Device = ViewLocked(record) }), except: null);
            return new PairOutcome(200, new PairResponse { DeviceId = record.Id, Token = token, Hub = Info }, null);
        }

        static PairOutcome Fail(int status, string code, string message) => new(status, null, new ErrorData { Code = code, Message = message });
    }

    // -----------------------------------------------------------------------------------------------------------
    // Sessions

    /// <summary>Connections from the internet that may be without a hello at a time. The hub's owner says it at once and gets
    /// in even while somebody holds the others open: the oldest makes room, not the newest.</summary>
    internal const int MaxWaitingFromInternet = 64;

    public HubSession Open(IHubPeer peer, string source, HubDoor door = HubDoor.Home)
    {
        lock (_gate)
        {
            if (door == HubDoor.Internet)
            {
                var waiting = _sessions.Where(s => s is { Door: HubDoor.Internet, DeviceId: null, Aborted: false }).ToList();
                if (waiting.Count >= MaxWaitingFromInternet)
                {
                    var gone = waiting.Where(s => s.Closing).DefaultIfEmpty(null).MinBy(s => s?.OpenedAt) ?? waiting.MinBy(s => s.OpenedAt)!;
                    gone.Closing = gone.Aborted = true;
                    gone.Peer.Abort();
                }
            }
            var session = new HubSession(peer, source, Now, door, IsLibraryOnly(door));
            _sessions.Add(session);
            return session;
        }
    }

    public void Closed(HubSession session)
    {
        lock (_gate)
        {
            _sessions.Remove(session);
            session.Closing = true;
            if (session.DeviceId is { } id && GoneLocked(session, id, Now)) _log.LogInformation("{Name} disconnected", Name(id));
        }
    }

    /// <summary>Takes a device's connection out. False when it wasn't its current one.</summary>
    private bool GoneLocked(HubSession session, string id, long lastSeen)
    {
        if (_online.GetValueOrDefault(id) == session)
        {
            _online.Remove(id);
            MarkOfflineLocked(id, lastSeen);
            return true;
        }
        if (_syncing.GetValueOrDefault(id) != session) return false;
        _syncing.Remove(id);
        if (!_devices.TryGetValue(id, out var device)) return true;
        device.LastSeenAt = Math.Max(device.LastSeenAt, lastSeen);
        _dirty = true;
        BroadcastLocked(Envelope.Create(MessageTypes.DeviceUpdated, new DeviceUpdatedData { Device = ViewLocked(device) }), except: id);
        return true;
    }

    /// <summary>A long message is still coming in over a slow line: as good a sign of life as a short one that is through.</summary>
    public void StillSending(HubSession session)
    {
        lock (_gate)
            if (session is { Closing: false, DeviceId: not null }) session.LastMessageAt = Now;
    }

    /// <summary>Handles one message. Work under the lock happens before it returns; replies to commands and transfers
    /// follow later from the tasks it starts, so the caller's read loop is never blocked.</summary>
    public void Handle(HubSession session, string text)
    {
        try
        {
            Observe(HandleCore(session, text));
        }
        catch (Exception e)
        {
            _log.LogError(e, "Handling a message from {Source} failed", session.Source);
            lock (_gate)
            {
                SendErrorLocked(session, null, ErrorCodes.Internal, "the hub failed to handle a message");
                CloseLocked(session, CloseCodes.ProtocolError, "internal error");
            }
        }
    }

    private Task HandleCore(HubSession session, string text)
    {
        Envelope envelope;
        try
        {
            envelope = Envelope.Parse(text);
            if (string.IsNullOrEmpty(envelope.Type)) throw new JsonException("type is missing");
        }
        catch (JsonException)
        {
            lock (_gate)
            {
                SendErrorLocked(session, null, ErrorCodes.BadRequest, "the message isn't a valid envelope");
                CloseLocked(session, CloseCodes.ProtocolError, "bad message");
            }
            return Task.CompletedTask;
        }

        string creator;
        string? partyHost = null;
        try
        {
            lock (_gate)
            {
                if (session.Closing) return Task.CompletedTask;
                var now = Now;
                session.LastMessageAt = now;
                if (!session.TryConsume(now))
                {
                    SendErrorLocked(session, envelope.Id, ErrorCodes.RateLimited, "too many messages");
                    CloseLocked(session, CloseCodes.RateLimited, "too many messages");
                    return Task.CompletedTask;
                }
                if (session.DeviceId is null)
                {
                    if (envelope.Type != MessageTypes.Hello)
                    {
                        SendErrorLocked(session, envelope.Id, ErrorCodes.NotAuthenticated, "send hello first");
                        CloseLocked(session, CloseCodes.ProtocolError, "hello expected");
                        return Task.CompletedTask;
                    }
                    HelloLocked(session, envelope);
                    return Task.CompletedTask;
                }
                if (_devices.TryGetValue(session.DeviceId, out var device)) device.LastSeenAt = now;
                _dirty = true;
                if (session.Door == HubDoor.Internet && !AllowedFromInternetLocked(session, envelope)) return Task.CompletedTask;

                switch (envelope.Type)
                {
                    case MessageTypes.Ping:
                        ReplyOkLocked(session, envelope.Id, new PongData { ServerTime = now });
                        return Task.CompletedTask;
                    case MessageTypes.StatePublish:
                        PublishLocked(session, envelope);
                        return Task.CompletedTask;
                    case MessageTypes.StateClear:
                        ClearStateLocked(session.DeviceId);
                        ReplyOkLocked(session, envelope.Id);
                        return Task.CompletedTask;
                    case MessageTypes.CommandSend:
                        return CommandSendLocked(session, envelope);
                    case MessageTypes.CommandResult:
                        CommandResultLocked(session, envelope);
                        return Task.CompletedTask;
                    case MessageTypes.Transfer:
                        return TransferLocked(session, envelope);
                    case MessageTypes.DeviceRename:
                        RenameLocked(session, envelope);
                        return Task.CompletedTask;
                    case MessageTypes.DeviceRemove:
                        RemoveRequestLocked(session, envelope);
                        return Task.CompletedTask;
                    case MessageTypes.LibrarySync:
                        LibrarySyncLocked(session, envelope);
                        return Task.CompletedTask;
                    case MessageTypes.LibraryPut:
                        LibraryPutLocked(session, envelope);
                        return Task.CompletedTask;
                    case MessageTypes.SyncStart or MessageTypes.SyncJoin or MessageTypes.SyncLeave or MessageTypes.SyncSet or MessageTypes.SyncQueue or MessageTypes.SyncReport:
                        SyncLocked(session, envelope);
                        return Task.CompletedTask;
                    case MessageTypes.SongAsk:
                        SongAskLocked(session, envelope);
                        return Task.CompletedTask;
                    case MessageTypes.SongPart:
                        SongPartLocked(session, envelope);
                        return Task.CompletedTask;
                    case MessageTypes.PairingCreate:
                        creator = Name(session.DeviceId);
                        break; // the code is made outside the lock (it raises an event)
                    case MessageTypes.PartyOpen or MessageTypes.PartyUpdate or MessageTypes.PartyAct or MessageTypes.PartyResult or MessageTypes.PartyClose
                        when Party is not null:
                        partyHost = session.DeviceId;
                        creator = "";
                        break; // the party has its own lock, and opening one takes a moment
                    case MessageTypes.Hello:
                        throw Validation.Bad("already authenticated");
                    default:
                        SendErrorLocked(session, envelope.Id, ErrorCodes.UnknownType, $"unknown message type '{envelope.Type}'");
                        return Task.CompletedTask;
                }
            }
            if (partyHost is not null) return PartyAsync(session, partyHost, envelope);
            // pairing.create
            var data = CreatePairingCode(creator);
            lock (_gate) ReplyOkLocked(session, envelope.Id, data);
            return Task.CompletedTask;
        }
        catch (HubRequestException e)
        {
            lock (_gate) SendErrorLocked(session, envelope.Id, e.Code, e.Message, e.Reason);
            return Task.CompletedTask;
        }
        catch (JsonException e)
        {
            lock (_gate) SendErrorLocked(session, envelope.Id, ErrorCodes.BadRequest, "data doesn't match the message type: " + e.Message);
            return Task.CompletedTask;
        }
    }

    /// <summary>What a connection from the internet may send. When it only syncs, a type nobody thought of here is refused.
    /// With control allowed it may do everything but what belongs to the home.</summary>
    /// <returns>False when the message was answered here.</returns>
    private bool AllowedFromInternetLocked(HubSession session, Envelope envelope)
    {
        bool Itself(string? id) => id == session.DeviceId;
        if (!session.LibraryOnly)
            return envelope.Type switch
            {
                MessageTypes.PairingCreate or MessageTypes.PartyOpen or MessageTypes.PartyUpdate or MessageTypes.PartyAct or MessageTypes.PartyResult
                    or MessageTypes.PartyClose or MessageTypes.SongAsk or MessageTypes.SongPart => throw HomeOnly(),
                // A lost phone mustn't throw out the others.
                MessageTypes.DeviceRename when !Itself(envelope.DataAs<DeviceRenameData>()?.DeviceId) => throw HomeOnly(),
                MessageTypes.DeviceRemove when !Itself(envelope.DataAs<DeviceRemoveData>()?.DeviceId) => throw HomeOnly(),
                _ => true,
            };
        switch (envelope.Type)
        {
            case MessageTypes.Ping or MessageTypes.LibrarySync or MessageTypes.LibraryPut:
            case MessageTypes.DeviceRename when Itself(envelope.DataAs<DeviceRenameData>()?.DeviceId):
            case MessageTypes.DeviceRemove when Itself(envelope.DataAs<DeviceRemoveData>()?.DeviceId):
                return true;
            // Apps from before send it all the time: thrown away, not refused.
            case MessageTypes.StatePublish or MessageTypes.StateClear:
                ReplyOkLocked(session, envelope.Id);
                return false;
            default:
                throw new HubRequestException(ErrorCodes.LibraryOnly, "this connection only syncs the library");
        }

        static HubRequestException HomeOnly() => new(ErrorCodes.HomeOnly, "only at home");
    }

    private async Task PartyAsync(HubSession session, string deviceId, Envelope envelope)
    {
        try
        {
            var reply = await Party!.HandleAsync(deviceId, envelope).ConfigureAwait(false);
            lock (_gate)
            {
                if (reply is null) ReplyOkLocked(session, envelope.Id);
                else ReplyOkLocked(session, envelope.Id, reply);
            }
        }
        catch (HubRequestException e)
        {
            lock (_gate) SendErrorLocked(session, envelope.Id, e.Code, e.Message, e.Reason);
        }
        catch (JsonException e)
        {
            lock (_gate) SendErrorLocked(session, envelope.Id, ErrorCodes.BadRequest, "data doesn't match the message type: " + e.Message);
        }
    }

    private void HelloLocked(HubSession session, Envelope envelope)
    {
        var hello = envelope.DataAs<HelloData>() ?? throw Validation.Bad("hello needs data");
        if (hello.Protocol != HubProtocol.Version)
        {
            SendErrorLocked(session, envelope.Id, ErrorCodes.UnsupportedProtocol, $"this hub speaks protocol {HubProtocol.Version}");
            CloseLocked(session, CloseCodes.UnsupportedProtocol, "unsupported protocol");
            return;
        }
        if (string.IsNullOrEmpty(hello.Token) || hello.Token.Length > 200 || !_byTokenHash.TryGetValue(_store.HashToken(hello.Token), out var device))
        {
            if (session.Door == HubDoor.Internet) HoldLocked(_refusedTokens);
            else _log.LogWarning("Refused a connection from {Source}: unknown token", session.Source);
            SendErrorLocked(session, envelope.Id, ErrorCodes.Unauthorized, "unknown device token; pair again");
            CloseLocked(session, CloseCodes.Unauthorized, "unauthorized");
            return;
        }

        if (hello.Device is { } update)
        {
            if (!string.IsNullOrWhiteSpace(update.Kind)) device.Kind = Validation.Kind(update.Kind);
            device.Model = Validation.Optional(update.Model, Validation.MaxShortLength, "model") ?? device.Model;
            device.AppVersion = Validation.Optional(update.AppVersion, Validation.MaxShortLength, "appVersion") ?? device.AppVersion;
            session.Commands = Validation.Commands(update.Commands);
            if (session.Door == HubDoor.Internet) session.Commands?.RemoveAll(c => c is SongFiles.Gives or SongPack.Gives);
            if (Validation.IsInstallId(update.InstallId)) device.InstallId = update.InstallId;
        }

        var now = Now;
        if ((_online.GetValueOrDefault(device.Id) ?? _syncing.GetValueOrDefault(device.Id)) is { } previous && previous != session)
        {
            SendLocked(previous, Envelope.Create(MessageTypes.Error, new ErrorData { Code = "replaced", Message = "a newer connection of this device took over" }));
            CloseLocked(previous, CloseCodes.Replaced, "replaced");
            // What the old connection was asked never comes back (Wi-Fi to mobile data): the senders hear so now rather
            // than after the command timeout, and a handover doesn't leave both devices playing meanwhile.
            FailPendingForLocked(device.Id, ErrorCodes.TargetOffline, $"{device.Name} reconnected");
        }
        session.DeviceId = device.Id;
        if (session.LibraryOnly)
        {
            _syncing[device.Id] = session;
            // It left home: what played there counts as paused, and nobody waits for it.
            if (_online.Remove(device.Id)) MarkOfflineLocked(device.Id, now);
        }
        else
        {
            _syncing.Remove(device.Id);
            _online[device.Id] = session;
        }
        device.LastSeenAt = now;
        _dirty = true;

        // A connection that only syncs learns nothing of what the others do.
        var devices = _devices.Values.OrderBy(d => d.PairedAt).Select(ViewLocked);
        var welcome = new WelcomeData
        {
            Protocol = HubProtocol.Version,
            DeviceId = device.Id,
            Hub = Info,
            ServerTime = now,
            HeartbeatSeconds = (int)_options.HeartbeatInterval.TotalSeconds,
            PresenceTimeoutSeconds = (int)_options.PresenceTimeout.TotalSeconds,
            Snapshot = new Snapshot
            {
                Devices = [.. session.LibraryOnly ? devices.Select(d => d with { Online = false, Commands = null }) : devices],
                States = session.LibraryOnly ? [] : WelcomeStates.Fit([.. _states.Select(kv => (kv.Key, kv.Value, _online.ContainsKey(kv.Key)))]),
                ActiveDeviceId = session.LibraryOnly ? null : _activeDeviceId,
            },
            Features = session.LibraryOnly ? [HubFeatures.Library, HubFeatures.Pages]
                : session.Door == HubDoor.Internet ? [HubFeatures.Library, HubFeatures.Pages, HubFeatures.Sync]
                : [HubFeatures.Library, HubFeatures.Pages, HubFeatures.SongFiles, HubFeatures.Sync, .. Party is { IsPossible: true } ? new[] { HubFeatures.Party } : []],
            AwayUrls = AwayUrlTexts,
            Internet = session.Door == HubDoor.Internet ? true : null,
            Access = AccessOf(session.LibraryOnly),
            Home = HomeFor(session.Door),
            InternetUrl = InternetUrlText,
        };
        SendLocked(session, Envelope.Create(MessageTypes.Welcome, welcome, re: envelope.Id));
        // A party needs its host at home.
        if (session.Door == HubDoor.Home) Party?.CameBack(device.Id);
        else Party?.WentAway(device.Id);
        if (!session.LibraryOnly) _sync.CameBack(device.Id);
        BroadcastLocked(Envelope.Create(MessageTypes.DeviceUpdated, new DeviceUpdatedData { Device = ViewLocked(device) }), except: device.Id);
        _log.LogInformation("{Name} connected from {Source}{Only}", device.Name, session.Door == HubDoor.Internet ? DoorName(session.Door) : session.Source, session.LibraryOnly ? " (sync only)" : "");
    }

    // -----------------------------------------------------------------------------------------------------------
    // Library

    private void LibrarySyncLocked(HubSession session, Envelope envelope)
    {
        var data = envelope.DataAs<LibrarySyncData>() ?? new LibrarySyncData();
        var limit = Math.Clamp(data.Limit ?? LibraryStore.DefaultSyncLimit, 1, LibraryStore.DefaultSyncLimit);
        var maxBytes = Math.Clamp(data.MaxBytes ?? LibraryStore.PageBytes, LibraryStore.LeastPageBytes, LibraryStore.PageBytes);
        session.PieceBytes = LibraryStore.PieceBytes(maxBytes);
        var page = _library.Since(data.Since, limit, maxBytes);
        if (envelope.Id is not null && Coming(page.Records, session.PieceBytes) is { } coming) SendLocked(session, coming);
        ReplyOkLocked(session, envelope.Id, page);
    }

    /// <summary>What goes right before a large message to a device that asked for small pages: the iPhone sees a message only once
    /// it is whole, and would take the line for dead meanwhile.</summary>
    private static Envelope? Coming(List<LibraryRecord> records, int pieceBytes)
    {
        if (pieceBytes >= LibraryStore.PageBytes) return null;
        var bytes = records.Sum(LibraryStore.SentBytes);
        return bytes > LibraryStore.ComingBytes ? Envelope.Create(MessageTypes.LibraryComing, new LibraryComingData { Bytes = bytes }) : null;
    }

    private void LibraryPutLocked(HubSession session, Envelope envelope)
    {
        var data = envelope.DataAs<LibraryPutData>() ?? throw Validation.Bad("library.put needs data");
        if (data.Records is null) throw Validation.Bad("records are required");
        if (data.Records.Count > LibraryStore.MaxPerPut) throw Validation.Bad($"at most {LibraryStore.MaxPerPut} records at once");
        foreach (var record in data.Records)
        {
            if (record is null) throw Validation.Bad("a record is missing");
            if (string.IsNullOrEmpty(record.Collection) || record.Collection.Length > LibraryStore.MaxCollectionLength)
                throw Validation.Bad($"collection must be 1–{LibraryStore.MaxCollectionLength} characters");
            if (string.IsNullOrEmpty(record.Id) || record.Id.Length > LibraryStore.MaxIdLength)
                throw Validation.Bad($"id must be 1–{LibraryStore.MaxIdLength} characters");
            if (record.UpdatedAt <= 0) throw Validation.Bad("updatedAt is required");
            if (!record.Deleted && record.Data is not { ValueKind: JsonValueKind.Object or JsonValueKind.Array })
                throw Validation.Bad("data is required unless deleted");
            if (record.Data is { } element && LibraryStore.DataBytes(element) > LibraryStore.MaxRecordBytes)
                throw Validation.Bad("a record's data is too large");
            if (record.Data is { } sent && !StoredRecord.CanBeSent(JsonMarshal.GetRawUtf8Value(sent)))
                throw Validation.Bad("a record's data has a text with half a character in it");
        }
        var now = Now;
        if (!_library.HasRoomFor(data.Records, now))
            throw new HubRequestException(ErrorCodes.LibraryFull, $"the library would get larger than {LibraryStore.MaxBytes / (1024 * 1024)} MiB");
        var applied = _library.Apply(data.Records, session.DeviceId!, now);
        SayWhenLargeLocked();
        if (applied.Count > 0) WriteDownLocked(applied);
        ReplyOkLocked(session, envelope.Id, new LibraryPutResult { Revision = _library.Revision, Applied = applied.Count });
        if (applied.Count == 0) return;
        // Changes go out in pieces that stay under the message limit. Each says how far it goes, not how far the put did: a device
        // that loses the connection between two asks for the rest. A device on a slow line gets smaller ones.
        foreach (var to in _online.Concat(_syncing).Where(d => d.Key != session.DeviceId).GroupBy(d => d.Value.PieceBytes).ToList())
        {
            var devices = to.ToDictionary();
            foreach (var page in LibraryStore.Pages(applied, 100, to.Key))
            {
                if (Coming(page, to.Key) is { } coming) BroadcastLocked(coming, except: null, devices);
                BroadcastLocked(Envelope.Create(MessageTypes.LibraryChanged, new LibraryChangedData { Records = page, Revision = page[^1].Revision }), except: null, devices);
            }
        }
    }

    /// <summary>Once per start, from four fifths of what the library may have.</summary>
    private void SayWhenLargeLocked()
    {
        if (_saidLibraryIsLarge || _library.Bytes < LibraryStore.MaxBytes / 5 * 4) return;
        _saidLibraryIsLarge = true;
        _log.LogWarning("The library has {Size} MiB of at most {Limit} MiB. Past that, devices can only remove from it.",
            _library.Bytes / (1024 * 1024), LibraryStore.MaxBytes / (1024 * 1024));
    }

    private void WriteDownLocked(List<LibraryRecord> applied)
    {
        try
        {
            _library.WriteDown(applied);
        }
        catch (Exception e) // not only IOException: a file that got too large for its disk is an ArgumentOutOfRangeException
        {
            _log.LogError(e, "Couldn't write {File}", LibraryStore.LogFile);
            SaveLibraryLocked();
        }
    }

    private void SaveLibraryLocked()
    {
        if (!_library.Dirty) return;
        try
        {
            _library.Save();
            _lastLibrarySave = Now;
        }
        catch (Exception e) // as above
        {
            _log.LogError(e, "Couldn't save {File}", LibraryStore.FileName);
        }
    }

    private void PublishLocked(HubSession session, Envelope envelope)
    {
        var data = envelope.DataAs<StatePublishData>() ?? throw Validation.Bad("state.publish needs data");
        var id = session.DeviceId!;
        var state = Validation.State(data.State, Now);
        _states[id] = state;
        BroadcastLocked(Envelope.Create(MessageTypes.StateChanged, new StateChangedData { DeviceId = id, State = state }), except: id);
        if (state.IsPlaying && state.Track is not null && _activeDeviceId != id) SetActiveLocked(id);
        else if (state.Track is null && _activeDeviceId == id) SetActiveLocked(null);
        ReplyOkLocked(session, envelope.Id);
        if (_transfers.TryGetValue(id, out var transfer) && transfer.Failed) SettleLocked(transfer);
    }

    private void ClearStateLocked(string id)
    {
        if (!_states.Remove(id)) return;
        BroadcastLocked(Envelope.Create(MessageTypes.StateChanged, new StateChangedData { DeviceId = id, State = null }), except: id);
        if (_activeDeviceId == id) SetActiveLocked(null);
    }

    private void SetActiveLocked(string? id)
    {
        if (_activeDeviceId == id) return;
        _activeDeviceId = id;
        BroadcastLocked(Envelope.Create(MessageTypes.ActiveChanged, new ActiveChangedData { DeviceId = id }), except: null);
    }

    // -----------------------------------------------------------------------------------------------------------
    // Playing in sync

    private void SyncLocked(HubSession session, Envelope envelope)
    {
        var id = session.DeviceId!;
        switch (envelope.Type)
        {
            case MessageTypes.SyncStart:
                ReplyOkLocked(session, envelope.Id, new SyncChangedData { Sync = _sync.Start(id, envelope.DataAs<SyncStartData>() ?? throw Validation.Bad("sync.start needs data")) });
                return;
            case MessageTypes.SyncJoin:
                ReplyOkLocked(session, envelope.Id, new SyncChangedData { Sync = _sync.Join(id, envelope.DataAs<SyncStartData>() ?? new SyncStartData()) });
                return;
            case MessageTypes.SyncLeave:
                _sync.Leave(id);
                break;
            case MessageTypes.SyncSet:
                _sync.Set(id, envelope.DataAs<SyncSetData>() ?? throw Validation.Bad("sync.set needs data"));
                break;
            case MessageTypes.SyncQueue:
                _sync.SetQueue(id, envelope.DataAs<SyncQueueData>() ?? throw Validation.Bad("sync.queue needs data"));
                break;
            case MessageTypes.SyncReport:
                _sync.Report(id, envelope.DataAs<SyncReportData>() ?? throw Validation.Bad("sync.report needs data"));
                break;
        }
        ReplyOkLocked(session, envelope.Id);
    }

    // -----------------------------------------------------------------------------------------------------------
    // Commands and transfer

    private Task CommandSendLocked(HubSession session, Envelope envelope)
    {
        var data = envelope.DataAs<CommandSendData>() ?? throw Validation.Bad("command.send needs data");
        var command = Validation.Command(data.Command);
        var clientId = Validation.ClientId(data.CommandId);
        var from = session.DeviceId!;
        var now = Now;

        Task<CommandOutcome> task;
        string commandId;
        var dedupeKey = clientId is null ? null : from + "\n" + clientId;
        if (dedupeKey is not null && _dedupe.TryGetValue(dedupeKey, out var earlier))
        {
            task = earlier.Task;
            commandId = earlier.CommandId;
        }
        else
        {
            CheckTargetLocked(from, data.Target);
            if (CommandKinds.Announced.Contains(command.Kind) && _online[data.Target].Commands?.Contains(command.Kind) != true)
                throw new HubRequestException(ErrorCodes.CommandFailed, $"{Name(data.Target)} doesn't know {command.Kind}", CommandFailureReasons.Unsupported);
            var pending = SendCommandLocked(from, data.Target, command);
            task = pending.Completion.Task;
            commandId = pending.CommandId;
            if (dedupeKey is not null) _dedupe[dedupeKey] = (task, commandId, now + 60_000);
        }
        if (envelope.Id is null) return Task.CompletedTask;
        return ReplyWhenDoneAsync(session, envelope.Id, task, commandId);
    }

    private async Task ReplyWhenDoneAsync(HubSession session, string requestId, Task<CommandOutcome> task, string commandId)
    {
        var outcome = await task.ConfigureAwait(false);
        lock (_gate)
        {
            if (outcome.Ok) ReplyOkLocked(session, requestId, new CommandAckData { CommandId = commandId });
            else SendErrorLocked(session, requestId, outcome.ErrorCode ?? ErrorCodes.CommandFailed, outcome.Message, outcome.Reason);
        }
    }

    private void CheckTargetLocked(string from, string target)
    {
        if (string.IsNullOrEmpty(target) || !_devices.ContainsKey(target)) throw new HubRequestException(ErrorCodes.NotFound, "no such device");
        if (target == from) throw new HubRequestException(ErrorCodes.TargetIsSelf, "a device can't send itself commands");
        if (!_online.ContainsKey(target)) throw new HubRequestException(ErrorCodes.TargetOffline, $"{Name(target)} is offline");
    }

    private PendingCommand SendCommandLocked(string from, string target, HubCommand command)
    {
        var now = Now;
        var pending = new PendingCommand("c_" + NewId(12), from, target, now + (long)_options.CommandTimeout.TotalMilliseconds);
        _pending[pending.CommandId] = pending;
        SendLocked(_online[target], Envelope.Create(MessageTypes.Command, new CommandData
        {
            CommandId = pending.CommandId,
            From = from,
            Command = command,
            ExpiresAt = pending.ExpiresAt,
        }));
        return pending;
    }

    private void CommandResultLocked(HubSession session, Envelope envelope)
    {
        var data = envelope.DataAs<CommandResultData>() ?? throw Validation.Bad("command.result needs data");
        if (_pending.TryGetValue(data.CommandId ?? "", out var pending) && pending.Target == session.DeviceId)
        {
            _pending.Remove(pending.CommandId);
            pending.Completion.TrySetResult(data.Ok
                ? CommandOutcome.Success
                : new CommandOutcome(false, ErrorCodes.CommandFailed,
                    Validation.Optional(data.Reason, Validation.MaxShortLength, "reason") ?? CommandFailureReasons.Failed,
                    data.Message is { Length: > 500 } long_ ? long_[..500] : data.Message));
        }
        ReplyOkLocked(session, envelope.Id);
    }

    private Task TransferLocked(HubSession session, Envelope envelope)
    {
        var data = envelope.DataAs<TransferData>() ?? throw Validation.Bad("transfer needs data");
        var initiator = session.DeviceId!;
        if (string.IsNullOrEmpty(data.From) || !_devices.ContainsKey(data.From)) throw new HubRequestException(ErrorCodes.NotFound, "no such source device");
        if (string.IsNullOrEmpty(data.To) || !_devices.ContainsKey(data.To)) throw new HubRequestException(ErrorCodes.NotFound, "no such target device");
        if (data.From == data.To) throw new HubRequestException(ErrorCodes.TargetIsSelf, "source and target are the same device");
        if (!_online.ContainsKey(data.To)) throw new HubRequestException(ErrorCodes.TargetOffline, $"{Name(data.To)} is offline");
        if (!_states.TryGetValue(data.From, out var state) || state.Track is null)
            throw new HubRequestException(ErrorCodes.NothingPlaying, $"nothing is loaded on {Name(data.From)}");
        if (data.PositionMs is < 0) throw Validation.Bad("positionMs must not be negative");

        var now = Now;
        var transferId = "t_" + NewId(12);
        var position = data.PositionMs ?? state.LivePositionMs(now);
        var queue = state.Queue is { Tracks.Count: > 0 } q ? q : null;
        var command = new HubCommand
        {
            Kind = CommandKinds.PlayTrack,
            Track = state.Track,
            Queue = queue?.Tracks,
            Index = queue?.Index,
            PositionMs = position,
            PositionAt = now,
            Rate = state.Rate,
            Play = data.Play ?? true,
            // Repeat and shuffle go along: an album on "repeat all" doesn't end on the other device. The queue comes in
            // the order it plays, so the target only takes the setting and mixes nothing again.
            Shuffle = state.Shuffle,
            Repeat = state.Repeat,
            TransferId = transferId,
        };
        var start = SendCommandLocked(initiator, data.To, command);
        var transfer = new OpenTransfer(transferId, initiator, data.From, data.To, TrackKey(state.Track));
        _transfers[data.To] = transfer;
        _log.LogInformation("Transfer {TransferId}: {From} → {To} at {Position} ms", transferId, Name(data.From), Name(data.To), position);
        return CompleteTransferAsync(session, envelope.Id, transfer, position, start.Completion.Task);
    }

    private async Task CompleteTransferAsync(HubSession session, string? requestId, OpenTransfer transfer, long position, Task<CommandOutcome> started)
    {
        var (transferId, initiator, from, to) = (transfer.TransferId, transfer.Initiator, transfer.From, transfer.To);
        var outcome = await started.ConfigureAwait(false);
        Task<CommandOutcome>? pause = null;
        var wasPlaying = false;
        if (!outcome.Ok)
        {
            _log.LogInformation("Transfer {TransferId} failed: {Code} {Reason}", transferId, outcome.ErrorCode, outcome.Reason);
            lock (_gate)
            {
                if (outcome.ErrorCode is ErrorCodes.TargetOffline or ErrorCodes.Timeout && _transfers.GetValueOrDefault(to) == transfer)
                {
                    // The target may play all the same: it lost its connection right after it started (or reconnected), or
                    // it was slow. Once it tells so, the source pauses after all, so only one of them plays.
                    transfer.Failed = true;
                    transfer.ExpiresAt = Now + OpenTransfer.SettlesWithinMs;
                    if (SettleLocked(transfer) is { } settled)
                    {
                        _log.LogInformation("Transfer {TransferId}: {To} plays after all", transferId, Name(to));
                        (pause, wasPlaying) = (settled, _states.TryGetValue(from, out var sourceState) && sourceState.IsPlaying);
                        SetActiveLocked(to);
                    }
                }
                else if (_transfers.GetValueOrDefault(to) == transfer) _transfers.Remove(to);
                if (pause is null)
                {
                    if (requestId is not null) SendErrorLocked(session, requestId, outcome.ErrorCode ?? ErrorCodes.CommandFailed, outcome.Message, outcome.Reason);
                    return;
                }
            }
        }
        else
            lock (_gate)
            {
                if (_transfers.GetValueOrDefault(to) == transfer) _transfers.Remove(to);
                if (_devices.ContainsKey(to)) SetActiveLocked(to);
                // Paused also when its state says it doesn't play: between two songs a phone says so while it loads the
                // next one, which it would then play beside the target. A paused source ignores it.
                if (_online.ContainsKey(from))
                {
                    wasPlaying = _states.TryGetValue(from, out var sourceState) && sourceState.IsPlaying;
                    pause = SendCommandLocked(initiator, from, new HubCommand { Kind = CommandKinds.Pause, TransferId = transferId }).Completion.Task;
                }
            }
        var sourcePaused = pause is null || (await pause.ConfigureAwait(false)).Ok || !wasPlaying;
        if (requestId is null) return;
        lock (_gate)
            ReplyOkLocked(session, requestId, new TransferResultData
            {
                TransferId = transferId,
                From = from,
                To = to,
                PositionMs = position,
                SourcePaused = sourcePaused,
            });
    }

    /// <summary>A transfer whose target failed for its connection or time: when the target now plays the song it was sent,
    /// the source, if it is online, is paused after all (with the transfer's id). Returns that pause; null when nothing
    /// was sent. Forgets the transfer once the target said something else or the time is up.</summary>
    private Task<CommandOutcome>? SettleLocked(OpenTransfer transfer)
    {
        if (_transfers.GetValueOrDefault(transfer.To) != transfer) return null;
        if (Now > transfer.ExpiresAt || !_states.TryGetValue(transfer.To, out var target) || target.Track is null)
        {
            if (Now > transfer.ExpiresAt) _transfers.Remove(transfer.To);
            return null;
        }
        if (TrackKey(target.Track) != transfer.Track)
        {
            _transfers.Remove(transfer.To);
            return null;
        }
        // The same song, not (yet) playing: it may still be loading. Its next state decides.
        if (!target.IsPlaying || !_online.ContainsKey(transfer.To)) return null;
        _transfers.Remove(transfer.To);
        // Also when the source says it doesn't play: it may be loading its next song (as after a transfer that went well).
        if (!_online.ContainsKey(transfer.From)) return null;
        _log.LogInformation("Transfer {TransferId}: pausing {From}, {To} plays", transfer.TransferId, Name(transfer.From), Name(transfer.To));
        return SendCommandLocked(transfer.To, transfer.From, new HubCommand { Kind = CommandKinds.Pause, TransferId = transfer.TransferId }).Completion.Task;
    }

    private static string TrackKey(Track track) => track.Provider + ":" + track.Id;

    // -----------------------------------------------------------------------------------------------------------
    // Devices

    private void RenameLocked(HubSession session, Envelope envelope)
    {
        var data = envelope.DataAs<DeviceRenameData>() ?? throw Validation.Bad("device.rename needs data");
        if (!_devices.TryGetValue(data.DeviceId ?? "", out var device)) throw new HubRequestException(ErrorCodes.NotFound, "no such device");
        device.Name = Validation.Name(data.Name);
        SaveLocked();
        BroadcastLocked(Envelope.Create(MessageTypes.DeviceUpdated, new DeviceUpdatedData { Device = ViewLocked(device) }), except: null);
        ReplyOkLocked(session, envelope.Id);
    }

    private void RemoveRequestLocked(HubSession session, Envelope envelope)
    {
        var data = envelope.DataAs<DeviceRemoveData>() ?? throw Validation.Bad("device.remove needs data");
        if (!_devices.ContainsKey(data.DeviceId ?? "")) throw new HubRequestException(ErrorCodes.NotFound, "no such device");
        ReplyOkLocked(session, envelope.Id);
        RemoveDeviceLocked(data.DeviceId!, $"removed by {Name(session.DeviceId!)}");
    }

    /// <summary>Removes a device and revokes its token (admin endpoint, CLI, the embedding app).</summary>
    public bool RemoveDevice(string deviceId, string reason)
    {
        lock (_gate) return RemoveDeviceLocked(deviceId, reason);
    }

    private bool RemoveDeviceLocked(string id, string reason)
    {
        if (!_devices.Remove(id, out var device)) return false;
        _byTokenHash.Remove(device.TokenHash);
        _store.Data.Devices.RemoveAll(d => d.Id == id);
        _states.Remove(id);
        _transfers.Remove(id);
        if (_activeDeviceId == id) SetActiveLocked(null);
        FailPendingForLocked(id, ErrorCodes.NotFound, "the device was removed");
        Party?.Removed(id);
        if (_online.Remove(id, out var session) || _syncing.Remove(id, out session))
        {
            SendLocked(session, Envelope.Create(MessageTypes.Revoked, new RevokedData { Reason = reason }));
            CloseLocked(session, CloseCodes.Revoked, "revoked");
        }
        _sync.Leave(id);
        BroadcastLocked(Envelope.Create(MessageTypes.DeviceRemoved, new DeviceRemovedData { DeviceId = id }), except: null);
        SaveLocked();
        _log.LogInformation("Removed {Name} ({DeviceId}): {Reason}", device.Name, id, reason);
        return true;
    }

    private void MarkOfflineLocked(string id, long lastSeen)
    {
        if (!_devices.TryGetValue(id, out var device)) return;
        var now = Now;
        device.LastSeenAt = Math.Max(device.LastSeenAt, lastSeen);
        _dirty = true;
        FailPendingForLocked(id, ErrorCodes.TargetOffline, $"{device.Name} went offline");
        Party?.WentAway(id);
        _sync.WentAway(id);
        if (_states.TryGetValue(id, out var state) && (state.IsPlaying || state.Loading == true))
        {
            // A device that disappears while playing (or loading a song to play) counts as paused where it was last heard from.
            var frozen = state with { PositionMs = state.LivePositionMs(lastSeen), PositionAt = now, IsPlaying = false, Loading = state.Loading is null ? null : false, PlayedAt = state.PlayedAt is null ? null : lastSeen, UpdatedAt = now };
            _states[id] = frozen;
            BroadcastLocked(Envelope.Create(MessageTypes.StateChanged, new StateChangedData { DeviceId = id, State = frozen }), except: id);
        }
        BroadcastLocked(Envelope.Create(MessageTypes.DeviceUpdated, new DeviceUpdatedData { Device = ViewLocked(device) }), except: id);
        if (_activeDeviceId == id) SetActiveLocked(null);
    }

    private void FailPendingForLocked(string target, string code, string message)
    {
        FailAsksForLocked(target, code, message);
        foreach (var pending in _pending.Values.Where(p => p.Target == target).ToList())
        {
            _pending.Remove(pending.CommandId);
            pending.Completion.TrySetResult(new CommandOutcome(false, code, null, message));
        }
    }

    // -----------------------------------------------------------------------------------------------------------
    // Sweep (the host calls it every second; tests call it after moving the clock)

    public void Sweep()
    {
        PairingCodeData? created = null;
        lock (_gate)
        {
            var now = Now;
            foreach (var session in _sessions.ToList())
            {
                if (session.Closing) continue;
                if (session.DeviceId is null)
                {
                    if (now - session.OpenedAt > (session.Door == HubDoor.Internet ? _options.InternetHelloTimeout : _options.HelloTimeout).TotalMilliseconds)
                    {
                        SendErrorLocked(session, null, ErrorCodes.NotAuthenticated, "no hello in time");
                        CloseLocked(session, CloseCodes.HelloTimeout, "hello timeout");
                    }
                }
                else if (now - session.LastMessageAt > _options.PresenceTimeout.TotalMilliseconds)
                {
                    var id = session.DeviceId;
                    if (GoneLocked(session, id, session.LastMessageAt)) _log.LogInformation("{Name} timed out", Name(id));
                    CloseLocked(session, CloseCodes.PresenceTimeout, "presence timeout");
                }
            }
            foreach (var pending in _pending.Values.Where(p => p.ExpiresAt <= now).ToList())
            {
                _pending.Remove(pending.CommandId);
                pending.Completion.TrySetResult(new CommandOutcome(false, ErrorCodes.Timeout, null, $"{Name(pending.Target)} didn't answer in time"));
            }
            ExpireAsksLocked(now);
            foreach (var (key, entry) in _dedupe.Where(kv => kv.Value.ExpiresAt <= now).ToList()) _dedupe.Remove(key);
            foreach (var (key, transfer) in _transfers.Where(kv => kv.Value.Failed && kv.Value.ExpiresAt < now).ToList()) _transfers.Remove(key);
            _pairing.Sweep(now);
            _limiter.Sweep(now);
            WriteHeldLocked();
            _sync.Sweep();
            if (_options.PairingCodeWhenEmpty && _devices.Count == 0 && !_pairing.HasActiveCode(now))
            {
                var (code, expiresAt) = _pairing.Create(now);
                created = PairingDataLocked(code, expiresAt);
            }
            if (_dirty && now - _lastSave >= 60_000) SaveLocked(); // last-seen times; pairing and removal save at once
            if (_library.Dirty && now - _lastLibrarySave >= 5_000) SaveLibraryLocked();
        }
        Party?.Sweep();
        if (created is not null) PairingCodeCreated?.Invoke(created, "hub (no device paired yet)");
    }

    /// <summary>Closes every connection (1001) and fails what is pending. The engine is done afterwards.</summary>
    public void Shutdown()
    {
        lock (_gate)
        {
            foreach (var session in _sessions.ToList()) CloseLocked(session, CloseCodes.GoingAway, "hub stopping");
            foreach (var pending in _pending.Values) pending.Completion.TrySetResult(new CommandOutcome(false, ErrorCodes.Timeout, null, "the hub is stopping"));
            _pending.Clear();
            WriteHeldLocked(now: true);
            SaveLocked();
            SaveLibraryLocked();
        }
    }

    // -----------------------------------------------------------------------------------------------------------
    // Helpers

    private DeviceView ViewLocked(DeviceRecord device) => new()
    {
        Id = device.Id,
        Name = device.Name,
        Kind = device.Kind,
        Model = device.Model,
        AppVersion = device.AppVersion,
        Online = _online.ContainsKey(device.Id),
        Syncing = _syncing.ContainsKey(device.Id) ? true : null,
        LastSeenAt = device.LastSeenAt,
        PairedAt = device.PairedAt,
        Commands = _online.TryGetValue(device.Id, out var session) ? session.Commands : null,
    };

    private string Name(string id) => _devices.TryGetValue(id, out var device) ? device.Name : id;

    /// <returns>False when it isn't on disk; then the sweep tries again.</returns>
    private bool SaveLocked()
    {
        _store.Data.Devices = _devices.Values.OrderBy(d => d.PairedAt).ToList();
        try
        {
            _store.Save();
            _dirty = false;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log.LogError(e, "Couldn't save {File}", HubStore.StateFile);
            _dirty = true;
            return false;
        }
        finally
        {
            _lastSave = Now;
        }
    }

    private void SendLocked(HubSession session, Envelope envelope)
    {
        if (session.Closing) return;
        if (session.Peer.TrySend(envelope.ToJson())) return;
        _log.LogWarning("Send queue of a connection from {Source} is full; closing it", session.Source);
        CloseLocked(session, CloseCodes.RateLimited, "send queue full");
    }

    /// <param name="to">Everybody online when left out. A connection that only syncs hears of changed records and nothing else.</param>
    private void BroadcastLocked(Envelope envelope, string? except, Dictionary<string, HubSession>? to = null)
    {
        to ??= _online;
        if (to.Count == 0) return;
        var json = envelope.ToJson();
        foreach (var (id, session) in to.ToList())
        {
            if (id == except || session.Closing) continue;
            if (!session.Peer.TrySend(json)) CloseLocked(session, CloseCodes.RateLimited, "send queue full");
        }
    }

    private void ReplyOkLocked(HubSession session, string? requestId)
    {
        if (requestId is not null) SendLocked(session, Envelope.Create(MessageTypes.Ok, re: requestId));
    }

    private void ReplyOkLocked<T>(HubSession session, string? requestId, T data)
    {
        if (requestId is not null) SendLocked(session, Envelope.Create(MessageTypes.Ok, data, re: requestId));
    }

    private void SendErrorLocked(HubSession session, string? requestId, string code, string? message, string? reason = null) =>
        SendLocked(session, Envelope.Create(MessageTypes.Error, new ErrorData { Code = code, Message = message, Reason = reason }, re: requestId));

    private static void CloseLocked(HubSession session, int code, string reason)
    {
        if (session.Closing) return;
        session.Closing = true;
        session.Peer.Close(code, reason);
    }

    private void Observe(Task task)
    {
        if (task.IsCompleted)
        {
            if (task.IsFaulted) _log.LogError(task.Exception, "A message handler failed");
            return;
        }
        task.ContinueWith(t => _log.LogError(t.Exception, "A message handler failed"), CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }

    private static string NewId(int bytes) => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(bytes));
}
