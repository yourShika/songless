using System.Diagnostics;
using System.Net.Security;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Songless.Hub.Protocol;

namespace Songless.Hub.Client;

public enum HubConnectionState
{
    /// <summary>Not connected; a reconnect is scheduled (or <see cref="HubClient.Start"/> wasn't called yet).</summary>
    Disconnected,
    Connecting,
    /// <summary>Welcomed: the snapshot is loaded and messages flow.</summary>
    Connected,
    /// <summary>Stopped for good: <see cref="HubClient.StopAsync"/>, or the hub refused this device (see <see cref="HubClient.StopReason"/>).</summary>
    Stopped,
}

public sealed class HubClientOptions
{
    /// <summary>Sent in every hello: the device's kind, model and app version (the name changes only with rename).</summary>
    public DeviceInfo? Device { get; set; }

    /// <summary>Runs commands from other devices (play, pause, playTrack, …). Without one, commands fail with <c>unsupported</c>.
    /// Runs on a thread-pool thread; marshal to the UI thread yourself.</summary>
    public Func<CommandData, CancellationToken, Task<CommandResultData>>? CommandHandler { get; set; }

    /// <summary>Gives a part of a downloaded song to another device (<see cref="SongFileGiver"/>). Runs on a thread-pool thread.</summary>
    public Func<SongAskedData, CancellationToken, Task<SongPartData>>? SongHandler { get; set; }

    public TimeSpan MinReconnectDelay { get; set; } = TimeSpan.FromMilliseconds(500);
    public TimeSpan MaxReconnectDelay { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(30);
    /// <summary>Commands and transfers wait for the target device; the hub gives up after 20 s per step.</summary>
    public TimeSpan TransferTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Looks for the hub with these credentials' id on the local network and returns its address, checked against
    /// the pinned key (<see cref="HubDiscovery.FindAsync"/>). Asked after several failed connections, only for a hub with a
    /// pinned key: anyone can announce any hub id, and the token must not go to a stranger.</summary>
    public Func<HubCredentials, CancellationToken, Task<Uri?>>? Locate { get; set; }
    /// <summary>Failed connections in a row before <see cref="Locate"/> is asked, and again after this many more.</summary>
    public int LocateAfter { get; set; } = 3;
    public int LocateEvery { get; set; } = 5;

    /// <summary>While the hub's internet address is known, how long the others may take to connect: away from home nobody
    /// answers there, and the internet address shouldn't wait for that.</summary>
    internal TimeSpan NearConnectTimeout { get; set; } = TimeSpan.FromSeconds(3);
    /// <summary>Through the internet address: the first look for the hub at home, the ones after it, and how long it may take
    /// to answer (<see cref="HubClient.LookForHome"/>).</summary>
    internal TimeSpan HomeLookAfter { get; set; } = TimeSpan.FromSeconds(10);
    internal TimeSpan HomeLookEvery { get; set; } = TimeSpan.FromMinutes(5);
    internal TimeSpan HomeAnswerTimeout { get; set; } = TimeSpan.FromSeconds(2);
    /// <summary>Tests: how many times faster than real the line and the heartbeat run, for <see cref="LinePace"/>.</summary>
    internal double PaceSpeed { get; set; } = 1;
    /// <summary>Tests: what stands in for the system's check of a certificate.</summary>
    internal RemoteCertificateValidationCallback? SystemCheck { get; set; }
}

/// <summary>
/// A device's connection to its hub. Keeps one WebSocket open (reconnecting with backoff), sends heartbeats, holds the
/// hub's view (devices, their playback, the active device), republishes this device's state after every reconnect, and
/// runs incoming commands through <see cref="HubClientOptions.CommandHandler"/>.
/// Events fire on background threads.
/// </summary>
public sealed partial class HubClient : IAsyncDisposable
{
    private readonly object _gate = new();
    private HubCredentials _credentials;
    private Uri _address;
    private bool _wasWelcomed;
    private readonly HubClientOptions _options;
    private readonly Dictionary<string, PendingRequest> _requests = new(StringComparer.Ordinal);
    private readonly LinePace _pace = new();
    /// <summary>When the line last moved (<see cref="Stopwatch"/>): bytes came in, or more of a message went out.</summary>
    private long _movedAt;
    /// <summary>The bytes the system took since a page or a put is on its way. It may have taken them at once and still be
    /// sending.</summary>
    private long _handed;
    /// <summary>The last ping that was answered (<see cref="PendingRequest.Number"/>).</summary>
    private long _answeredPing;
    private readonly Dictionary<string, DeviceView> _devices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PlaybackState> _states = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationToken _stopping;
    private TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Channel<string>? _outbox;
    private ClientWebSocket? _socket;
    /// <summary>Ends the wait before the next connection (<see cref="EnsureConnectedAsync"/>).</summary>
    private readonly SemaphoreSlim _wake = new(0, 1);
    private string? _activeDeviceId;
    private PlaybackState? _ownState;
    private bool _ownStateCleared;
    private long _clockOffsetMs;
    private long _bestRttMs = long.MaxValue;
    private long _nextRequestId;
    private long _lastRequest;
    private Task? _loop;
    private HubConnectionState _state;
    /// <summary>The last welcome came through the hub's internet port.</summary>
    private bool _internet;
    /// <summary>The hub keeps to the size of a page this device asks for (<see cref="HubFeatures.Pages"/>).</summary>
    private bool _hasPages;
    /// <summary>Where the hub answered at home; the connection loop goes there next.</summary>
    private Uri? _home;
    /// <summary>The last way home answered, but the connection there may not have worked: no hurry with the next look.</summary>
    private bool _wentHome;
    private bool _looking, _lookAgain;

    public HubClient(HubCredentials credentials, HubClientOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        _credentials = credentials;
        _stopping = _stop.Token;
        _address = credentials.Addresses[0];
        _options = options ?? new HubClientOptions();
    }

    public string DeviceId => _credentials.DeviceId;
    /// <summary>The address the last connection used (or the next one will).</summary>
    public Uri Address => _address;
    public HubInfo? Hub { get; private set; }

