using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using OpenMusic.Core;
using Songless.Hub;
using Songless.Hub.Client;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Services;

/// <summary>
/// This PC on the Songless Hub: the pairing (saved with DPAPI), the connection, what this PC plays published to the
/// other devices, their commands run on this PC's player, and commands and transfers sent to them. Optionally hosts the
/// hub itself (Settings › Devices › Run the hub on this PC) and pairs this PC with it.
/// <para>Everything public is used on the UI thread; <see cref="Changed"/> is raised there.</para>
/// </summary>
public sealed class HubService
{
    private readonly AppSettings _settings;
    private readonly PlayerController _player;
    private readonly Func<ProviderId, bool> _canPlay;
    private readonly DispatcherQueue _ui;
    private readonly DpapiSecretStore _secrets;
    private readonly string _secretName;
    private readonly string _hostDirectory;
    private readonly bool _demo;
    private readonly DispatcherQueueTimer _publishTimer;
    private HubClient? _client;
    private HubCredentials? _credentials;
    private SonglessHub? _host;
    private bool _changeQueued;
    private string _lastPublished = "";

    public HubService(AppSettings settings, PlayerController player, Func<ProviderId, bool> canPlay, DispatcherQueue ui, DpapiSecretStore secrets, bool demo, bool allowed)
    {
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
    }

    /// <summary>Off in demo runs unless <c>--hub</c>.</summary>
    public bool IsAllowed { get; }

    public event Action? Changed;

    public HubCredentials? Credentials => _credentials;
    public bool IsPaired => _credentials is not null;
    public HubConnectionState State => _client?.State ?? HubConnectionState.Stopped;
    public bool IsConnected => State == HubConnectionState.Connected;
    public string? DeviceId => _credentials?.DeviceId;
    public string HubName => _client?.Hub?.Name ?? _credentials?.HubName ?? "";
    public SonglessHub? Host => _host;
    public string? HostError { get; private set; }
    public bool IsStartingHost { get; private set; }
    /// <summary>Why the last command or transfer failed, for the Devices list.</summary>
    public string? LastError { get; private set; }

    public IReadOnlyList<H.DeviceView> Devices => _client?.Devices ?? [];
    public IReadOnlyList<H.DeviceView> OtherDevices => [.. Devices.Where(d => d.Id != DeviceId)];
    public string? ActiveDeviceId => _client?.ActiveDeviceId;

    public H.DeviceView? Me => Devices.FirstOrDefault(d => d.Id == DeviceId);

    public H.PlaybackState? StateOf(string deviceId) =>
        _client is { } c && c.States.TryGetValue(deviceId, out var s) ? s : null;

    /// <summary>Another device is the active one and has a song: the bottom bar controls it.</summary>
    public H.DeviceView? ActiveRemote =>
        ActiveDeviceId is { } id && id != DeviceId && Devices.FirstOrDefault(d => d.Id == id) is { Online: true } d && StateOf(id)?.Track is not null ? d : null;

    public double LivePosition(H.PlaybackState state) => (_client?.LivePositionMs(state) ?? state.PositionMs) / 1000.0;

    public string StatusText => !IsAllowed ? Strings.T("Off in demo runs.")
        : _credentials is null ? Strings.T("Not paired with a hub.")
        : State switch
        {
            HubConnectionState.Connected => Strings.F("Connected to {0}.", HubName),
            HubConnectionState.Stopped when _client?.StopReason is { } why => Strings.F("Disconnected: {0}", why),
            _ => Strings.F("Connecting to {0}…", HubName),
        };

    public static H.DeviceInfo ThisDevice(AppSettings settings) => new()
    {
        Name = string.IsNullOrWhiteSpace(settings.Values.DeviceName) ? Environment.MachineName : settings.Values.DeviceName!,
        Kind = H.DeviceKinds.Pc,
        Model = "Windows",
        AppVersion = typeof(HubService).Assembly.GetName().Version?.ToString(3),
    };

    // ---------------------------------------------------------------------------------------------------------
    // Start, pairing

