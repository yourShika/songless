using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Microsoft.UI.Dispatching;

namespace OpenMusic.App.Services;

/// <summary>
/// Shows what Songless plays on the listener's Discord profile through Overtone (its agent runs on this PC and keeps
/// the Discord Rich Presence). Songless talks to the agent like Overtone's browser extension does: a WebSocket on
/// 127.0.0.1:8787 (the port is a setting), <c>{type, payload, v: 1}</c> messages: <c>hello</c> once, then <c>state</c>
/// with a playback snapshot whenever something changes and every 5 s while playing, and <c>clear</c> when nothing
/// plays. The agent answers with <c>status</c>; one that lists <c>songless</c> among its <c>sources</c> (Overtone's
/// songless-source branch) gets <c>source: "songless"</c>, an older one <c>"ytmusic"</c>, which it already shows as
/// music.
/// <para>On by default "when the agent answers": with the setting unset it connects quietly and simply stays idle when
/// no agent is there. Nothing leaves this computer: the socket is loopback only. Off in demo runs unless
/// <c>--overtone</c>.</para>
/// </summary>
public sealed class OvertoneClient
{
    private const int ProtocolVersion = 1;
    private readonly INowPlayingSource _source;
    private readonly AppSettings _settings;
    private readonly DispatcherQueue _dispatcher;
    private readonly bool _allowed;
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private ClientWebSocket? _socket;
    private CancellationTokenSource? _run;
    private DispatcherQueueTimer? _heartbeat;
    private bool _supportsSongless;
    private string? _agentVersion;
    private string? _lastSentKey;
    private bool _cleared = true;

    public OvertoneClient(INowPlayingSource source, AppSettings settings, DispatcherQueue dispatcher, bool allowed)
    {
        _source = source;
        _settings = settings;
        _dispatcher = dispatcher;
        _allowed = allowed;
        _source.Changed += () => _dispatcher.TryEnqueue(() => _ = SendStateAsync(force: false));
        // Clean Up Song Titles: the status shows the song's other title at once.
        OpenMusic.Core.Support.TitleNoise.EnabledChanged += () => _dispatcher.TryEnqueue(() => _ = SendStateAsync(force: true));
    }

    /// <summary>Discord Status via Overtone: the setting, on unless turned off or the status goes to Discord directly
    /// (<see cref="DiscordPresence"/>).</summary>
    public bool Enabled
    {
        get => _allowed && (_settings.Values.Overtone ?? true) && !_settings.Values.Discord;
        set
        {
            _settings.Values.Overtone = value;
            _settings.Save();
            if (value) Start();
            else _ = StopAsync();
            StatusChanged?.Invoke();
        }
    }

    public bool IsConnected => _socket?.State == WebSocketState.Open;

    /// <summary>Private Session: no status while it's on (Discord's shows nothing, as when nothing plays).</summary>
    public Func<bool>? IsPrivate { get; set; }

    /// <summary>The Private Session started or ended: clear the status now, or show the song again.</summary>
    public void PrivacyChanged() => _ = SendStateAsync(force: true);

    public event Action? StatusChanged;

    public string StatusText =>
        !_allowed ? Strings.T("Off in demo runs.")
        : !Enabled ? Strings.T("Off")
        : IsConnected ? Strings.F("Connected to Overtone {0}. Your Discord status shows what Songless plays.", _agentVersion ?? "")
        : Strings.F("Waiting for Overtone on this PC (port {0}). Start Overtone to show Songless on Discord.", Port);

    private int Port => _settings.Values.OvertonePort is > 0 and < 65536 ? _settings.Values.OvertonePort : 8787;

    public void Start()
    {
        if (!Enabled || _run is not null) return;
        _run = new CancellationTokenSource();
        _ = RunAsync(_run.Token);
        if (_heartbeat is null)
        {
            _heartbeat = _dispatcher.CreateTimer();
            _heartbeat.Interval = TimeSpan.FromSeconds(5);
            _heartbeat.IsRepeating = true;
            _heartbeat.Tick += (_, _) =>
            {
                // While playing the agent wants a fresh position now and then (as the extension sends every few seconds).
                if (_source.Current is { IsPlaying: true }) _ = SendStateAsync(force: true);
            };
        }
        _heartbeat.Start();
    }