    /// <summary>The hub keeps shared records (<see cref="HubFeatures.Library"/> in its welcome): Songless playlists, plays.
    /// Known from the last welcome; false before the first.</summary>
    public bool HasLibrary { get; private set; }

    /// <summary>The hub passes song files on (<see cref="HubFeatures.SongFiles"/>).</summary>
    public bool HasSongFiles { get; private set; }

    /// <summary>This connection only syncs the shared records (<see cref="HubAccess.Library"/> in the last welcome): the hub
    /// shows no other device online, takes no playback and passes nothing on. False before the first welcome.</summary>
    public bool IsLibraryOnly { get; private set; }

    /// <summary>The hub is reached over the own network, Tailscale included: what is too much for somebody else's line may go.
    /// Says nothing about encryption; song files ask for https besides.</summary>
    public bool IsOwnNetwork
    {
        get
        {
            lock (_gate) return _credentials.IsOwnNetwork(_address, _internet);
        }
    }

    public HubConnectionState State
    {
        get
        {
            lock (_gate) return _state;
        }
    }

    /// <summary>Why the client stopped: a close code such as 4401 (unknown token) or 4403 (removed). Null while running.</summary>
    public int? StopCode { get; private set; }
    public string? StopReason { get; private set; }

    /// <summary>Every paired device, this one included.</summary>
    public IReadOnlyList<DeviceView> Devices
    {
        get
        {
            lock (_gate) return _devices.Values.OrderBy(d => d.PairedAt).ToList();
        }
    }

    /// <summary>Published playback per device (this one excluded: the app knows its own).</summary>
    public IReadOnlyDictionary<string, PlaybackState> States
    {
        get
        {
            lock (_gate) return new Dictionary<string, PlaybackState>(_states);
        }
    }

    public string? ActiveDeviceId
    {
        get
        {
            lock (_gate) return _activeDeviceId;
        }
    }

    /// <summary>The hub's clock (Unix ms), estimated from welcome and heartbeat round trips.</summary>
    public long ServerNow => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + Interlocked.Read(ref _clockOffsetMs);

    /// <summary>Live position of a published state, on the hub's clock.</summary>
    public long LivePositionMs(PlaybackState state) => state.LivePositionMs(ServerNow);

    /// <summary>Where a playTrack should start once this device is ready: the command's position moved on by the time since
    /// the hub sent it, at the song's tempo (only when it says to play).</summary>
    public long StartPositionMs(HubCommand command)
    {
        var position = command.PositionMs ?? 0;
        if (command.Play != false && command.PositionAt is { } at) position += PlaybackState.Moved(ServerNow - at, command.Rate);
        if (command.Track?.DurationMs is { } duration && duration > 0) position = Math.Min(position, duration);
        return position;
    }

    public event Action<HubConnectionState>? ConnectionStateChanged;
    public event Action<WelcomeData>? Welcomed;
    public event Action<DeviceView>? DeviceUpdated;
    public event Action<string>? DeviceRemoved;
    /// <summary>Another device's playback changed (null: it has nothing loaded any more).</summary>
    public event Action<string, PlaybackState?>? PlaybackChanged;
    public event Action<string?>? ActiveDeviceChanged;
    /// <summary>This device was removed from the hub or its token is unknown: forget the credentials and pair again.</summary>
    public event Action<string>? Revoked;
    /// <summary>The hub was found at another address: save the credentials.</summary>
    public event Action<HubCredentials>? AddressChanged;
    /// <summary>Another device changed shared records (<c>library.changed</c>), in the order the hub sent them.</summary>
    public event Action<LibraryChangedData>? LibraryChanged;
    /// <summary>Transport failures and hub errors without a request (for logs).</summary>
    public event Action<string>? Diagnostic;

    public void Start()
    {
        lock (_gate)
        {
            if (_loop is not null) return;
            _loop = Task.Run(() => RunAsync(_stop.Token));
        }
    }

