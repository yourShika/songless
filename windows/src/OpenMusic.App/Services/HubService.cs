using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using OpenMusic.Core;
using Songless.Devices;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Songless.Hub;
using Songless.Hub.Client;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Services;

/// <summary>
/// This PC on the Songless Hub: the pairing (saved with DPAPI), the connection, what this PC plays published to the
/// other devices, their commands run on this PC's player, and commands and transfers sent to them. Optionally hosts the
/// hub itself (Settings › Devices › Run the hub on this PC) and pairs this PC with it. Keeps the Songless playlists, the
/// plays and Flow's transitions the same on every device (HubLibrarySync.swift on the iPhone; see the library region below).
/// <para>Everything public is used on the UI thread; <see cref="Changed"/> is raised there.</para>
/// </summary>
public sealed partial class HubService
{
    private readonly AppSettings _settings;
    private readonly PlayerController _player;
    private readonly Func<Track, bool> _canPlay;
    private readonly DispatcherQueue _ui;
    private readonly DpapiSecretStore _secrets;
    private readonly string _secretName;
    private readonly string _hostDirectory;
    private readonly bool _demo;
    private readonly DispatcherQueueTimer _publishTimer;
    private readonly MixStore _mixes;
    private readonly PlayLog _playLog;
    private readonly TransitionLedger _transitions;
    private readonly SharedRecordStore _shared;
    private readonly DispatcherQueueTimer _libraryTimer;
    private LibrarySync? _library;
    /// <summary>The library was fetched from the hub again after a damaged file (once per run).</summary>
    private bool _libraryStartedOver;
    private SyncRun _sync = new();
    private IReadOnlyList<string> _tooLargeToShare = [];
    private HubClient? _client;
    private HubCredentials? _credentials;
    private SonglessHub? _host;
    /// <summary>Starts the hub again after it couldn't start (<see cref="HubHostRetry"/>).</summary>
    private readonly DispatcherQueueTimer _hostRetryTimer;
    private int _hostFailures;
    private string? _ownHubId;
    /// <summary>Looks for the hub of this PC while this app doesn't run it (<see cref="FindOwnHubAsync"/>).</summary>
    private readonly DispatcherQueueTimer _ownHubTimer;
    private bool _findingOwnHub;
    private bool _changeQueued;
    private string _lastPublished = "";

    public HubService(AppSettings settings, PlayerController player, Func<Track, bool> canPlay, DispatcherQueue ui, DpapiSecretStore secrets, bool demo, bool allowed,
        MixStore mixes, PlayLog playLog, TransitionLedger transitions, SharedRecordStore shared)
    {
        _shared = shared;
        _mixes = mixes;
        _playLog = playLog;
        _transitions = transitions;
        _settings = settings;
        _player = player;
        _canPlay = canPlay;
        _ui = ui;
        _secrets = secrets;
        _secretName = demo ? "hub-demo" : "hub";
        _hostDirectory = Path.Combine(AppServices.DataDirectory, demo ? "hub-demo" : "hub");
        IsAllowed = allowed;
        _demo = demo;
        _publishTimer = ui.CreateTimer();
        _publishTimer.Interval = TimeSpan.FromMilliseconds(300);
        _publishTimer.IsRepeating = false;
        _publishTimer.Tick += (_, _) => _ = PublishAsync();
        _hostRetryTimer = ui.CreateTimer();
        _hostRetryTimer.IsRepeating = false;
        _hostRetryTimer.Tick += (_, _) => _ = StartHostAsync();
        _ownHubTimer = ui.CreateTimer();
        _ownHubTimer.Interval = TimeSpan.FromMinutes(1);
        _ownHubTimer.Tick += (_, _) => _ = FindOwnHubAsync();
        _libraryTimer = ui.CreateTimer();
        _libraryTimer.Interval = TimeSpan.FromSeconds(1.5);
        _libraryTimer.IsRepeating = false;
        _libraryTimer.Tick += (_, _) => _ = PushLibraryAsync(afterCatchUp: false);
        _session = new SessionKeeper(player, Path.Combine(AppServices.DataDirectory, demo ? "session-demo.txt" : "session.txt"), HubTracks.Key,
            song => HubTracks.FromHub(song) is { } track && canPlay(track) ? track : null);
        _holdTimer = ui.CreateTimer();
        _holdTimer.IsRepeating = false;
        _holdTimer.Tick += (_, _) => RaiseChanged();
        _loadEndTimer = ui.CreateTimer();
        _loadEndTimer.IsRepeating = false;
        _loadEndTimer.Tick += (_, _) => RaiseChanged();
    }

    /// <summary>Off in demo runs unless <c>--hub</c>.</summary>
    public bool IsAllowed { get; }

    public event Action? Changed;

    public HubCredentials? Credentials => _credentials;
    public bool IsPaired => _credentials is not null;
    public HubConnectionState State => _client?.State ?? HubConnectionState.Stopped;
    /// <summary>The connection was made anew, or given up (null).</summary>
    internal event Action<HubClient?>? ClientChanged;

    public bool IsConnected => State == HubConnectionState.Connected;
    public string? DeviceId =>
#if DEBUG
        TestDevices is not null ? "pc" :
#endif
        _credentials?.DeviceId;
    public string HubName => _client?.Hub?.Name ?? _credentials?.HubName ?? "";
    public SonglessHub? Host => _host;
    public string? HostError { get; private set; }
    public bool IsStartingHost { get; private set; }
    /// <summary>The hub couldn't start and is started again by itself in a moment.</summary>
    public bool WillRetryHost => _hostRetryTimer.IsRunning;
    /// <summary>Paired with the hub this app runs, not with one elsewhere.</summary>
    private bool IsPairedWithOwnHub => _credentials is { Account: null, HubId.Length: > 0 } c && c.HubId == OwnHubId;
    /// <summary>Why the last command or transfer failed, for the Devices list.</summary>
    public string? LastError { get; private set; }

    public IReadOnlyList<H.DeviceView> Devices =>
#if DEBUG
        TestDevices ??
#endif
        _client?.Devices ?? [];
    public IReadOnlyList<H.DeviceView> OtherDevices => [.. Devices.Where(d => d.Id != DeviceId)];
    public string? ActiveDeviceId => _client?.ActiveDeviceId;

    public H.DeviceView? Me => Devices.FirstOrDefault(d => d.Id == DeviceId);

    /// <summary>This PC shares its Songless playlists, plays and transitions with the paired hub, both ways. A pairing made in
    /// Settings › Devices saves the user's answer (off unless they turned it on); a pairing from before the question
    /// existed shares, as it always did (HubLibrarySync.isSharing on the iPhone).</summary>
    public bool SharesLibrary => _credentials is { } c && SharesWith(c.HubId);

    private bool SharesWith(string hubId) => !_settings.Values.HubShareLibrary.TryGetValue(hubId, out var on) || on;

    /// <summary>Names of Songless playlists that are too large for the hub and so stay on this PC (Settings › Devices).</summary>
    public IReadOnlyList<string> TooLargeToShare => SharesLibrary ? _tooLargeToShare : [];