    public void Start()
    {
        if (!IsAllowed) return;
        _player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerController.Current) or nameof(PlayerController.State) or nameof(PlayerController.Volume)
                or nameof(PlayerController.Shuffle) or nameof(PlayerController.RepeatMode) or nameof(PlayerController.Queue)) SchedulePublish();
            else if (e.PropertyName == nameof(PlayerController.CurrentTime) && Jumped()) SchedulePublish();
        };
        _credentials = Load();
        if (_settings.Values.HubHost) _ = StartHostAsync();
        else if (_credentials is not null) Connect(_credentials);
    }

    /// <summary>Pairs with a hub (an address and code, or a <c>songless://pair</c> link) and connects. Throws
    /// <see cref="HubException"/> or a network error with a message to show.</summary>
    public async Task PairAsync(Uri hubUrl, string code, string? fingerprint)
    {
        var credentials = await HubPairing.PairAsync(hubUrl, code, ThisDevice(_settings), fingerprint);
        Log.Info($"hub: paired with {credentials.HubName} as {credentials.DeviceId}");
        await UseAsync(credentials);
    }

    /// <summary>Forgets the hub (and stops hosting one). The hub keeps the device until it's removed there.</summary>
    public async Task ForgetAsync()
    {
        await DisconnectAsync();
        _credentials = null;
        _secrets.Write(_secretName, null);
        Log.Info("hub: forgot the pairing");
        RaiseChanged();
    }

    private async Task UseAsync(HubCredentials credentials)
    {
        await DisconnectAsync();
        _credentials = credentials;
        _secrets.Write(_secretName, JsonSerializer.SerializeToUtf8Bytes(credentials));
        Connect(credentials);
        RaiseChanged();
    }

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
        var client = new HubClient(credentials, new HubClientOptions { Device = ThisDevice(_settings), CommandHandler = HandleCommandAsync });
        client.ConnectionStateChanged += state =>
        {
            Log.Info($"hub: {state.ToString().ToLowerInvariant()}");
            RaiseChanged();
        };
        client.Welcomed += _ =>
        {
            _lastPublished = "";
            _ui.TryEnqueue(SchedulePublish);
            RaiseChanged();
        };
        client.DeviceUpdated += _ => RaiseChanged();
        client.DeviceRemoved += _ => RaiseChanged();
        client.PlaybackChanged += (_, _) => RaiseChanged();
        client.ActiveDeviceChanged += _ => RaiseChanged();
        client.Revoked += reason => _ui.TryEnqueue(async () =>
        {
            Log.Info($"hub: this PC was removed from the hub ({reason})");
            await ForgetAsync();
        });
        client.Diagnostic += message => Log.Info($"hub: {message}");
        _client = client;
        client.Start();
    }

    private async Task DisconnectAsync()
    {
        if (_client is { } client)
        {
            _client = null;
            try { await client.DisposeAsync(); } catch (Exception e) { Log.Error("hub: disconnect", e); }
        }
    }

    public async Task StopAsync()
    {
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
    /// it. Turning it off stops the hub; this PC stays paired with it for the next start.</summary>
    public async Task SetHostingAsync(bool on)
    {
        _settings.Values.HubHost = on;
        _settings.Save();
        if (on) await StartHostAsync();
        else
        {
            if (_host is { } host)
            {
                _host = null;
                await host.DisposeAsync();
                Log.Info("hub: stopped hosting");
            }
            RaiseChanged();
        }
    }

    private async Task StartHostAsync()
    {
        if (_host is not null || IsStartingHost) return;
        IsStartingHost = true;
        HostError = null;
        RaiseChanged();
        try
        {
            var port = _settings.Values.HubPort is > 0 and < 65536 ? _settings.Values.HubPort : H.HubProtocol.DefaultPort;
            _host = await Task.Run(() => SonglessHub.StartAsync(new HubOptions
            {
                DataDirectory = _hostDirectory,
                Port = port,
                Tls = HubTlsMode.SelfSigned,
                Name = $"Songless Hub ({Environment.MachineName})",
                PairingCodeWhenEmpty = false,
                // Demo and test runs stay on this machine: loopback only and no mDNS, so Windows asks nothing.
                BindAddress = _demo ? "127.0.0.1" : "*",
                Mdns = !_demo,
            }, new LogBridge()));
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
                Log.Info($"hub: this PC joined its own hub as {credentials.DeviceId}");
                await UseAsync(credentials);
            }
        }
        catch (Exception e)
        {
            HostError = e is IOException or System.Net.Sockets.SocketException || e.InnerException is System.Net.Sockets.SocketException
                ? Strings.F("Port {0} is in use by another program.", _settings.Values.HubPort)
                : e.Message;
            Log.Error("hub: couldn't start the hub", e);
            if (_host is { } failed)
            {
                _host = null;
                await failed.DisposeAsync();
            }
        }
        finally
        {
            IsStartingHost = false;
            RaiseChanged();
        }
    }

    /// <summary>A one-time code (and its link) for a new device, from the hub this app runs.</summary>
    public H.PairingCodeData? CreatePairingCode()
    {
        if (_host is not { } host) return null;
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
    private sealed class LogBridge : ILoggerFactory, ILoggerProvider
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
        var expected = _lastPosition + (_player.IsPlaying ? (now - _lastPositionAt).TotalSeconds : 0);
        var jumped = Math.Abs(_player.CurrentTime - expected) > 2.5;
        _lastPosition = _player.CurrentTime;
        _lastPositionAt = now;
        return jumped;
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
        if (_client is not { State: HubConnectionState.Connected } client) return;
        var state = LocalState();
        var key = state is null ? "" : $"{state.Track?.Provider}:{state.Track?.Id}|{state.IsPlaying}|{state.PositionMs / 1000}|{state.Volume:0.00}|{state.Repeat}|{state.Shuffle}|{state.Queue?.Total}|{state.Queue?.Index}";
        if (key == _lastPublished && state is not null && !state.IsPlaying) return;
        _lastPublished = key;
        try
        {
            if (state is null) await client.ClearStateAsync();
            else await client.PublishStateAsync(state);
        }
        catch (Exception e)
        {
            Log.Info($"hub: publish failed: {e.Message}");
        }
    }

    private H.PlaybackState? LocalState()
    {
        if (_player.Current is not { } current) return null;
        var queue = _player.Queue;
        var index = _player.CurrentIndex ?? 0;
        var start = Math.Max(0, index - 5);
        var window = queue.Skip(start).Take(40).Select(e => HubTracks.ToHub(e.Track)).ToList();
        return new H.PlaybackState
        {
            Track = HubTracks.ToHub(current),
            PositionMs = (long)(_player.CurrentTime * 1000),
            IsPlaying = _player.IsPlaying,
            Volume = Math.Round(_player.Volume, 2),
            Shuffle = _player.Shuffle,
            Repeat = _player.RepeatMode switch { RepeatMode.All => "all", RepeatMode.One => "one", _ => "off" },
            Queue = new H.QueueSnapshot { Tracks = window, Index = index - start, Total = queue.Count },
        };
    }

    // ---------------------------------------------------------------------------------------------------------
    // Commands from other devices

    private async Task<H.CommandResultData> HandleCommandAsync(H.CommandData data, CancellationToken ct)
    {
        var done = new TaskCompletionSource<H.CommandResultData>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_ui.TryEnqueue(() =>
        {
            try { done.TrySetResult(Run(data)); }
            catch (Exception e) { done.TrySetResult(Result(data, H.CommandFailureReasons.Failed, e.Message)); }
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
            case H.CommandKinds.PlayTrack:
                return PlayTrack(data);
            default:
                return Result(data, H.CommandFailureReasons.Unsupported, $"Unknown command {command.Kind}.");
        }
        SchedulePublish();
        return Result(data);
    }

    private H.CommandResultData PlayTrack(H.CommandData data)
    {
        var command = data.Command;
        var list = command.Queue is { Count: > 0 } queue ? queue : command.Track is { } single ? [single] : [];
        var index = Math.Clamp(command.Queue is { Count: > 0 } ? command.Index ?? 0 : 0, 0, Math.Max(0, list.Count - 1));
        if (list.Count == 0) return Result(data, H.CommandFailureReasons.NothingToPlay, "No song in the command.");
        var wanted = command.Track ?? list[index];
        if (HubTracks.FromHub(wanted) is not { } track || !_canPlay(track.Provider))
            return Result(data, H.CommandFailureReasons.ProviderUnavailable,
                $"{ProviderIdExtensions.Parse(wanted.Provider)?.DisplayName() ?? wanted.Provider} can't play on this PC yet.");
        // The queue keeps the songs this PC can play, around the wanted one.
        var entries = new List<QueueEntry>();
        var at = 0;
        for (var i = 0; i < list.Count; i++)
        {
            var t = i == index ? track : HubTracks.FromHub(list[i]);
            if (t is null || !_canPlay(t.Provider)) continue;
            if (i == index) at = entries.Count;
            entries.Add(new QueueEntry { Uid = Guid.NewGuid(), Track = t });
        }
        if (command.Queue is not { Count: > 0 }) at = 0;
        var position = (_client?.StartPositionMs(command) ?? command.PositionMs ?? 0) / 1000.0;
        _player.Load(entries, at, position, _player.Shuffle, _player.RepeatMode, autoplay: command.Play != false);
        SchedulePublish();
        return Result(data);
    }

    private static H.CommandResultData Result(H.CommandData data, string? reason = null, string? message = null) =>
        new() { CommandId = data.CommandId, Ok = reason is null, Reason = reason, Message = message };

    // ---------------------------------------------------------------------------------------------------------
    // Controlling other devices

    public Task<bool> RemoteAsync(string deviceId, string kind, long? positionMs = null, double? volume = null) =>
        Try(() => _client!.SendCommandAsync(deviceId, new H.HubCommand { Kind = kind, PositionMs = positionMs, Volume = volume }), kind);

    /// <summary>Moves playback from one device to another at the live position; the first pauses.</summary>
    public async Task<bool> TransferAsync(string from, string to)
    {
        if (from == DeviceId)
        {
            _lastPublished = "";
            await PublishAsync();
        }
        return await Try(() => _client!.TransferAsync(from, to), "transfer");
    }

    private async Task<bool> Try(Func<Task> action, string what)
    {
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
            Changed?.Invoke();
        });
    }
}