    public async Task StopAsync()
    {
        _heartbeat?.Stop();
        var run = _run;
        _run = null;
        var socket = _socket;
        if (socket?.State == WebSocketState.Open)
        {
            try
            {
                await SendAsync(socket, "clear", new JsonObject { ["reason"] = "songless-off" });
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "off", CancellationToken.None);
            }
            catch (Exception)
            {
                // Going away anyway.
            }
        }
        run?.Cancel();
        StatusChanged?.Invoke();
    }

    /// <summary>Connects, says hello, reads the agent's answers; reconnects after 5 s, then up to every 30 s.</summary>
    private async Task RunAsync(CancellationToken ct)
    {
        var delay = TimeSpan.FromSeconds(5);
        var loggedWaiting = false;
        while (!ct.IsCancellationRequested)
        {
            var socket = new ClientWebSocket();
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
            try
            {
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(3));
                    await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{Port}/"), timeout.Token);
                }
                _socket = socket;
                _lastSentKey = null;
                _cleared = true;
                delay = TimeSpan.FromSeconds(5);
                loggedWaiting = false;
                Log.Info($"overtone: connected on port {Port}");
                await SendAsync(socket, "hello", new JsonObject
                {
                    ["client"] = "songless",
                    ["version"] = ProductInfo.Version,
                    ["features"] = new JsonArray("state", "clear"),
                });
                _dispatcher.TryEnqueue(() =>
                {
                    StatusChanged?.Invoke();
                    _ = SendStateAsync(force: true);
                });
                await ReceiveAsync(socket, ct);
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException or System.Net.Http.HttpRequestException)
            {
                if (!loggedWaiting && !ct.IsCancellationRequested)
                {
                    Log.Info($"overtone: no agent on port {Port} ({e.GetType().Name}); trying again now and then");
                    loggedWaiting = true;
                }
            }
            finally
            {
                if (ReferenceEquals(_socket, socket)) _socket = null;
                socket.Dispose();
                _dispatcher.TryEnqueue(() => StatusChanged?.Invoke());
            }
            if (ct.IsCancellationRequested) break;
            try
            {
                await Task.Delay(delay, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            delay = TimeSpan.FromSeconds(Math.Min(30, delay.TotalSeconds * 2));
        }
    }

    private async Task ReceiveAsync(ClientWebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        var message = new MemoryStream();
        while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            var result = await socket.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close) return;
            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage) continue;
            var text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            message.SetLength(0);
            try
            {
                if (JsonNode.Parse(text) is JsonObject { } json && json["type"]?.GetValue<string>() == "status" && json["payload"] is JsonObject status)
                {
                    var version = status["version"]?.GetValue<string>();
                    var songless = status["sources"] is JsonArray sources && sources.Any(s => s?.GetValue<string>() == "songless");
                    _dispatcher.TryEnqueue(() =>
                    {
                        var changed = songless != _supportsSongless || version != _agentVersion;
                        _agentVersion = version;
                        _supportsSongless = songless;
                        if (changed)
                        {
                            Log.Info($"overtone: agent {version}, {(songless ? "knows Songless" : "older agent: reporting as YouTube Music")}");
                            StatusChanged?.Invoke();
                            _ = SendStateAsync(force: true);
                        }
                    });
                }
            }
            catch (Exception)
            {
                // Something the agent added later: not for us.
            }
        }
    }

    /// <summary>Sends the current snapshot (or clear). Unforced, only when it differs from the last one sent.</summary>
    private async Task SendStateAsync(bool force)
    {
        if (_socket is not { State: WebSocketState.Open } socket) return;
        var now = IsPrivate?.Invoke() == true ? null : _source.Current;
        try
        {
            if (now is null)
            {
                if (_cleared) return;
                _cleared = true;
                _lastSentKey = null;
                await SendAsync(socket, "clear", new JsonObject { ["reason"] = "stopped" });
                return;
            }
            var key = $"{now.Track.Id}|{now.IsPlaying}|{now.IsBuffering}|{now.Repeats}|{now.Rate}|{Math.Round(now.Position)}";
            if (!force && key == _lastSentKey) return;
            _lastSentKey = key;
            _cleared = false;
            await SendAsync(socket, "state", Snapshot(now));
        }
        catch (Exception e) when (e is WebSocketException or ObjectDisposedException or InvalidOperationException)
        {
            // The connection loop notices and reconnects.
        }
    }

    /// <summary>The extension's snapshot shape (see Overtone's agent/src/session.js).</summary>
    internal JsonObject Snapshot(NowPlayingSnapshot now)
    {
        // One of the listener's files is what its match is, for others; without one only its names are said.
        var isOwn = OpenMusic.Core.Library.OwnShare.IsOwnOrFor(now.Track);
        var track = isOwn && App.Services.Own.MatchOf(now.Track.Chosen()) is { } match ? match : now.Track;
        var youtube = track.Provider == ProviderId.YouTubeMusic && track.ProviderID.Length == 11;
        var art = track.Artwork?.WebUrl(544);
        return new JsonObject
        {
            ["source"] = _supportsSongless ? "songless" : "ytmusic",
            ["service"] = track.IsOwn ? "" : track.Provider.RawValue(),
            ["videoId"] = youtube ? track.ProviderID : "",
            ["title"] = track.DisplayTitle,
            ["artist"] = track.ArtistLine,
            ["album"] = track.Album?.Title ?? "",
            ["channel"] = track.Artists.FirstOrDefault()?.Name ?? "",
            ["url"] = WebLinks.OfPlaying(track)?.AbsoluteUri ?? "",
            ["thumbnail"] = art is { Scheme: "http" or "https" } ? art.AbsoluteUri : "",
            ["duration"] = now.Duration ?? 0,
            ["position"] = Math.Max(0, now.Position),
            ["playbackRate"] = now.Rate,
            ["paused"] = !now.IsPlaying && !now.IsBuffering,
            ["live"] = false,
            ["buffering"] = now.IsBuffering,
            ["loop"] = now.Repeats,
            ["idle"] = false,
        };
    }

    private async Task SendAsync(ClientWebSocket socket, string type, JsonObject payload)
    {
        var json = new JsonObject { ["type"] = type, ["payload"] = payload, ["v"] = ProtocolVersion }.ToJsonString();
        await _sendGate.WaitAsync();
        try
        {
            await socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
        }
        finally
        {
            _sendGate.Release();
        }
    }
}