    /// <summary>The address this PC reaches its hub at (it can differ from the one it was paired with: the hub is found
    /// again on the local network when its address changes).</summary>
    public Uri? Address => _client?.Address ?? _credentials?.FoundUrl ?? _credentials?.HubUrl;
    /// <summary>Where the hub answers away from home (its Tailscale address), when it said so.</summary>
    public Uri? AwayAddress => _credentials?.AwayUrl;

    /// <summary>Turns sharing the library with the paired hub on or off; on catches up at once when connected.</summary>
    public void SetSharesLibrary(bool on)
    {
        if (_credentials is not { } credentials) return;
        _settings.Values.HubShareLibrary[credentials.HubId] = on;
        _settings.Save();
        Log.Info($"hub: library sharing {(on ? "on" : "off")}");
        if (on && _client is { State: HubConnectionState.Connected } client) _ = CatchUpAsync(client, _library);
        RaiseChanged();
    }

#if DEBUG
    private (H.DeviceView Device, H.PlaybackState State)? _testRemote;

    /// <summary>Debug self-test: pretends another device is the active one; commands to it change only this state.</summary>
    internal (H.DeviceView Device, H.PlaybackState State)? TestRemote
    {
        get => _testRemote;
        set
        {
            _testRemote = value;
            RaiseChanged();
        }
    }
#endif

    public H.PlaybackState? StateOf(string deviceId) =>
#if DEBUG
        _testRemote is { } test && test.Device.Id == deviceId ? test.State :
#endif
        _client is { } c && c.States.TryGetValue(deviceId, out var s) ? s : null;

    /// <summary>What the other devices play, also while one loads its next song: until it sounds, the device says it doesn't
    /// play (this PC too, see <c>LocalState</c>), as when somebody paused it.</summary>
    private readonly RemotePlaying _remotePlaying = new();
    /// <summary>Tells again once a load seen is no longer taken for one.</summary>
    private readonly DispatcherQueueTimer _loadEndTimer;

    /// <summary>Whether the device plays: it says so, or it loads its next song. The bar, its Play/Pause, Space and the media
    /// keys, and where a song picked here plays go by this, not by <c>IsPlaying</c> alone.</summary>
    public bool Plays(string deviceId, H.PlaybackState state) => _remotePlaying.Plays(deviceId, state.IsPlaying, DateTimeOffset.UtcNow);

    /// <summary>The device loads its next song (it said it plays a moment before).</summary>
    public bool Loads(string deviceId) => _remotePlaying.Loads(deviceId, DateTimeOffset.UtcNow);

    /// <summary>What the devices say now, before anybody is told of the change.</summary>
    private void SeeStates()
    {
        var now = DateTimeOffset.UtcNow;
        IEnumerable<string> ids = Devices.Select(d => d.Id);
#if DEBUG
        if (_testRemote is { } test) ids = ids.Append(test.Device.Id);
#endif
        foreach (var id in ids.Distinct())
            if (StateOf(id) is { } state) _remotePlaying.See(id, state.IsPlaying, state.Track is { } song ? HubTracks.Original(song) : null, now, state.Loading);
        _loadEndTimer.Stop();
        if (_remotePlaying.NextEnd(now) is not { } end) return;
        _loadEndTimer.Interval = end - now + TimeSpan.FromMilliseconds(100);
        _loadEndTimer.Start();
    }

    /// <summary>Another device plays, or was paused from here a moment ago: the bottom bar controls it. In sync this PC plays
    /// the same: the bar is its own.</summary>
    public H.DeviceView? ActiveRemote =>
#if DEBUG
        _testRemote is { } test ? test.Device :
#endif
        App.Services?.Sync?.IsActive == true ? null : Shown(ActiveDeviceId) ?? Shown(_held);

    private H.DeviceView? Shown(string? id) =>
        id is not null && id != DeviceId && Devices.FirstOrDefault(d => d.Id == id) is { Online: true } device && StateOf(id) is { Track: not null } state
        && (Plays(id, state) || (FollowsSession ? id == _held && H.SessionFollow.Holds(state, _heldSince, HubNow) : id == ActiveDeviceId)) ? device : null;

    public double LivePosition(H.PlaybackState state) => (_client?.LivePositionMs(state) ?? state.LivePositionMs(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())) / 1000.0;

    public string StatusText => !IsAllowed ? Strings.T("Off in demo runs.")
        : _credentials is null ? Strings.T("Not paired with a hub.")
        : IsPairedWithOwnHub && !_settings.Values.HubHost && _client is null ? Strings.T("The hub on this PC is off.")
        : IsPairedWithOwnHub && _client is null && HostError is { } failed ? failed
        : State switch
        {
            HubConnectionState.Connected when IsLibraryOnly => Strings.T("Syncing only"),
            HubConnectionState.Connected => Strings.F("Connected to {0}.", HubName),
            HubConnectionState.Stopped when _client?.StopReason is { } why => Strings.F("Disconnected: {0}", why),
            _ => Strings.F("Connecting to {0}…", HubName),
        };

    /// <summary><c>--device-name</c>: the name this PC shows on the hub, for this run only.</summary>
    public static string? NameOverride { get; set; }

    public static H.DeviceInfo ThisDevice(AppSettings settings) => new()
    {
        Name = !string.IsNullOrWhiteSpace(NameOverride) ? NameOverride!.Trim()
            : string.IsNullOrWhiteSpace(settings.Values.DeviceName) ? Environment.MachineName : settings.Values.DeviceName!,
        Kind = H.DeviceKinds.Pc,
        Model = "Windows",
        AppVersion = ProductInfo.Version,
        InstallId = settings.Values.HubInstallId,
        Commands = [.. H.CommandKinds.Announced, H.SongFiles.Gives, H.SongPack.Gives],
    };

    // ---------------------------------------------------------------------------------------------------------
    // Start, pairing