/// <summary>Songs between the app's model and the hub's wire shape.</summary>
public static class HubTracks
{
    public static H.Track ToHub(Track track) => new()
    {
        Id = track.ProviderID,
        Provider = track.Provider.RawValue(),
        Title = track.Title,
        Artists = [.. track.Artists.Select(a => new H.ArtistRef { Name = a.Name, Id = a.Id })],
        Album = track.Album is { } album ? new H.AlbumRef { Title = album.Title, Id = album.Id } : null,
        ArtworkUrl = track.Artwork?.Url(544)?.ToString() is { } url && url.StartsWith("http", StringComparison.Ordinal) ? url : null,
        DurationMs = track.Duration is { } d ? (long)(d * 1000) : null,
        Extra = track.Extra.Count > 0 ? new Dictionary<string, string>(track.Extra) : null,
    };

    public static Track? FromHub(H.Track track)
    {
        if (ProviderIdExtensions.Parse(track.Provider) is not { } provider || string.IsNullOrEmpty(track.Id)) return null;
        return new Track
        {
            ProviderID = track.Id,
            Provider = provider,
            Title = track.Title,
            Artists = [.. track.Artists.Select(a => new ArtistRef(a.Id, a.Name))],
            Album = track.Album is { } album ? new AlbumRef(album.Id, album.Title) : null,
            Duration = track.DurationMs / 1000.0,
            Artwork = Uri.TryCreate(track.ArtworkUrl, UriKind.Absolute, out var art) ? Artwork.FromUrl(art) : null,
            Extra = track.Extra ?? [],
        };
    }
}