    /// <summary>Completes once the client is connected (immediately if it is). Throws when the client stops for good.</summary>
    public Task WaitUntilConnectedAsync(CancellationToken cancellationToken = default)
    {
        Task task;
        lock (_gate) task = _connected.Task;
        return task.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Completes once the connection is known to work, so <see cref="Devices"/>, <see cref="States"/> and
    /// <see cref="ActiveDeviceId"/> are current: right away when the hub answers within <paramref name="answer"/>, else after
    /// connecting again, which starts now instead of after the usual wait. For a computer that may have slept: its
    /// connection can be dead without anyone having noticed. Throws when the client stops for good.
    /// </summary>
    public async Task EnsureConnectedAsync(TimeSpan answer, CancellationToken cancellationToken = default)
    {
        ClientWebSocket? socket;
        lock (_gate) socket = _state == HubConnectionState.Connected ? _socket : null;
        if (socket is not null)
        {
            try
            {
                // On a line known to be slow, the answer waits behind a page or a put that is on its way.
                bool busy;
                lock (_gate) busy = _pace.IsSlow && IsLibraryBusy;
                if (await AnswersAsync(PingAsync(Timeout.InfiniteTimeSpan, cancellationToken), busy ? null : answer, cancellationToken).ConfigureAwait(false)) return;
            }
            catch (HubException)
            {
                // The connection is gone already.
            }
            Diagnostic?.Invoke("the hub doesn't answer; reconnecting");
            lock (_gate)
            {
                // The wait below is for the next welcome, not the last one.
                if (_socket == socket && _connected.Task.IsCompleted) _connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            socket.Abort();
        }
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // Asked already.
        }
        await WaitUntilConnectedAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The device vanished while it played, less than half a minute ago: its connection broke (or the hub's
    /// computer slept), and it is probably connecting again. One that paused first or left earlier isn't coming back by
    /// itself.</summary>
    public bool MayComeBack(string deviceId)
    {
        const long ReturnMs = 30_000;
        lock (_gate)
        {
            // The hub freezes the state of a device that vanishes while playing: both times are that moment, and the device
            // said nothing after it.
            return _devices.TryGetValue(deviceId, out var device) && !device.Online
                && _states.TryGetValue(deviceId, out var state) && state is { IsPlaying: false, PositionAt: { } at } && at == state.UpdatedAt && at >= device.LastSeenAt
                && ServerNow - at < ReturnMs;
        }
    }

    /// <summary>
    /// While connected through the internet address: looks whether the hub answers at home (or over Tailscale) again, and
    /// connects there if so. Call it when the network changed and when the app comes to the front; the client does it by itself
    /// 10 s after such a connection and every 5 minutes. Returns at once, and does nothing in any other state.
    /// </summary>
    public void LookForHome()
    {
        lock (_gate)
            if (_state != HubConnectionState.Connected || !IsThroughInternet) return;
        _ = Task.Run(() => LookForHomeAsync(_stopping));
    }

    public async Task StopAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        Task? loop;
        lock (_gate) loop = _loop;
        if (loop is not null)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
        SetState(HubConnectionState.Stopped);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _stop.Dispose();
    }

    // -----------------------------------------------------------------------------------------------------------
    // Requests

    /// <summary>Publishes this device's playback. Remembered and sent again after every reconnect. When disconnected, or on a
    /// connection that only syncs (<see cref="IsLibraryOnly"/>), it returns at once: the state goes out with the next welcome
    /// that takes it.</summary>
    public async Task PublishStateAsync(PlaybackState state, CancellationToken cancellationToken = default)
    {
        state = state with { PositionAt = state.PositionAt ?? ServerNow, UpdatedAt = null };
        lock (_gate)
        {
            _ownState = state;
            _ownStateCleared = false;
            if (_state != HubConnectionState.Connected || IsLibraryOnly) return;
        }
        await RequestAsync(MessageTypes.StatePublish, new StatePublishData { State = state }, _options.RequestTimeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>This device has nothing loaded any more.</summary>
    public async Task ClearStateAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _ownState = null;
            _ownStateCleared = true;
            if (_state != HubConnectionState.Connected || IsLibraryOnly) return;
        }
        await RequestAsync<object?>(MessageTypes.StateClear, null, _options.RequestTimeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a command and waits until the target ran it. Throws <see cref="HubException"/>: <c>targetOffline</c>,
    /// <c>notFound</c>, <c>commandFailed</c> (with the target's reason), <c>timeout</c>, <c>disconnected</c>.</summary>
    public async Task<string> SendCommandAsync(string targetDeviceId, HubCommand command, CancellationToken cancellationToken = default)
    {
        var reply = await RequestAsync(MessageTypes.CommandSend, new CommandSendData
        {
            Target = targetDeviceId,
            Command = command,
            CommandId = Guid.NewGuid().ToString("N"),
        }, _options.TransferTimeout, cancellationToken).ConfigureAwait(false);
        return reply.DataAs<CommandAckData>()?.CommandId ?? "";
    }

    public Task<string> PlayAsync(string target, CancellationToken ct = default) => SendCommandAsync(target, new HubCommand { Kind = CommandKinds.Play }, ct);
    public Task<string> PauseAsync(string target, CancellationToken ct = default) => SendCommandAsync(target, new HubCommand { Kind = CommandKinds.Pause }, ct);
    public Task<string> NextAsync(string target, CancellationToken ct = default) => SendCommandAsync(target, new HubCommand { Kind = CommandKinds.Next }, ct);
    public Task<string> PreviousAsync(string target, CancellationToken ct = default) => SendCommandAsync(target, new HubCommand { Kind = CommandKinds.Previous }, ct);
    public Task<string> SeekAsync(string target, long positionMs, CancellationToken ct = default) =>
        SendCommandAsync(target, new HubCommand { Kind = CommandKinds.Seek, PositionMs = positionMs }, ct);
    public Task<string> SetVolumeAsync(string target, double volume, CancellationToken ct = default) =>
        SendCommandAsync(target, new HubCommand { Kind = CommandKinds.SetVolume, Volume = volume }, ct);
    public Task<string> PlayTrackAsync(string target, Track track, List<Track>? queue = null, int? index = null, long? positionMs = null, CancellationToken ct = default) =>
        SendCommandAsync(target, new HubCommand { Kind = CommandKinds.PlayTrack, Track = track, Queue = queue, Index = index, PositionMs = positionMs }, ct);

    /// <summary>Moves playback from one device to another: the target starts the source's track and queue at its live
    /// position, then the source pauses. Either device (or a third) may ask.</summary>
    public async Task<TransferResultData> TransferAsync(string fromDeviceId, string toDeviceId, long? positionMs = null, bool? play = null,
        CancellationToken cancellationToken = default)
    {
        var reply = await RequestAsync(MessageTypes.Transfer, new TransferData { From = fromDeviceId, To = toDeviceId, PositionMs = positionMs, Play = play },
            _options.TransferTimeout, cancellationToken).ConfigureAwait(false);
        return reply.DataAs<TransferResultData>() ?? throw new HubException(ErrorCodes.Internal, "empty transfer result");
    }

    public Task RenameDeviceAsync(string deviceId, string name, CancellationToken ct = default) =>
        RequestAsync(MessageTypes.DeviceRename, new DeviceRenameData { DeviceId = deviceId, Name = name }, _options.RequestTimeout, ct);

    /// <summary>Removes a device and revokes its token (this device too: then the client stops).</summary>
    public Task RemoveDeviceAsync(string deviceId, CancellationToken ct = default) =>
        RequestAsync(MessageTypes.DeviceRemove, new DeviceRemoveData { DeviceId = deviceId }, _options.RequestTimeout, ct);

    /// <summary>A one-time code (and link) for pairing another device, to show on this one.</summary>
    public async Task<PairingCodeData> CreatePairingCodeAsync(CancellationToken ct = default)
    {
        var reply = await RequestAsync<object?>(MessageTypes.PairingCreate, null, _options.RequestTimeout, ct).ConfigureAwait(false);
        return reply.DataAs<PairingCodeData>() ?? throw new HubException(ErrorCodes.Internal, "empty pairing code");
    }

    /// <summary>One page of the shared records changed after revision <paramref name="since"/> (0 for everything). Ask
    /// again from the reply's <see cref="LibrarySyncResult.Revision"/> while <see cref="LibrarySyncResult.More"/> is true.
    /// The page is as large as the line carries (<see cref="LinePace"/>).
    /// Throws <see cref="HubException"/> (<c>unsupported</c> on a hub without the library).</summary>
    public async Task<LibrarySyncResult> LibrarySyncAsync(long since, int? limit = null, CancellationToken ct = default)
    {
        (int? MaxBytes, int? Limit) ask;
        lock (_gate) ask = _pace.Ask(_hasPages);
        return await LibraryRequestAsync<LibrarySyncData, LibrarySyncResult>(MessageTypes.LibrarySync,
            new LibrarySyncData { Since = since, Limit = limit ?? ask.Limit, MaxBytes = ask.MaxBytes }, _pace.PageFailed,
            (result, _, received, ms) => _pace.PageCame(received, result.Records.Count, ms), ct).ConfigureAwait(false);
    }

    /// <summary>How many bytes of records the next <see cref="LibraryPutAsync"/> should have at most, by what the line carried so
    /// far. One record alone may be bigger.</summary>
    public int PutBytes
    {
        get
        {
            lock (_gate) return _pace.Put;
        }
    }

    /// <summary>Stores records on the hub (at most 500, under the 1 MiB message limit). The newest <c>updatedAt</c> wins;
    /// older and equal ones are dropped, so sending one again is harmless.</summary>
    public async Task<LibraryPutResult> LibraryPutAsync(IReadOnlyList<LibraryRecord> records, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        return await LibraryRequestAsync<LibraryPutData, LibraryPutResult>(MessageTypes.LibraryPut, new LibraryPutData { Records = [.. records] },
            _pace.PutFailed, (_, sent, _, ms) => _pace.PutCame(sent, ms), ct).ConfigureAwait(false);
    }

    /// <summary>A page or a put. It has no time limit of its own while the line is slow (<see cref="RequestAsync"/>), and tells
    /// <see cref="_pace"/> how it went.</summary>
    private async Task<TResult> LibraryRequestAsync<T, TResult>(string type, T data, Action<long> failed, Action<TResult, int, int, long> came, CancellationToken ct)
        where TResult : class
    {
        var request = new PendingRequest(type);
        var started = Stopwatch.GetTimestamp();
        long Ms() => (long)(Stopwatch.GetElapsedTime(started).TotalMilliseconds * _options.PaceSpeed);
        Envelope reply;
        try
        {
            reply = await RequestAsync(request, data, _options.RequestTimeout, ct).ConfigureAwait(false);
        }
        catch (HubException e) when (e.Code is HubException.Disconnected or ErrorCodes.Timeout)
        {
            if (!_stopping.IsCancellationRequested)
                lock (_gate) failed(Ms());
            throw;
        }
        var result = reply.DataAs<TResult>() ?? throw new HubException(ErrorCodes.Internal, $"empty answer to {type}");
        lock (_gate) came(result, request.Sent, request.Received, Ms());
        return result;
    }

    /// <summary>One part of a song that is downloaded on another device (<see cref="SongFileFetcher"/> asks for them all).
    /// Throws <see cref="HubException"/>, with <see cref="SongFileReasons"/> as its reason when the device gives none.</summary>
    public async Task<SongPartData> AskSongAsync(SongAskData ask, CancellationToken ct = default)
    {
        var reply = await RequestAsync(MessageTypes.SongAsk, ask, _options.RequestTimeout, ct).ConfigureAwait(false);
        return reply.DataAs<SongPartData>() ?? throw new HubException(ErrorCodes.Internal, "empty song part");
    }

    public Task<long> PingAsync(CancellationToken ct = default) => PingAsync(_options.RequestTimeout, ct);

    private async Task<long> PingAsync(TimeSpan timeout, CancellationToken ct)
    {
        var sent = Stopwatch.GetTimestamp();
        var reply = await RequestAsync<object?>(MessageTypes.Ping, null, timeout, ct).ConfigureAwait(false);
        var rtt = (long)Stopwatch.GetElapsedTime(sent).TotalMilliseconds;
        var best = Interlocked.Read(ref _bestRttMs);
        // Keep the estimate from the fastest round trips (their halves are the most symmetric). One that waited behind a long
        // message is worse than the welcome's.
        if (reply.DataAs<PongData>() is { } pong && (best == long.MaxValue ? rtt <= MaxFirstRttMs : rtt <= best + 50))
        {
            Interlocked.Exchange(ref _bestRttMs, Math.Min(rtt, best));
            Interlocked.Exchange(ref _clockOffsetMs, pong.ServerTime + rtt / 2 - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }
        return rtt;
    }

    private const long MaxFirstRttMs = 2_000;

    private sealed class PendingRequest(string type)
    {
        public string Type => type;
        /// <summary>Its place among everything sent.</summary>
        public long Number { get; set; }
        /// <summary>The bytes of the message, and of its reply.</summary>
        public int Sent { get; set; }
        public int Received { get; set; }
        public TaskCompletionSource<Envelope> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Its message or its reply may be long.</summary>
        public bool IsLibrary => type is MessageTypes.LibrarySync or MessageTypes.LibraryPut;
    }

    /// <summary>Under the lock.</summary>
    private bool IsLibraryBusy => _requests.Values.Any(r => r.IsLibrary);

    private Task<Envelope> RequestAsync<T>(string type, T data, TimeSpan timeout, CancellationToken cancellationToken) =>
        RequestAsync(new PendingRequest(type), data, timeout, cancellationToken);

    private async Task<Envelope> RequestAsync<T>(PendingRequest request, T data, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var id = "r" + Interlocked.Increment(ref _nextRequestId).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var json = (data is null ? Envelope.Create(request.Type, id: id) : Envelope.Create(request.Type, data, id: id)).ToJson();
        if (request.IsLibrary) request.Sent = Encoding.UTF8.GetByteCount(json);
        lock (_gate)
        {
            if (_outbox is null || _state != HubConnectionState.Connected)
                throw new HubException(HubException.Disconnected, "not connected to the hub");
            request.Number = ++_lastRequest;
            if (request.IsLibrary && !IsLibraryBusy) Interlocked.Exchange(ref _handed, 0);
            _requests[id] = request;
            _outbox.Writer.TryWrite(json);
        }
        try
        {
            while (true)
            {
                try
                {
                    return await request.Completion.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    // The hub answers in order: while no later ping is answered either, the page or put is still on its way over a
                    // slow line, and whether the line is dead is the heartbeat's to say.
                    if (!request.IsLibrary || Interlocked.Read(ref _answeredPing) > request.Number)
                        throw new HubException(ErrorCodes.Timeout, $"no reply to {request.Type} in time");
                }
            }
        }
        finally
        {
            lock (_gate) _requests.Remove(id);
        }
    }

    // -----------------------------------------------------------------------------------------------------------
    // Connection loop

    private async Task RunAsync(CancellationToken stop)
    {
        var attempt = 0;
        var failures = 0;
        while (!stop.IsCancellationRequested)
        {
            _wasWelcomed = false;
            SetState(HubConnectionState.Connecting);
            var startedAt = Stopwatch.GetTimestamp();
            int? closeCode = null;
            string? closeReason = null;
            try
            {
                (closeCode, closeReason) = await RunConnectionAsync(stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e) when (e is WebSocketException or IOException or HttpRequestException or OperationCanceledException or TimeoutException
                                          or System.Security.Authentication.AuthenticationException or JsonException or HubException)
            {
                Diagnostic?.Invoke($"connection failed: {e.Message}");
            }

            if (closeCode is { } code && CloseCodes.IsTerminal(code))
            {
                StopCode = code;
                StopReason = closeReason;
                Diagnostic?.Invoke($"hub closed the connection for good: {code} {closeReason}");
                if (code is CloseCodes.Revoked or CloseCodes.Unauthorized) Revoked?.Invoke(closeReason ?? "removed");
                lock (_gate) _connected.TrySetException(new HubException(code == CloseCodes.UnsupportedProtocol ? ErrorCodes.UnsupportedProtocol : ErrorCodes.Unauthorized, closeReason));
                SetState(HubConnectionState.Stopped);
                return;
            }
            SetState(HubConnectionState.Disconnected);
            if (TakeHome() is { } home)
            {
                SetAddress(home);
                failures = 0;
                continue;
            }
            if (_wasWelcomed)
            {
                failures = 0;
            }
            else
            {
                failures++;
                NextAddress();
                // With an internet address known every address gets its turn first, without a pause and without a search that
                // takes seconds: away from home it is the last one that answers.
                var round = _credentials.InternetUrl is null ? 0 : _credentials.Addresses.Count;
                if (failures < round) continue;
                var locateAfter = Math.Max(_options.LocateAfter, round);
                if (failures >= locateAfter && (failures - locateAfter) % Math.Max(1, _options.LocateEvery) == 0
                    && await FindHubAsync(stop).ConfigureAwait(false)) continue;
                if (stop.IsCancellationRequested) break;
            }
            if (Stopwatch.GetElapsedTime(startedAt) > TimeSpan.FromSeconds(30)) attempt = 0;
            var delay = closeCode == CloseCodes.PresenceTimeout && attempt == 0 ? TimeSpan.Zero : Backoff(attempt++);
            try
            {
                if (await _wake.WaitAsync(delay, stop).ConfigureAwait(false)) attempt = 0;
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void SetAddress(Uri address)
    {
        lock (_gate) _address = address;
    }

    /// <summary>The hub didn't answer: the address it was found at, the one it was paired with, the one it named for away from
    /// home and the one on the internet take turns (at home it answers at its local address, away from home only through
    /// Tailscale or the internet).</summary>
    private void NextAddress()
    {
        var all = _credentials.Addresses;
        var at = 0;
        while (at < all.Count && !HubCredentials.SameAddress(all[at], _address)) at++;
        SetAddress(all[at + 1 < all.Count ? at + 1 : 0]);
    }

    /// <summary>Keeps where the hub said it answers. True when something is new.</summary>
    private bool KeepAddresses(WelcomeData welcome, Uri address)
    {
        HubCredentials before, now;
        lock (_gate)
        {
            before = _credentials;
            now = before.With(welcome, address);
            if (now == before) return false;
            _credentials = now;
        }
        if (now.AwayUrl != before.AwayUrl)
            Diagnostic?.Invoke(now.AwayUrl is null ? "the hub has no address away from home" : $"away from home the hub is at {now.AwayUrl.Host}");
        if (now.InternetUrl != before.InternetUrl)
            Diagnostic?.Invoke(now.InternetUrl is null ? "the hub has no address on the internet" : $"on the internet the hub is at {now.InternetUrl.Host}");
        if (now.HubUrl != before.HubUrl || now.FoundUrl != before.FoundUrl) Diagnostic?.Invoke($"at home the hub is at {(now.FoundUrl ?? now.HubUrl).Host}");
        return true;
    }

    // -----------------------------------------------------------------------------------------------------------
    // From the internet address back to the full way

    /// <summary>Under the lock. The address counts too: a hub behind a proxy of its owner's doesn't know the way in.</summary>
    private bool IsThroughInternet => _internet || _credentials.IsInternet(_address);

    /// <summary>No network event follows when the hub restarted, the PC woke up or the Wi-Fi was gone for a moment, and then the
    /// internet address may answer first: so the client looks by itself.</summary>
    private async Task HomeLoopAsync(CancellationToken connection)
    {
        var wait = _wentHome ? _options.HomeLookEvery : _options.HomeLookAfter;
        _wentHome = false;
        while (true)
        {
            await Task.Delay(wait, connection).ConfigureAwait(false);
            await LookForHomeAsync(connection).ConfigureAwait(false);
            wait = _options.HomeLookEvery;
        }
    }

    private async Task LookForHomeAsync(CancellationToken stop)
    {
        lock (_gate)
        {
            // The network may have changed since the running look asked.
            _lookAgain = _looking;
            if (_looking) return;
            _looking = true;
        }
        for (var again = true; again;)
        {
            try
            {
                await LookOnceAsync(stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            lock (_gate)
            {
                again = _lookAgain && !stop.IsCancellationRequested;
                _lookAgain = false;
                if (!again) _looking = false;
            }
        }
    }

    private async Task LookOnceAsync(CancellationToken stop)
    {
        ClientWebSocket? socket;
        HubCredentials credentials;
        List<Uri> near;
        lock (_gate)
        {
            if (_state != HubConnectionState.Connected || !IsThroughInternet || _socket is null) return;
            socket = _socket;
            credentials = _credentials;
            near = [.. credentials.Addresses.Where(url => !credentials.IsInternet(url) && !HubCredentials.SameAddress(url, _address))];
        }
        if (credentials.HubId.Length == 0) return;
        // All at once, so one that doesn't answer costs no time; the first in order wins.
        var asked = near.Select(url => HubSignIn.InfoAsync(url, credentials.PinFor(url), _options.SystemCheck, _options.HomeAnswerTimeout, stop)).ToList();
        for (var i = 0; i < near.Count; i++)
        {
            if ((await asked[i].ConfigureAwait(false))?.Id != credentials.HubId) continue;
            lock (_gate)
            {
                if (_socket != socket || _state != HubConnectionState.Connected) return;
                _home = near[i];
            }
            Diagnostic?.Invoke($"the hub answers at {near[i].Host} again; connecting there");
            socket.Abort();
            return;
        }
    }

    private Uri? TakeHome()
    {
        lock (_gate)
        {
            var home = _home;
            _home = null;
            if (home is not null) _wentHome = true;
            return home;
        }
    }

    /// <summary>Looks for the hub on the local network. True when it answers somewhere.</summary>
    private async Task<bool> FindHubAsync(CancellationToken stop)
    {
        if (_options.Locate is not { } locate || _credentials.Fingerprint is null) return false;
        Uri? url;
        try
        {
            url = await locate(_credentials, stop).ConfigureAwait(false);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or System.Net.Sockets.SocketException or HubException)
        {
            return false;
        }
        if (url is null || stop.IsCancellationRequested) return false;
        var found = url == _credentials.HubUrl ? null : url;
        if (_credentials.FoundUrl != found)
        {
            lock (_gate) _credentials = _credentials with { FoundUrl = found };
            Diagnostic?.Invoke($"the hub is at {url.Host} now");
            AddressChanged?.Invoke(_credentials);
        }
        SetAddress(url);
        return true;
    }

    private TimeSpan Backoff(int attempt)
    {
        var ms = _options.MinReconnectDelay.TotalMilliseconds * Math.Pow(2, Math.Min(attempt, 16));
        ms = Math.Min(ms, _options.MaxReconnectDelay.TotalMilliseconds);
        return TimeSpan.FromMilliseconds(ms * (0.5 + Random.Shared.NextDouble() * 0.5));
    }

    private async Task<(int? Code, string? Reason)> RunConnectionAsync(CancellationToken stop)
    {
        using var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        var address = _address;
        if (address.Scheme == Uri.UriSchemeHttps)
            socket.Options.RemoteCertificateValidationCallback = HubPairing.Validator(_credentials.PinFor(address), _options.SystemCheck);
        var builder = new UriBuilder(new Uri(address, HubProtocol.WebSocketPath))
        {
            Scheme = address.Scheme == Uri.UriSchemeHttps ? "wss" : "ws",
        };
        using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            var near = _credentials.InternetUrl is not null && !_credentials.IsInternet(address);
            connectTimeout.CancelAfter(near && _options.NearConnectTimeout < _options.ConnectTimeout ? _options.NearConnectTimeout : _options.ConnectTimeout);
            await socket.ConnectAsync(builder.Uri, connectTimeout.Token).ConfigureAwait(false);
        }

        var outbox = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
        using var connection = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var writer = WriteLoopAsync(socket, outbox, connection.Token);
        lock (_gate)
        {
            _outbox = outbox;
            _socket = socket;
        }
        outbox.Writer.TryWrite(Envelope.Create(MessageTypes.Hello, new HelloData
        {
            Token = _credentials.Token,
            Protocol = HubProtocol.Version,
            Device = _options.Device,
        }, id: "hello").ToJson());

        Task? heartbeat = null, homeward = null;
        var welcomed = false;
        using var welcomeTimeout = new CancellationTokenSource(_options.ConnectTimeout);
        await using var _ = welcomeTimeout.Token.Register(() => { if (!welcomed) socket.Abort(); });
        try
        {
            var buffer = new byte[16 * 1024];
            using var message = new MemoryStream();
            while (socket.State == WebSocketState.Open || socket.State == WebSocketState.CloseSent)
            {
                var result = await socket.ReceiveAsync(buffer.AsMemory(), connection.Token).ConfigureAwait(false);
                Moved();
                if (result.MessageType == WebSocketMessageType.Close) break;
                if (message.Length + result.Count > HubProtocol.MaxMessageBytes) throw new WebSocketException("message too large");
                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage)
                {
                    // A long welcome over a slow line.
                    if (!welcomed) welcomeTimeout.CancelAfter(_options.ConnectTimeout);
                    continue;
                }
                var received = (int)message.Length;
                var text = Encoding.UTF8.GetString(message.GetBuffer(), 0, received);
                message.SetLength(0);
                var envelope = Envelope.Parse(text);
                if (envelope.Type == MessageTypes.Welcome && envelope.DataAs<WelcomeData>() is { } welcome)
                {
                    if (_credentials.IsForeign(welcome, address))
                        throw new HubException(HubException.Disconnected, $"another hub answers at {address.Host}; nothing was taken from it or sent to it");
                    welcomed = true;
                    _wasWelcomed = true;
                    // First, so whoever hears of the welcome already sees whether this is the own network.
                    var changed = KeepAddresses(welcome, address);
                    OnWelcome(welcome);
                    if (changed) AddressChanged?.Invoke(_credentials);
                    bool outside;
                    lock (_gate) outside = IsThroughInternet;
                    if (outside) homeward ??= HomeLoopAsync(connection.Token);
                    else _wentHome = false;
                    heartbeat = HeartbeatLoopAsync(socket, TimeSpan.FromSeconds(Math.Max(1, welcome.HeartbeatSeconds)), connection.Token);
                    continue;
                }
                Dispatch(envelope, received, connection.Token);
            }
            if (socket.State == WebSocketState.CloseReceived)
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None).ConfigureAwait(false);
            return ((int?)socket.CloseStatus, socket.CloseStatusDescription);
        }
        finally
        {
            lock (_gate)
            {
                if (_outbox == outbox) _outbox = null;
                if (_socket == socket) _socket = null;
                if (_state == HubConnectionState.Connected && _connected.Task.IsCompleted) _connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            outbox.Writer.TryComplete();
            await connection.CancelAsync().ConfigureAwait(false);
            // Here, so it also holds for a client that is stopped: nobody waits for an answer that can't come any more.
            FailRequests(new HubException(HubException.Disconnected, "the connection to the hub closed"));
            await IgnoreAsync(writer).ConfigureAwait(false);
            if (heartbeat is not null) await IgnoreAsync(heartbeat).ConfigureAwait(false);
            if (homeward is not null) await IgnoreAsync(homeward).ConfigureAwait(false);
            if (stop.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                using var closeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "client stopping", closeTimeout.Token).ConfigureAwait(false);
                }
                catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException)
                {
                }
            }
        }
    }

    private static async Task IgnoreAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The connection is over; its loops end however they end.
        }
    }

    private async Task WriteLoopAsync(ClientWebSocket socket, Channel<string> outbox, CancellationToken cancellation)
    {
        // A long message goes piece by piece: each one that is taken off our hands says that the line still moves, unless the
        // system takes them all at once (_handed). A short one doesn't, it is taken on a dead line too.
        const int Piece = 16 * 1024;
        await foreach (var json in outbox.Reader.ReadAllAsync(cancellation).ConfigureAwait(false))
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            for (var at = 0; at < bytes.Length; at += Piece)
            {
                var piece = bytes.AsMemory(at, Math.Min(Piece, bytes.Length - at));
                await socket.SendAsync(piece, WebSocketMessageType.Text, at + piece.Length == bytes.Length, cancellation).ConfigureAwait(false);
                Interlocked.Add(ref _handed, piece.Length);
                if (bytes.Length > Piece) Moved();
            }
        }
    }

    private void Moved() => Interlocked.Exchange(ref _movedAt, Stopwatch.GetTimestamp());

    /// <summary>How long the line may be quiet while an answer is due: two heartbeats.</summary>
    private TimeSpan _quiet;

    private async Task HeartbeatLoopAsync(ClientWebSocket socket, TimeSpan interval, CancellationToken cancellation)
    {
        _quiet = interval * 2;
        var watch = Task.CompletedTask;
        while (!cancellation.IsCancellationRequested)
        {
            await Task.Delay(interval, cancellation).ConfigureAwait(false);
            // Also while the answer before still waits behind a long message: the hub wants to hear of this device.
            var ping = PingAsync(Timeout.InfiniteTimeSpan, cancellation);
            if (watch.IsCompleted) watch = WatchAsync(ping, socket, cancellation);
            else _ = IgnoreAsync(ping);
        }
    }

    private async Task WatchAsync(Task ping, ClientWebSocket socket, CancellationToken cancellation)
    {
        try
        {
            if (await AnswersAsync(ping, null, cancellation).ConfigureAwait(false)) return;
        }
        catch (Exception e) when (e is HubException or OperationCanceledException)
        {
            if (cancellation.IsCancellationRequested) return;
        }
        Diagnostic?.Invoke("heartbeat unanswered; reconnecting");
        socket.Abort();
    }

    /// <summary>Whether the ping is answered. It may take as long as it needs while the line moves: not when nothing came in and
    /// nothing went out for <paramref name="answer"/>. Null: for two heartbeats, and longer while a page or put is on its way
    /// (<see cref="LinePace.QuietMs"/>).</summary>
    private async Task<bool> AnswersAsync(Task ping, TimeSpan? answer, CancellationToken cancellationToken)
    {
        var asked = Stopwatch.GetTimestamp();
        while (true)
        {
            var quiet = answer ?? _quiet;
            if (answer is null)
            {
                lock (_gate)
                    if (IsLibraryBusy)
                        quiet = TimeSpan.FromMilliseconds(_pace.QuietMs((long)(_quiet.TotalMilliseconds * _options.PaceSpeed), Interlocked.Read(ref _handed)) / _options.PaceSpeed);
            }
            var left = quiet - Stopwatch.GetElapsedTime(Math.Max(asked, Interlocked.Read(ref _movedAt)));
            if (left <= TimeSpan.Zero)
            {
                _ = IgnoreAsync(ping);
                return false;
            }
            try
            {
                await ping.WaitAsync(left, cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (TimeoutException)
            {
            }
        }
    }

    private void OnWelcome(WelcomeData welcome)
    {
        Interlocked.Exchange(ref _clockOffsetMs, welcome.ServerTime - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Interlocked.Exchange(ref _bestRttMs, long.MaxValue);
        PlaybackState? republish;
        bool clear;
        lock (_gate)
        {
            Hub = welcome.Hub;
            HasLibrary = welcome.Features.Contains(HubFeatures.Library);
            _hasPages = welcome.Features.Contains(HubFeatures.Pages);
            HasSync = welcome.Features.Contains(HubFeatures.Sync);
            HasParty = welcome.Features.Contains(HubFeatures.Party);
            // When somebody plays together, the hub says so next.
            _sync = null;
            HasSongFiles = welcome.Features.Contains(HubFeatures.SongFiles);
            IsLibraryOnly = welcome.Access == HubAccess.Library;
            _internet = welcome.Internet == true;
            _devices.Clear();
            foreach (var device in welcome.Snapshot.Devices) _devices[device.Id] = device;
            _states.Clear();
            foreach (var entry in welcome.Snapshot.States)
                if (entry.State is not null && entry.DeviceId != DeviceId) _states[entry.DeviceId] = entry.State;
            _activeDeviceId = welcome.Snapshot.ActiveDeviceId;
            _state = HubConnectionState.Connected;
            // Rule: after every welcome the client publishes its full state again (or clears it).
            // One that only syncs would throw it away; it waits for the next that doesn't.
            republish = IsLibraryOnly ? null : _ownState;
            clear = _ownStateCleared && !IsLibraryOnly;
            if (republish is { PositionAt: { } at })
            {
                var now = ServerNow;
                republish = republish with { PositionMs = republish.LivePositionMs(now), PositionAt = now };
                _ownState = republish;
            }
            if (republish is not null) _outbox?.Writer.TryWrite(Envelope.Create(MessageTypes.StatePublish, new StatePublishData { State = republish }).ToJson());
            else if (clear) _outbox?.Writer.TryWrite(Envelope.Create(MessageTypes.StateClear).ToJson());
            _connected.TrySetResult();
        }
        ConnectionStateChanged?.Invoke(HubConnectionState.Connected);
        Welcomed?.Invoke(welcome);
    }

    private void Dispatch(Envelope envelope, int received, CancellationToken connection)
    {
        switch (envelope.Type)
        {
            case MessageTypes.Ok:
            case MessageTypes.Error:
                if (envelope.Re is { } re)
                {
                    PendingRequest? request;
                    lock (_gate) _requests.Remove(re, out request);
                    if (request is null) return;
                    request.Received = received;
                    if (request.Type == MessageTypes.Ping) Interlocked.Exchange(ref _answeredPing, request.Number);
                    if (envelope.Type == MessageTypes.Ok) request.Completion.TrySetResult(envelope);
                    else
                    {
                        var error = envelope.DataAs<ErrorData>() ?? new ErrorData { Code = ErrorCodes.Internal };
                        request.Completion.TrySetException(new HubException(error.Code, error.Message, error.Reason, error.RetryAfterMs));
                    }
                }
                else if (envelope.Type == MessageTypes.Error)
                {
                    var error = envelope.DataAs<ErrorData>();
                    Diagnostic?.Invoke($"hub error: {error?.Code} {error?.Message}");
                }
                return;
            case MessageTypes.DeviceUpdated when envelope.DataAs<DeviceUpdatedData>() is { } updated:
                lock (_gate) _devices[updated.Device.Id] = updated.Device;
                DeviceUpdated?.Invoke(updated.Device);
                return;
            case MessageTypes.DeviceRemoved when envelope.DataAs<DeviceRemovedData>() is { } removed:
                lock (_gate)
                {
                    _devices.Remove(removed.DeviceId);
                    _states.Remove(removed.DeviceId);
                }
                DeviceRemoved?.Invoke(removed.DeviceId);
                return;
            case MessageTypes.StateChanged when envelope.DataAs<StateChangedData>() is { } changed:
                lock (_gate)
                {
                    if (changed.State is null) _states.Remove(changed.DeviceId);
                    else _states[changed.DeviceId] = changed.State;
                }
                PlaybackChanged?.Invoke(changed.DeviceId, changed.State);
                return;
            case MessageTypes.ActiveChanged:
                var active = envelope.DataAs<ActiveChangedData>()?.DeviceId;
                lock (_gate) _activeDeviceId = active;
                ActiveDeviceChanged?.Invoke(active);
                return;
            case MessageTypes.Command when envelope.DataAs<CommandData>() is { } command:
                _ = RunCommandAsync(command, connection);
                return;
            case MessageTypes.SongAsked when envelope.DataAs<SongAskedData>() is { } asked:
                _ = GiveSongAsync(asked, connection);
                return;
            case MessageTypes.LibraryChanged when envelope.DataAs<LibraryChangedData>() is { } library:
                LibraryChanged?.Invoke(library);
                return;
            case MessageTypes.SyncChanged:
                OnSyncChanged(envelope.DataAs<SyncChangedData>()?.Sync);
                return;
            case MessageTypes.Revoked:
                Diagnostic?.Invoke("this device was removed from the hub: " + envelope.DataAs<RevokedData>()?.Reason);
                return;
            default:
                OnParty(envelope);
                return; // newer hubs may send types this client doesn't know
        }
    }

    private async Task RunCommandAsync(CommandData command, CancellationToken connection)
    {
        CommandResultData result;
        try
        {
            result = _options.CommandHandler is { } handler
                ? await handler(command, connection).ConfigureAwait(false)
                : new CommandResultData { Ok = false, Reason = CommandFailureReasons.Unsupported, Message = "this device doesn't take commands" };
        }
        catch (Exception e) when (e is not OperationCanceledException || !connection.IsCancellationRequested)
        {
            result = new CommandResultData { Ok = false, Reason = CommandFailureReasons.Failed, Message = e.Message };
        }
        catch (OperationCanceledException)
        {
            return;
        }
        result = result with { CommandId = command.CommandId };
        lock (_gate) _outbox?.Writer.TryWrite(Envelope.Create(MessageTypes.CommandResult, result).ToJson());
    }

    private async Task GiveSongAsync(SongAskedData asked, CancellationToken connection)
    {
        SongPartData part;
        try
        {
            part = _options.SongHandler is { } handler
                ? await Task.Run(() => handler(asked, connection), connection).ConfigureAwait(false)
                : new SongPartData { Reason = SongFileReasons.Off };
        }
        catch (OperationCanceledException) when (connection.IsCancellationRequested)
        {
            return;
        }
        catch (Exception e)
        {
            Diagnostic?.Invoke($"couldn't give a song: {e.Message}");
            part = new SongPartData { Reason = SongFileReasons.Failed };
        }
        lock (_gate) _outbox?.Writer.TryWrite(Envelope.Create(MessageTypes.SongPart, part with { AskId = asked.AskId }).ToJson());
    }

    private void FailRequests(HubException error)
    {
        List<PendingRequest> pending;
        lock (_gate)
        {
            pending = _requests.Values.ToList();
            _requests.Clear();
        }
        foreach (var request in pending) request.Completion.TrySetException(error);
    }

    private void SetState(HubConnectionState state)
    {
        lock (_gate)
        {
            if (_state == state || (_state == HubConnectionState.Stopped && state != HubConnectionState.Stopped)) return;
            _state = state;
            if (state == HubConnectionState.Stopped) _connected.TrySetException(new HubException(HubException.Disconnected, "the client stopped"));
        }
        ConnectionStateChanged?.Invoke(state);
    }
}