    public void Start()
    {
        if (!IsAllowed) return;
        var told = _player.OnLoadFailure;
        _player.OnLoadFailure = failure =>
        {
            _loadFailed = true;
            told?.Invoke(failure);
        };
        _player.PropertyChanged += (_, e) =>
        {
            // IsPlaying: also a pause while the song loads, which ends the load the others were told of.
            if (e.PropertyName is nameof(PlayerController.Current) or nameof(PlayerController.State) or nameof(PlayerController.IsPlaying)
                or nameof(PlayerController.Volume) or nameof(PlayerController.Shuffle) or nameof(PlayerController.RepeatMode)
                or nameof(PlayerController.Queue) or nameof(PlayerController.HeardRate)) SchedulePublish();
            else if (e.PropertyName == nameof(PlayerController.CurrentTime) && Jumped()) SchedulePublish();
            if (_player.IsPlaying != _wasPlaying)
            {
                _wasPlaying = _player.IsPlaying;
                if (_wasPlaying) StartedPlaying();
                else _startedUnconnected = null;
            }
            // Played here: this PC is the one its own buttons mean again.
            if (_player.IsPlaying) _held = null;
        };
        Changed += FollowSession;
        // A playlist, a play or a transition changed here: sent a moment later (changes in a row go together).
        _mixes.LocalChanged += ScheduleLibraryPush;
        _playLog.LocalChanged += ScheduleLibraryPush;
        _transitions.LocalChanged += ScheduleLibraryPush;
        _shared.LocalChanged += ScheduleLibraryPush;
        if (string.IsNullOrEmpty(_settings.Values.HubInstallId))
        {
            _settings.Values.HubInstallId = HubSignIn.NewInstallId();
            _settings.SaveQuietly();
        }
        WatchNetwork();
        _credentials = Load();
        if (IsSignedIn) Connect(_credentials!);
        else if (_settings.Values.HubHost) _ = StartHostAsync();
        else if (IsPairedWithOwnHub)
        {
            _ = FindOwnHubAsync();
            _ownHubTimer.Start();
        }
        else if (_credentials is not null) Connect(_credentials);
    }

    /// <summary>This app's own hub is off here, but the hub server may run it from the same folder: connects when it
    /// answers at the address this PC is paired with.</summary>
    private async Task FindOwnHubAsync()
    {
        bool Wanted() => !_settings.Values.HubHost && _client is null && _host is null && IsPairedWithOwnHub;
        if (_findingOwnHub || !Wanted() || _credentials is not { } credentials) return;
        _findingOwnHub = true;
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var info = await HubPairing.GetInfoAsync(credentials.HubUrl, credentials.Fingerprint, limit.Token);
            if (info.Id != credentials.HubId || !Wanted() || !ReferenceEquals(_credentials, credentials)) return;
            Log.Info("hub: the hub of this PC runs outside this app");
            Connect(credentials);
            RaiseChanged();
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or HubException or JsonException or NotSupportedException)
        {
            // Off: nobody answers.
        }
        finally
        {
            _findingOwnHub = false;
        }
    }

    /// <summary>The id of the hub this app runs, from its folder; null when it never ran here.</summary>
    private string? OwnHubId
    {
        get
        {
            if (_ownHubId is not null) return _ownHubId;
            try
            {
                var file = Path.Combine(_hostDirectory, "hub.json");
                if (!File.Exists(file)) return null;
                using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
                foreach (var property in doc.RootElement.EnumerateObject())
                    if (property.Name.Equals("hubId", StringComparison.OrdinalIgnoreCase)) return _ownHubId = property.Value.GetString();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                Log.Info($"hub: couldn't read the id of the hub on this PC ({e.GetType().Name})");
                _ownHubId = "";
            }
            return _ownHubId;
        }
    }

    /// <summary>Pairs with a hub (an address and code, or a <c>songless://pair</c> link) and connects, once the user
    /// confirmed it in Settings › Devices. <paramref name="shareLibrary"/> is their answer to sharing the Songless
    /// playlists and plays with this hub. Throws <see cref="HubException"/> or a network error with a message to show.</summary>
    public async Task PairAsync(Uri hubUrl, string code, string? fingerprint, bool shareLibrary)
    {
        var credentials = await HubPairing.PairAsync(hubUrl, code, ThisDevice(_settings), fingerprint);
        Log.Info($"hub: paired with {credentials.HubName} as {credentials.DeviceId}, library {(shareLibrary ? "shared" : "not shared")}");
        _settings.Values.HubShareLibrary[credentials.HubId] = shareLibrary;
        _settings.Save();
        await UseAsync(credentials);
    }

    /// <summary>Forgets the hub. With <paramref name="removeFromHub"/> this PC is taken off the hub first (as on the iPhone and
    /// Android), else the hub keeps it until it's removed there.</summary>
    public async Task ForgetAsync(bool removeFromHub = false)
    {
        _changingHub++;
        try
        {
            if (removeFromHub && _credentials is { } credentials)
            {
                if (_host?.RemoveDevice(credentials.DeviceId) == true) Log.Info("hub: removed this PC from its own hub");
                else if (_client is { State: HubConnectionState.Connected } client)
                {
                    try
                    {
                        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                        await client.RemoveDeviceAsync(credentials.DeviceId, limit.Token);
                        Log.Info("hub: removed this PC from the hub");
                    }
                    catch (Exception e) when (e is HubException or OperationCanceledException)
                    {
                        Log.Info($"hub: couldn't remove this PC from the hub: {e.Message}");
                    }
                }
            }
            await DisconnectAsync();
            _credentials = null;
            _secrets.Write(_secretName, null);
            Log.Info("hub: forgot the pairing");
            RaiseChanged();
        }
        finally
        {
            _changingHub--;
            _revokedMeanwhile = null;
        }
    }

    private async Task UseAsync(HubCredentials credentials)
    {
        await DisconnectAsync();
        _credentials = credentials;
        Keep(credentials);
        Connect(credentials);
        RaiseChanged();
    }

    private bool Keep(HubCredentials credentials) => _secrets.Write(_secretName, JsonSerializer.SerializeToUtf8Bytes(credentials));

    private HubCredentials? Load()
    {
        try
        {
            return _secrets.Read(_secretName) is { } bytes ? JsonSerializer.Deserialize<HubCredentials>(bytes) : null;
        }
        catch (Exception e)
        {
            Log.Error("hub: couldn't read the saved pairing", e);
            return null;
        }
    }

    private void Connect(HubCredentials credentials)
    {
        var client = new HubClient(credentials, new HubClientOptions
        {
            Device = ThisDevice(_settings),
            CommandHandler = HandleCommandAsync,
            SongHandler = GiveSongAsync,
            // The hub's address changed: it is looked for by its id. Not for this PC's own hub, which is at loopback.
            Locate = credentials.HubUrl.IsLoopback || _demo ? null
                : (wanted, stop) => HubDiscovery.FindAsync(wanted, TimeSpan.FromSeconds(3), stop),
        });
        client.AddressChanged += changed => _ui.TryEnqueue(() =>
        {
            if (!ReferenceEquals(_client, client)) return;
            _credentials = changed;
            Keep(changed);
            RaiseChanged();
        });
        var sync = _sync = new();
        client.ConnectionStateChanged += state =>
        {
            Log.Info($"hub: {state.ToString().ToLowerInvariant()}");
            // What came in the meantime is fetched first.
            if (state != HubConnectionState.Connected) sync.CaughtUp = false;
            RaiseChanged();
        };
        // mixes.json that couldn't be opened at all is left alone this run, and so are the playlists on the hub. One that
        // was damaged (set aside, the .bak or nothing read instead) fetches everything from the hub again, once, so the
        // hub fills in what this PC lost.
        LibrarySync? library = null;
        if (_mixes.Problem is { SavesBlocked: true }) Log.Info("hub: playlists aren't shared: mixes.json couldn't be read");
        else
        {
            var startOver = !_libraryStartedOver && (_mixes.Problem is not null || _playLog.Problem is not null);
            _libraryStartedOver |= startOver;
            if (startOver) Log.Info("hub: fetching the whole library again: mixes.json or play-log.json was damaged");
            library = new LibrarySync(_mixes, _playLog, Path.Combine(AppServices.DataDirectory, _demo ? "hub-library-demo" : "hub-library", LibrarySync.StateFileName(credentials.HubId)), startOver,
                _transitions, _settings.Values.Flow, credentials.DeviceId, _shared, credentials.HubId);
        }
        _library = library;
        _tooLargeToShare = [];
        _cameThroughInternet = false;
        client.Welcomed += welcome =>
        {
            _cameThroughInternet = welcome.Internet == true;
            _lastPublished = "";
            _ui.TryEnqueue(async () => await PublishAsync());
            _ui.TryEnqueue(TakeOver);
            _ui.TryEnqueue(async () => await CatchUpAsync(client, library));
            _ui.TryEnqueue(() => DownloadCenter.Shared.DevicesChanged());
            RaiseChanged();
        };
        // In the order the hub sent them: the dispatcher queue keeps it.
        client.LibraryChanged += change => _ui.TryEnqueue(() => LibraryChanged(client, library, change));
        client.DeviceUpdated += _ => RaiseChanged();
        client.DeviceRemoved += _ => RaiseChanged();
        client.PlaybackChanged += (_, _) => RaiseChanged();
        client.ActiveDeviceChanged += _ => RaiseChanged();
        client.Revoked += reason => _ui.TryEnqueue(async () =>
        {
            Log.Info($"hub: this PC was removed from the hub ({reason})");
            await RevokedAsync(client);
        });
        client.Diagnostic += message => Log.Info($"hub: {message}");
        _client = client;
        ClientChanged?.Invoke(client);
        client.Start();
    }

    private async Task DisconnectAsync()
    {
        if (_client is { } client)
        {
            _client = null;
            ClientChanged?.Invoke(null);
            _library?.Close();
            _library = null;
            _libraryTimer.Stop();
            try { await client.DisposeAsync(); } catch (Exception e) { Log.Error("hub: disconnect", e); }
        }
    }

    public async Task StopAsync()
    {
        _hostRetryTimer.Stop();
        _ownHubTimer.Stop();
        await DisconnectAsync();
        if (_host is { } host)
        {
            _host = null;
            await host.DisposeAsync();
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // Hosting

    /// <summary>Starts the hub in this app (the first start makes Windows ask about the firewall) and pairs this PC with
    /// it. Turning it off stops the hub and the connection to it; this PC stays paired with it for the next start.</summary>
    public async Task SetHostingAsync(bool on)
    {
        if (on && (IsSignedIn || _changingHub > 0))
        {
            RaiseChanged();
            return;
        }
        _settings.Values.HubHost = on;
        _settings.Save();
        _hostRetryTimer.Stop();
        _hostFailures = 0;
        HostError = null;
        if (on) _ownHubTimer.Stop();
        else _ownHubTimer.Start();
        if (on) await StartHostAsync();
        else
        {
            // Otherwise the connection would keep looking for a hub that isn't there.
            if (IsPairedWithOwnHub) await DisconnectAsync();
            await StopHostAsync();
            RaiseChanged();
        }
    }

    private async Task StopHostAsync()
    {
        if (_host is not { } host) return;
        _host = null;
        await host.DisposeAsync();
        Log.Info("hub: stopped hosting");
    }

    /// <summary>The hub belongs in this app: it was turned on, and this PC isn't signed in to a server.</summary>
    private bool MayHost => _settings.Values.HubHost && !IsSignedIn;

    /// <summary>Try Again after <see cref="HostError"/>.</summary>
    public Task RetryHostAsync()
    {
        _hostRetryTimer.Stop();
        _hostFailures = 0;
        return StartHostAsync();
    }

    private async Task StartHostAsync()
    {
        if (_host is not null || IsStartingHost || !MayHost) return;
        IsStartingHost = true;
        RaiseChanged();
        try
        {
            var port = _settings.Values.HubPort is > 0 and < 65536 ? _settings.Values.HubPort : H.HubProtocol.DefaultPort;
            var started = await Task.Run(() => SonglessHub.StartAsync(new HubOptions
            {
                DataDirectory = _hostDirectory,
                Port = port,
                Tls = HubTlsMode.SelfSigned,
                Name = $"Songless Hub ({(string.IsNullOrWhiteSpace(NameOverride) ? Environment.MachineName : NameOverride!.Trim())})",
                PairingCodeWhenEmpty = false,
                // Demo and test runs stay on this machine: loopback only and no mDNS, so Windows asks nothing.
                BindAddress = _demo ? "127.0.0.1" : "*",
                Mdns = !_demo,
            }, new LogBridge()));
            // Turned off, or signed in to a server, while it started.
            if (!MayHost)
            {
                await started.DisposeAsync();
                return;
            }
            _host = started;
            // Another network: the address shown and the pairing link follow.
            _host.PublicUrlChanged += _ => RaiseChanged();
            _ownHubId = _host.Info.Id;
            _hostFailures = 0;
            HostError = null;
            Log.Info($"hub: hosting {_host.Info.Name} on port {_host.Port}, pairing links point to {_host.PublicUrl?.ToString() ?? "(loopback only)"}");
            // This PC joins its own hub (over loopback), unless it's already paired with it.
            if (_credentials is { } c && c.HubId == _host.Info.Id && _host.Devices.Any(d => d.Id == c.DeviceId))
            {
                if (_client is null) Connect(c);
            }
            else
            {
                var code = _host.CreatePairingCode(ThisDevice(_settings).Name);
                var credentials = await HubPairing.PairAsync(_host.LocalUrl, code.Code, ThisDevice(_settings), _host.Fingerprint);
                if (!MayHost) return;
                Log.Info($"hub: this PC joined its own hub as {credentials.DeviceId}");
                // The hub runs in this app: the user's own, so it shares unless they turned that off for it before.
                if (_settings.Values.HubShareLibrary.TryAdd(credentials.HubId, true)) _settings.Save();
                await UseAsync(credentials);
            }
        }
        catch (Exception e) when (!MayHost)
        {
            Log.Info($"hub: turned off while it started ({e.GetType().Name})");
        }
        catch (Exception e)
        {
            HostError = e is HubDataException damaged
                ? Strings.F("The hub's file {0} is damaged, so the hub doesn't start. Put back a copy from a backup, or move the file away to start a new hub; every device then pairs again.", damaged.FilePath)
                // An IOException too, but not about the port.
                : e is HubFolderInUseException
                ? Strings.T("Another hub is using this hub's folder. Stop that hub, then try again.")
                : e is IOException or System.Net.Sockets.SocketException || e.InnerException is System.Net.Sockets.SocketException
                ? Strings.F("Port {0} is in use by another program.", _settings.Values.HubPort)
                : e.Message;
            Log.Error("hub: couldn't start the hub", e);
            if (_host is { } failed)
            {
                _host = null;
                await failed.DisposeAsync();
            }
            if (HubHostRetry.DelayAfter(++_hostFailures) is { } delay && _settings.Values.HubHost)
            {
                Log.Info($"hub: trying again in {delay.TotalSeconds:0} s");
                _hostRetryTimer.Interval = delay;
                _hostRetryTimer.Start();
            }
        }
        finally
        {
            IsStartingHost = false;
            RaiseChanged();
        }
    }

    /// <summary>A one-time code (and its link) for a new device, from the hub this app runs or the server. Null: neither is there.</summary>
    public async Task<H.PairingCodeData?> CreatePairingCodeAsync()
    {
        // A server makes it itself, with the address the new device needs.
        if (_host is not { } host) return CanManageDevices && _client is { } client ? await client.CreatePairingCodeAsync() : null;
        var code = host.CreatePairingCode(ThisDevice(_settings).Name);
        var url = host.PublicUrl ?? host.LocalUrl;
        return code with { Uri = code.Uri ?? new H.PairingUri(url, code.Code, host.Fingerprint, host.Info.Name).ToString(), HubUrl = code.HubUrl ?? url.ToString() };
    }

    public void RemoveDevice(string deviceId)
    {
        if (_host?.RemoveDevice(deviceId) == true) RaiseChanged();
        else if (_client is { } client) _ = Try(() => client.RemoveDeviceAsync(deviceId), "remove device");
    }

    /// <summary>Hub log lines into the app log (the hub logs no tokens).</summary>
    internal sealed class LogBridge : ILoggerFactory, ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Logger(categoryName.StartsWith("Songless", StringComparison.Ordinal));
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }

        /// <summary>The hub's own lines from Information up; Kestrel's and ASP.NET's only from Warning up.</summary>
        private sealed class Logger(bool hub) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => logLevel >= (hub ? LogLevel.Information : LogLevel.Warning);
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel)) return;
                var message = $"hub host: {formatter(state, exception)}";
                if (logLevel >= LogLevel.Error) Services.Log.Error(message, exception);
                else Services.Log.Info(message);
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // This PC's playback, published

    private double _lastPosition;
    private DateTime _lastPositionAt = DateTime.UtcNow;

    private bool Jumped()
    {
        var now = DateTime.UtcNow;
        var expected = _lastPosition + (_player.IsPlaying ? (now - _lastPositionAt).TotalSeconds * _player.HeardRate : 0);
        var jumped = Math.Abs(_player.CurrentTime - expected) > 2.5;
        _lastPosition = _player.CurrentTime;
        _lastPositionAt = now;
        return jumped;
    }

    private bool _wasPlaying;
    /// <summary>Playback started here while the hub wasn't connected: whoever played then pauses once it is. Not for a
    /// connection that only comes back much later.</summary>
    private DateTime? _startedUnconnected;

    /// <summary>Playback started here: only one device plays, so another one that plays is paused (as the iPhone and Android
    /// do). Not when a command or a transfer started it, where the hub pauses the source itself, and not in sync.</summary>
    private void StartedPlaying()
    {
        if (_runningCommands > 0 || App.Services?.Sync?.IsActive == true || _credentials is null) return;
        if (_client is not { State: HubConnectionState.Connected } client)
        {
            _startedUnconnected = DateTime.UtcNow;
            return;
        }
        _startedUnconnected = null;
        if (PlayingElsewhere() is not { } other) return;
        Log.Info("hub: playing here, so the other device pauses");
        _remotePlaying.Pause(other);
        Moves++;
        _ = PauseQuietlyAsync(client, other);
    }

    /// <summary>Connected again: what started here shortly before counts now.</summary>
    private void TakeOver()
    {
        if (_startedUnconnected is not { } started) return;
        _startedUnconnected = null;
        if (DateTime.UtcNow - started < TimeSpan.FromMinutes(1) && _player.IsPlaying) StartedPlaying();
    }

    /// <summary>Music that starts here would pause another device (not in sync, <see cref="StartedPlaying"/>).</summary>
    public bool PlaysElsewhere => App.Services?.Sync?.IsActive != true && PlayingElsewhere() is not null;

    /// <summary>The other device that plays: the active one, the one controlled last, else any.</summary>
    private string? PlayingElsewhere()
    {
        // One that loads its next song plays too.
        bool There(string? id) => id is not null && id != DeviceId && Devices.FirstOrDefault(d => d.Id == id) is { Online: true } && StateOf(id) is { Track: not null } state && Plays(id, state);
        if (There(ActiveDeviceId)) return ActiveDeviceId;
        if (There(_held)) return _held;
        return OtherDevices.Select(d => d.Id).FirstOrDefault(There);
    }

    private static async Task PauseQuietlyAsync(HubClient client, string device)
    {
        try { await client.PauseAsync(device); }
        catch (Exception e) when (e is HubException or OperationCanceledException) { Log.Info($"hub: pausing the other device failed: {e.Message}"); }
    }

    private void SchedulePublish()
    {
        if (_client is null) return;
        _publishTimer.Stop();
        _publishTimer.Start();
    }

    /// <summary>Sends what this PC plays now (also before a transfer from here, so the hub has the live position).</summary>
    public async Task PublishAsync()
    {
        if (_client is not { } client) return;
        if (_queueIsBack) _session.Seen(client.ServerNow);
        // Also while the hub is away: the client keeps it and sends it when it's back. Else it would send what played
        // before the break, and a PC paused meanwhile would count as the one that plays.
        var state = LocalState();
        var key = state is null ? "" : $"{state.Track?.Provider}:{state.Track?.Id}|{state.IsPlaying}|{state.Loading}|{state.PositionMs / 1000}|{state.Volume:0.00}|{state.Repeat}|{state.Shuffle}|{state.Queue?.Total}|{state.Queue?.Index}{DetailsKey(state)}";
        if (key == _lastPublished && state is not null && !state.IsPlaying) return;
        _lastPublished = key;
        try
        {
            if (state is null) await client.ClearStateAsync();
            else await client.PublishStateAsync(state);
        }
        catch (Exception e)
        {
            // The others still have the old one: what comes next goes out even if it is the same.
            if (_lastPublished == key) _lastPublished = "";
            Log.Info($"hub: publish failed: {e.Message}");
        }
    }

    private H.PlaybackState? LocalState()
    {
        if (_player.Current is not { } current) return null;
        var queue = _player.Queue;
        var index = _player.CurrentIndex ?? 0;
        // Paused, more of it: the queue may go on elsewhere.
        var (start, count) = _player.IsPlaying ? H.QueuePlaces.Window(queue.Count, index, before: 5, after: 100) : H.QueuePlaces.Window(queue.Count, index, before: 20, after: 250);
        var window = queue.Skip(start).Take(count).Select(HubTracks.ToHub).ToList();
        return new H.PlaybackState
        {
            Track = HubTracks.ToHub(current),
            PositionMs = (long)(_player.CurrentTime * 1000),
            // Not while it still loads, as on the iPhone and Android: it says it loads instead (RemotePlaying), and the hub takes
            // a transfer here as done only once it sounds.
            IsPlaying = _player.Sounds,
            Loading = _player.LoadsToPlay,
            // As fast as it is heard: a transition's bend too, or the others' position runs off (audit 2026-12-20, merge).
            Rate = _player.HeardRate == 1 ? null : _player.HeardRate,
            Volume = Math.Round(_player.Volume, 2),
            Shuffle = _player.Shuffle,
            Repeat = _player.RepeatMode switch { RepeatMode.All => "all", RepeatMode.One => "one", _ => "off" },
            Queue = new H.QueueSnapshot { Tracks = window, Index = index - start, Total = queue.Count, Start = start },
            Liked = LikedNow?.Invoke(),
            Offered = OffersPlayback && !_player.IsPlaying ? true : null,
            PlayedAt = _queueIsBack ? _session.PlayedAt : null,
        };
    }

    // ---------------------------------------------------------------------------------------------------------
    // Library: Songless playlists, plays and Flow's transitions, the same on every device (HubLibrarySync.swift). On every welcome from a hub
    // that keeps a library: take what changed elsewhere (library.sync from the revision seen last), then send what
    // changed here. While connected, changes go both ways as they happen. All on the UI thread, like the stores.
    // Only while the user shares the library with this hub (SharesLibrary): nothing goes either way otherwise, so a hub
    // paired by mistake never gets the playlists or deletes them.

    private bool IsCurrent(HubClient client, LibrarySync? library) =>
        library is not null && ReferenceEquals(_client, client) && ReferenceEquals(_library, library);

    private async Task CatchUpAsync(HubClient client, LibrarySync? library)
    {
        if (!IsCurrent(client, library) || !client.HasLibrary || !SharesLibrary) return;
        var sync = _sync;
        if (sync.CatchingUp)
        {
            // A new welcome while the last catch-up still runs (a quick reconnect): once more after it.
            sync.CatchUpAgain = true;
            return;
        }
        sync.CatchingUp = true;
        sync.CaughtUp = false;
        try
        {
            sync.SharedWaits = library!.AdoptShared();
            var since = library.Revision;
            var received = 0;
            var everything = false;
            while (true)
            {
                var page = await client.LibrarySyncAsync(since);
                if (!IsCurrent(client, library)) return;
                if (library.Answered(since, page.Revision, page.Library))
                {
                    Log.Info("hub: library: the hub started over");
                    since = 0;
                    continue;
                }
                library.Apply(page.Records.Select(FromHub));
                received += page.Records.Count;
                since = page.Revision;
                // While everything is fetched once more, what was seen before stays seen.
                if (!everything || !page.More) library.SetRevision(since);
                if (page.More) continue;
                if (!library.NeedsEverything || everything) break;
                everything = true;
                since = 0;
            }
            library.CaughtUp();
            sync.CaughtUp = sync.Due = true;
            if (library.GiveUpOnParts() is > 0 and var missing) Log.Info($"hub: library: {missing} playlist(s) without all of their parts");
            if (received > 0) Log.Info($"hub: library: took {received} change(s) from the other devices");
            await PushLibraryAsync(afterCatchUp: true);
        }
        catch (Exception e)
        {
            Log.Info($"hub: library sync: {e.Message}");
        }
        finally
        {
            sync.CatchingUp = false;
            if (sync.CatchUpAgain)
            {
                sync.CatchUpAgain = false;
                if (IsCurrent(client, library) && client.State == HubConnectionState.Connected) _ = CatchUpAsync(client, library);
            }
        }
        if (sync.SharedWaits && !sync.CatchingUp && IsCurrent(client, library)) await ReadSharedAsync(client, library!);
    }

    /// <summary>Another device changed something.</summary>
    private void LibraryChanged(HubClient client, LibrarySync? library, H.LibraryChangedData change)
    {
        // Not shared: the revision stays, so turning sharing on later catches up from here.
        if (!IsCurrent(client, library) || !SharesLibrary) return;
        library!.Apply(change.Records.Select(FromHub));
        // While catching up the pages before it may still be missing: the catch-up moves the revision on.
        if (_sync.CatchingUp) return;
        if (change.Revision > library.Revision) library.SetRevision(change.Revision);
        if (library.NeedsEverything) _ = CatchUpAsync(client, library);
    }

    private void ScheduleLibraryPush()
    {
        if (_client is not { State: HubConnectionState.Connected, HasLibrary: true } || _library is null || !SharesLibrary) return;
        _libraryTimer.Stop();
        _libraryTimer.Start();
    }

    /// <summary>Sends the playlists changed or deleted here since the hub last had them, the plays it hasn't got and the
    /// transitions changed or reset here.</summary>
    private async Task PushLibraryAsync(bool afterCatchUp)
    {
        if (_client is not { State: HubConnectionState.Connected, HasLibrary: true } client || _library is not { } library || !SharesLibrary) return;
        var sync = _sync;
        if (sync.CatchingUp && !afterCatchUp)
        {
            // The catch-up sends what changed here when it's done; try again later in case this came after that.
            _libraryTimer.Start();
            return;
        }
        if (sync.Pushing)
        {
            sync.PushAgain = true;
            return;
        }
        sync.Pushing = true;
        try
        {
            do
            {
                sync.PushAgain = false;
                await PushOnceAsync(client, library, sync);
            }
            while (sync.PushAgain && IsCurrent(client, library));
        }
        catch (Exception e)
        {
            Log.Info($"hub: library send: {e.Message}");
        }
        finally
        {
            sync.Pushing = false;
        }
    }

    private async Task PushOnceAsync(HubClient client, LibrarySync library, SyncRun sync)
    {
        // Whatever goes wrong with the playlists, the plays and transitions still go.
        var mixes = await PutAsync(client, library, "playlists", () =>
        {
            var pending = library.PendingMixes(out var tooLarge, client.ServerNow / 1000);
            if (tooLarge.Count > 0) Log.Info($"hub: library: {tooLarge.Count} playlist(s) too large to share");
            if (!tooLarge.SequenceEqual(_tooLargeToShare))
            {
                _tooLargeToShare = tooLarge;
                RaiseChanged();
            }
            return pending;
        });
        var plays = await PutAsync(client, library, "plays", library.PendingPlays);
        var transitions = await PutAsync(client, library, "transitions", library.PendingTransitions);
        var shared = sync.SharedWaits ? default : await PutSharedAsync(client, library);
        if (mixes.Sent > 0 || plays.Sent > 0 || transitions.Sent > 0 || shared.Sent > 0)
            Log.Info($"hub: library: sent {mixes.Sent} playlist change(s), {plays.Sent} play(s), {transitions.Sent} transition change(s) and {shared.Sent} other change(s)");
        if (IsCurrent(client, library)) NoteSync(mixes, plays, transitions, shared);
        SendBulkLater(library);
    }

    /// <summary>Sends records in order. One the hub refuses is left out and the rest go on.</summary>
    private async Task<Outcome> PutAsync(HubClient client, LibrarySync library, string what, Func<IReadOnlyList<IReadOnlyList<SharedRecord>>> pending)
    {
        var sent = 0;
        var failed = false;
        if (!IsCurrent(client, library)) return new(sent, true);
        try
        {
            foreach (var batch in pending())
            {
                var result = await PutOnceAsync(client, batch);
                if (!IsCurrent(client, library)) return new(sent, true);
                if (result == PutResult.Taken)
                {
                    library.Sent(batch);
                    sent += batch.Count;
                }
                else if (result == PutResult.Full)
                {
                    failed = true;
                    var gone = await PutRemovalsAsync(client, batch);
                    if (!IsCurrent(client, library)) return new(sent, true);
                    library.Sent(gone);
                    sent += gone.Count;
                }
                else if (batch.Count > 1)
                {
                    // It refuses a message as a whole: the others go on their own.
                    foreach (var record in batch)
                    {
                        var one = await PutOnceAsync(client, [record]);
                        if (!IsCurrent(client, library)) return new(sent, true);
                        failed |= one == PutResult.Full;
                        if (one != PutResult.Taken) continue;
                        library.Sent([record]);
                        sent++;
                    }
                }
            }
        }
        catch (Exception e)
        {
            failed = true;
            Log.Info($"hub: library: sending {what}: {e.Message}");
        }
        return new(sent, failed);
    }

    private static H.LibraryRecord ToHub(SharedRecord record) => new()
    {
        Collection = record.Collection,
        Id = record.Id,
        UpdatedAt = record.UpdatedAt,
        Deleted = record.Deleted,
        Data = record.Data is { } data ? JsonDocument.Parse(SharedRecords.Text(data)).RootElement.Clone() : null,
    };

    private static SharedRecord FromHub(H.LibraryRecord record) => new(record.Collection, record.Id, record.UpdatedAt, record.Deleted,
        record.Data is { ValueKind: JsonValueKind.Object or JsonValueKind.Array } data ? JsonNode.Parse(data.GetRawText()) : null, record.DeviceId);

    // ---------------------------------------------------------------------------------------------------------
    // Commands from other devices

    private async Task<H.CommandResultData> HandleCommandAsync(H.CommandData data, CancellationToken ct)
    {
        var done = new TaskCompletionSource<H.CommandResultData>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_ui.TryEnqueue(async () =>
        {
            // Playback a command starts doesn't pause the others (StartedPlaying): the hub pauses a transfer's source itself.
            _runningCommands++;
            try
            {
                done.TrySetResult(data.Command.Kind switch
                {
                    H.CommandKinds.Like => await LikeAsync(data),
                    H.CommandKinds.PlayTrack => await PlayTrackAsync(data),
                    _ => Run(data),
                });
            }
            catch (Exception e) { done.TrySetResult(Result(data, H.CommandFailureReasons.Failed, e.Message)); }
            finally { _runningCommands--; }
        })) return Result(data, H.CommandFailureReasons.Failed, "The app is closing.");
        var result = await done.Task.WaitAsync(ct);
        Log.Info($"hub: command {data.Command.Kind} from {data.From}: {(result.Ok ? "ok" : result.Reason)}");
        return result;
    }

    private H.CommandResultData Run(H.CommandData data)
    {
        var command = data.Command;
        switch (command.Kind)
        {
            case H.CommandKinds.Play:
                if (_player.Current is null) return Result(data, H.CommandFailureReasons.NothingToPlay, "Nothing is cued on this PC.");
                _player.Resume();
                break;
            case H.CommandKinds.Pause:
                _player.Pause();
                // The end of a move from here, whoever asked for it.
                if (data.Command.TransferId is not null) Transport.MusicMoved();
                break;
            case H.CommandKinds.Next:
                _player.Next();
                break;
            case H.CommandKinds.Previous:
                _player.Previous();
                break;
            case H.CommandKinds.Seek:
                _player.Seek((command.PositionMs ?? 0) / 1000.0);
                break;
            case H.CommandKinds.SetVolume:
                _player.Volume = (float)Math.Clamp(command.Volume ?? 1, 0, 1);
                break;
            default:
                if (RunAnnounced(data) is { } result) return result;
                return Result(data, H.CommandFailureReasons.Unsupported, $"Unknown command {command.Kind}.");
        }
        SchedulePublish();
        return Result(data);
    }

    /// <summary>Starts the song (and the queue around it) another device sent, at its live position. Answers once it plays (or
    /// is ready, paused), so a transfer pauses the other device only when this PC really took over, and a song that can't
    /// play here leaves the other device playing (as on the iPhone and Android).</summary>
    private async Task<H.CommandResultData> PlayTrackAsync(H.CommandData data)
    {
        var command = data.Command;
        var list = command.Queue is { Count: > 0 } queue ? queue : command.Track is { } single ? [single] : [];
        var index = Math.Clamp(command.Queue is { Count: > 0 } ? command.Index ?? 0 : 0, 0, Math.Max(0, list.Count - 1));
        if (list.Count == 0) return Result(data, H.CommandFailureReasons.NothingToPlay, "No song in the command.");
        var wanted = command.Track ?? list[index];
        if (HubTracks.FromHub(wanted) is not { } track || !_canPlay(track))
            return Result(data, H.CommandFailureReasons.ProviderUnavailable,
                $"{ProviderIdExtensions.Parse(wanted.Provider)?.DisplayName() ?? wanted.Provider} can't play on this PC yet.");
        // The queue keeps the songs this PC can play, around the wanted one.
        var entries = new List<QueueEntry>();
        var at = 0;
        for (var i = 0; i < list.Count; i++)
        {
            var t = i == index ? track : HubTracks.FromHub(list[i]);
            if (t is null || !_canPlay(t)) continue;
            if (i == index) at = entries.Count;
            entries.Add(new QueueEntry { Uid = Guid.NewGuid(), Track = t, Origin = list[i].Origin });
        }
        if (command.Queue is not { Count: > 0 }) at = 0;
        double Start() => (_client?.StartPositionMs(command) ?? command.PositionMs ?? 0) / 1000.0;
        // Music moved here keeps the other device's repeat and shuffle, when the hub tells them; the queue comes in the order
        // it played there, so nothing is mixed again. Else a song picked on another device ends Repeat One, as one picked
        // here does, and music moved here keeps this PC's.
        var repeat = command.Repeat switch
        {
            "all" => RepeatMode.All,
            "one" => RepeatMode.One,
            "off" => RepeatMode.Off,
            _ => command.TransferId is null && _player.RepeatMode == RepeatMode.One ? RepeatMode.Off : _player.RepeatMode,
        };
        var play = command.Play != false;
        _loadFailed = false;
        _player.Load(entries, at, Start(), command.Shuffle ?? _player.Shuffle, repeat, autoplay: play);
        SchedulePublish();
        var outcome = await HandoffStart.WaitAsync(_player, entries[at].Uid, play, catchUp: command.PositionAt is not null, Start, () => _loadFailed);
        Log.Info($"hub: the song sent here: {outcome}");
        switch (outcome)
        {
            case HandoffStart.Outcome.OtherPicked:
                return Result(data, H.CommandFailureReasons.Failed, "Another song was picked on this PC.");
            case HandoffStart.Outcome.MovedOn when command.TransferId is null:
                // It couldn't play and the next one took its turn: fine for songs picked on another device.
                break;
            case HandoffStart.Outcome.MovedOn or HandoffStart.Outcome.NoConnection:
                // Moved here, the music plays on over there, so this PC stays quiet.
                _player.Pause();
                _lastPublished = "";
                await PublishAsync();
                return Result(data, H.CommandFailureReasons.PlaybackFailed, "The song can't play on this PC right now.");
            case HandoffStart.Outcome.Failed:
                return Result(data, H.CommandFailureReasons.PlaybackFailed, _player.LastError ?? "The song can't play on this PC right now.");
            case HandoffStart.Outcome.Paused:
                // Paused here meanwhile: it doesn't play, so the other device plays on (as on the iPhone and Android).
                _lastPublished = "";
                await PublishAsync();
                return Result(data, H.CommandFailureReasons.PlaybackFailed, "The song was paused on this PC.");
        }
        _lastPublished = "";
        await PublishAsync();
        return Result(data);
    }

    /// <summary>A song couldn't load since the last <see cref="PlayTrackAsync"/> began (<see cref="PlayerController.OnLoadFailure"/>).</summary>
    private bool _loadFailed;
    /// <summary>Commands from other devices under way.</summary>
    private int _runningCommands;

    private static H.CommandResultData Result(H.CommandData data, string? reason = null, string? message = null) =>
        new() { CommandId = data.CommandId, Ok = reason is null, Reason = reason, Message = message };

    // ---------------------------------------------------------------------------------------------------------
    // Controlling other devices

    public Task<bool> RemoteAsync(string deviceId, string kind, long? positionMs = null, double? volume = null) =>
        RemoteAsync(deviceId, new H.HubCommand { Kind = kind, PositionMs = positionMs, Volume = volume });

    public Task<bool> RemoteAsync(string deviceId, H.HubCommand command)
    {
        if (command.Kind is H.CommandKinds.Pause or H.CommandKinds.PlayTrack or H.CommandKinds.PlayIndex or H.CommandKinds.Next or H.CommandKinds.Previous) Moves++;
        // What it says next is a pause, whatever song it stands at.
        if (command.Kind == H.CommandKinds.Pause) _remotePlaying.Pause(deviceId);
#if DEBUG
        if (_testRemote is { } test)
        {
            Log.Info($"selftest: remote got {command.Kind} {command.PositionMs}{command.Volume:F2}{command.Index}{command.Tracks?.Count}");
            if (test.Device.Model == "slow") return TestSlowAsync(command);
            TestRemote = (test.Device, TestRun(test.State, command));
            return Task.FromResult(true);
        }
#endif
        Hold(deviceId);
        return Try(() => _client!.SendCommandAsync(deviceId, command), command.Kind, Devices.FirstOrDefault(d => d.Id == deviceId)?.Name);
    }

    /// <summary>Moves playback from one device to another at the live position; the first pauses.</summary>
    public async Task<bool> TransferAsync(string from, string to)
    {
        if (App.Services.Sync is { } sync && await sync.InsteadOfTransferAsync(from, to) is { } done) return done;
        if (from == DeviceId)
        {
            _lastPublished = "";
            await PublishAsync();
        }
        if (to != DeviceId) Hold(to);
        return await Try(() => _client!.TransferAsync(from, to), "transfer");
    }

    private async Task<bool> Try(Func<Task> action, string what, string? device = null)
    {
        LastProblem = LastReason = null;
        if (_client is null) return false;
        LastError = null;
        try
        {
            await action();
            RaiseChanged();
            return true;
        }
        catch (Exception e)
        {
            LastError = e is HubException h ? h.Message : e.Message;
            LastProblem = Explain(e, device);
            LastReason = (e as HubException)?.Reason;
            Log.Info($"hub: {what} failed: {LastError}");
            RaiseChanged();
            return false;
        }
    }

    private void RaiseChanged()
    {
        if (_changeQueued) return;
        _changeQueued = true;
        _ui.TryEnqueue(() =>
        {
            _changeQueued = false;
            SeeStates();
            Changed?.Invoke();
        });
    }
}

/// <summary>Songs between the app's model and the hub's wire shape.</summary>
public static class HubTracks
{
    /// <summary>Within the hub's limits (<see cref="H.TrackLimits.Fit"/>): one song with 21 artists or a long value would have
    /// an older hub refuse the whole state.</summary>
    public static H.Track ToHub(Track track) => H.TrackLimits.Fit(new()
    {
        Id = track.ProviderID,
        Provider = track.Provider.RawValue(),
        Title = track.Title,
        Artists = [.. track.Artists.Select(a => new H.ArtistRef { Name = a.Name, Id = a.Id })],
        Album = track.Album is { } album ? new H.AlbumRef { Title = album.Title, Id = album.Id } : null,
        ArtworkUrl = track.Artwork?.WebUrl(544)?.ToString(),
        DurationMs = track.Duration is { } d ? (long)(d * 1000) : null,
        Extra = track.Extra.Count > 0 ? new Dictionary<string, string>(track.Extra) : null,
    });

    /// <summary>An entry of the queue: also what it is there (<see cref="PlaylistRepeat"/>).</summary>
    public static H.Track ToHub(QueueEntry entry) => ToHub(entry.Track) with { Origin = PlayerController.OriginOf(entry) };

    /// <summary>The app's id of a song on the hub (<c>provider:id</c>).</summary>
    public static string Key(H.Track track) => $"{track.Provider}:{track.Id}";

    public static string Key(Track track) => $"{track.Provider.RawValue()}:{track.ProviderID}";

    /// <summary>The song that was asked for: a device that plays a copy from another service says which one it stands for.</summary>
    public static string Original(H.Track track) => track.Extra?.GetValueOrDefault("substituteFor") ?? Key(track);

    public static Track? FromHub(H.Track track)
    {
        if (ProviderIdExtensions.Parse(track.Provider) is not { } provider || string.IsNullOrEmpty(track.Id)) return null;
        // A song from the listener's files has its cover here, when this PC has the file.
        return OwnCover.Received(new Track
        {
            ProviderID = track.Id,
            Provider = provider,
            Title = track.Title,
            Artists = [.. track.Artists.Select(a => new ArtistRef(a.Id, a.Name))],
            Album = track.Album is { } album ? new AlbumRef(album.Id, album.Title) : null,
            Duration = track.DurationMs / 1000.0,
            Artwork = Uri.TryCreate(track.ArtworkUrl, UriKind.Absolute, out var art) ? Artwork.FromUrl(art) : null,
            Extra = track.Extra ?? [],
        });
    }
}
