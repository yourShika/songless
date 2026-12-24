using System.Text;
using System.Text.Json;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.Providers.Spotify;

/// <summary>
/// Plays Spotify songs on a Spotify Connect device through <c>/me/player</c> (Swift: <c>ConnectRoute</c> +
/// <c>SpotifyPlaybackEngine</c>): the Spotify app on this PC when it's open, else the active device. Needs Premium.
/// Polls the player every few seconds (faster near the end) and decides from the samples whether our song still plays,
/// ended or was replaced (<see cref="EndOfTrackDetector"/>). At the end Spotify is paused, so its own queue stays silent;
/// after either, Play starts our song again instead of resuming whatever Spotify has.
/// <para>When Connect can't play (no Premium, Spotify closed, or Settings say "from YouTube Music"), loading throws with
/// the reason, and the app's stand-in hook plays the song from YouTube Music instead.</para>
/// </summary>
public sealed class SpotifyConnectEngine : IPlaybackEngine
{
    private readonly SpotifyProvider _provider;
    private readonly Func<bool> _useConnect;
    private readonly Action<string>? _log;
    private readonly SynchronizationContext? _context;
    private CancellationTokenSource? _poll;
    private EndOfTrackDetector? _detector;
    private RemoteSample? _last;
    /// <summary>A seek Spotify hasn't shown yet: it first tells the old place once more.</summary>
    private (double Place, double At)? _sought;
    /// <summary>The seeks sent, one after the other.</summary>
    private Task _seeks = Task.CompletedTask;
    /// <summary>Counts seeks: one still waiting to go out is dropped once a later one was asked for.</summary>
    private int _seek;
    /// <summary>Ends the seeks of a song that was left: one Spotify told us to wait with would move the next song.</summary>
    private CancellationTokenSource _seeksEnd = new();
    /// <summary>Set off when the next look at the player can't wait as long as planned.</summary>
    private TaskCompletionSource _sooner = new();
    /// <summary>For where the song is: the listener moves it while an answer comes in.</summary>
    private readonly Lock _placing = new();
    private double? _duration;
    private float _volume = 1;
    private bool _playing;
    /// <summary>Paused here, or moved while paused: until it plays again nothing in Spotify is our song's end.</summary>
    private bool _rests;
    /// <summary>The song as Spotify knows it, for <see cref="RestartAsync"/>.</summary>
    private string? _uri;
    private double? _trackDuration;
    /// <summary>Spotify has another song than ours (ours ended, or the listener picked one there): Play starts ours where it
    /// was, and Pause, Seek and Volume leave the other one alone.</summary>
    private bool _needsStart;
    private bool _restarting;
    /// <summary>Seconds between two looks at the player, far from the song's end (tests ask more often).</summary>
    internal double PollInterval { get; set; } = 3;
    /// <summary>The time everything here goes by (tests move it themselves).</summary>
    internal TimeProvider Clock { get; set; } = TimeProvider.System;
    /// <summary>While a song loads, whether it is to play once it is there; <see cref="_loadTold"/>: that was said meanwhile,
    /// and Spotify may have taken a pause before the song or after it.</summary>
    private bool _loading, _loadPlays, _loadTold;
    private double _pausedAt = double.NegativeInfinity;
    /// <summary>For so long (s) after a pause of ours Spotify's answers may still be from before it.</summary>
    internal double AnswersLag { get; set; } = 2.5;
    /// <summary>Spotify was asked to stop repeating, for this song.</summary>
    private bool _repeatOff;
    /// <summary>Counts songs loaded and stops, so a slow answer doesn't touch what came after it.</summary>
    private int _generation;
    /// <summary>Stopped, and no song loaded since.</summary>
    private bool _stopped;
    /// <summary>A failed Connect start is remembered for a minute, so a queue of Spotify songs falls back at once.</summary>
    private (DateTime At, string Why)? _recentFailure;

    internal SpotifyConnectEngine(SpotifyProvider provider, Func<bool> useConnect, Action<string>? log)
    {
        _provider = provider;
        _useConnect = useConnect;
        _log = log;
        _context = SynchronizationContext.Current;
    }

    public Action<PlaybackEvent>? OnEvent { get; set; }
    public double CurrentTime => Project(_last);
    public double? Duration => _duration;
    private SpotifyApi Api => _provider.Api;

    private void Emit(PlaybackEvent e)
    {
        if (_context is null || SynchronizationContext.Current == _context) OnEvent?.Invoke(e);
        else _context.Post(_ => OnEvent?.Invoke(e), null);
    }

    private void Log(string text) => _log?.Invoke("spotify: " + text);

    public async Task LoadAsync(Track track, double startAt, bool autoplay, CancellationToken ct)
    {
        StopPolling();
        var generation = ++_generation;
        EndSeeks();
        _stopped = false;
        _loading = false;
        _needsStart = false;
        _repeatOff = false;
        if (!_useConnect()) throw ProviderException.Unplayable("Spotify songs are set to play from YouTube Music.");
        if (!_provider.AuthStatus.IsSignedIn) throw ProviderException.Unplayable("Not signed in to Spotify.");
        if (_recentFailure is { } failure && DateTime.UtcNow - failure.At < TimeSpan.FromMinutes(1)) throw ProviderException.Unplayable(failure.Why);
        var uri = SpotifyMapping.Uri(track);
        _duration = track.Duration;
        // What Spotify does once it started the song.
        var plays = true;
        (_loading, _loadPlays, _loadTold) = (true, autoplay, false);
        try
        {
            var device = await PickDeviceAsync(uri, ct).ConfigureAwait(false);
            await StartAsync(uri, startAt, device, ct).ConfigureAwait(false);
            await SettleAsync().ConfigureAwait(false);
            await SetVolumeAsync(ct).ConfigureAwait(false);
            await SettleAsync().ConfigureAwait(false);
            _recentFailure = null;
        }
        catch (ProviderException e) when (e.Kind is ProviderErrorKind.Unplayable)
        {
            _recentFailure = (DateTime.UtcNow, e.Detail ?? e.Message);
            throw;
        }
        finally
        {
            if (generation == _generation) _loading = false;
        }
        _uri = uri;
        _trackDuration = track.Duration;
        lock (_placing)
        {
            _detector = new EndOfTrackDetector(uri, track.Duration);
            _detector.Moved(startAt, Now());
            _last = new RemoteSample(plays ? RemotePlayerState.Playing : RemotePlayerState.Paused, uri, startAt, track.Duration, Now());
            _sought = null;
        }
        _playing = plays;
        _rests = !plays;
        if (!plays) _pausedAt = Now();
        Emit(new PlaybackEvent.StateChanged(plays ? PlaybackState.Playing : PlaybackState.Paused));
        StartPolling();

        async Task SettleAsync()
        {
            while (generation == _generation && (_loadTold || _loadPlays != plays))
            {
                _loadTold = false;
                plays = _loadPlays;
                try { await Api.SendAsync(HttpMethod.Put, plays ? "me/player/play" : "me/player/pause", ct: ct).ConfigureAwait(false); }
                // It does that already.
                catch (ProviderException e) when (e.StatusCode == 403) { }
            }
        }
    }

    /// <summary>A Connect device as <c>/me/player/devices</c> lists it.</summary>
    public sealed record Device(string Id, string Name, string Type, bool Active);

    /// <summary>Where Songless runs, as Connect lists its Spotify app.</summary>
    /// <param name="IsPhone">A phone or a tablet, told by its kind: the name Spotify gives it isn't always the phone's own.
    /// Songless leaves its volume alone (that would be the phone's own), and its buttons set it.</param>
    public sealed record Place(string Name, bool IsPhone = false)
    {
        public bool Holds(Device device) => IsPhone ? device.Type is "Smartphone" or "Tablet"
            : device.Type == "Computer" && string.Equals(device.Name, Name, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The device the listener chose, when it's there. On a phone else what is active (a speaker, a computer), as on
    /// the iPhone, then the phone itself; on a PC as <see cref="Pick(IReadOnlyList{Device}, string)"/> says.</summary>
    public static Device? Pick(IReadOnlyList<Device> devices, Place here, string? chosen = null) =>
        (chosen is null ? null : devices.FirstOrDefault(d => d.Id == chosen)) ?? (here.IsPhone
            ? devices.FirstOrDefault(d => d.Active)
                ?? devices.FirstOrDefault(d => here.Holds(d) && string.Equals(d.Name, here.Name, StringComparison.OrdinalIgnoreCase))
                ?? devices.FirstOrDefault(here.Holds)
                ?? devices.FirstOrDefault()
            : Pick(devices, here.Name));

    public static bool NeedsWake(IReadOnlyList<Device> devices, Place here, string? chosen) =>
        !devices.Any(d => d.Active || d.Id == chosen || here.Holds(d));

    /// <summary>The Spotify app on this PC when it's in Connect, else the active device, else another computer, else any.</summary>
    public static Device? Pick(IReadOnlyList<Device> devices, string here) =>
        devices.FirstOrDefault(d => d.Type == "Computer" && string.Equals(d.Name, here, StringComparison.OrdinalIgnoreCase))
        ?? devices.FirstOrDefault(d => d.Active)
        ?? devices.FirstOrDefault(d => d.Type == "Computer")
        ?? devices.FirstOrDefault();

    /// <summary>Nothing plays and this PC's Spotify isn't in Connect: the Spotify app here should be woken first (iOS
    /// <c>SpotifyWaker</c>; on Windows the app opens on the song's <c>spotify:</c> link).</summary>
    public static bool NeedsWake(IReadOnlyList<Device> devices, string here) =>
        !devices.Any(d => d.Active) && !devices.Any(d => d.Type == "Computer" && string.Equals(d.Name, here, StringComparison.OrdinalIgnoreCase));

    /// <summary>What Spotify is open on now.</summary>
    public async Task<List<Device>> DevicesAsync(CancellationToken ct = default)
    {
        var r = await Api.GetAsync("me/player/devices", ct: ct).ConfigureAwait(false);
        return r.Prop("devices").Lossy(d => d.Str("id") is { } id && d.Bool("is_restricted") != true
            ? new Device(id, d.Str("name") ?? "", d.Str("type") ?? "", d.Bool("is_active") == true) : null);
    }

    /// <summary>When the Spotify app was last opened to wake it: once a minute at most, so a queue of songs that can't
    /// play doesn't keep opening it.</summary>
    private DateTime _lastWake;

    /// <summary>The device to play on. None in Connect (Spotify closed) or none active: opens the Spotify app on this PC
    /// with the song (<see cref="SpotifyProviderOptions.WakeApp"/>) and waits up to 15 s for it to join Connect.</summary>
    private async Task<string?> PickDeviceAsync(string uri, CancellationToken ct)
    {
        var devices = await DevicesAsync(ct).ConfigureAwait(false);
        var here = _provider.Here;
        var chosen = _provider.ChosenDevice?.Invoke();
        if (NeedsWake(devices, here, chosen)) devices = await WakeAsync(uri, chosen, ct).ConfigureAwait(false) ?? devices;
        if (Pick(devices, here, chosen) is not { } pick)
            throw ProviderException.Unplayable(here.IsPhone ? "Spotify isn't open on any device"
                : "Spotify isn't open on any device. Open Spotify on this PC to play Spotify songs here.");
        Log($"playing on a {pick.Type} device{(pick.Active ? " (active)" : "")}");
        _picked = pick;
        return pick.Id;
    }

    private Device? _picked;

    /// <summary>Opens the Spotify app here and waits up to 15 s for it to join Connect. Null when it wasn't opened (just
    /// tried, not installed, not allowed now).</summary>
    private async Task<List<Device>?> WakeAsync(string uri, string? chosen, CancellationToken ct)
    {
        if (_provider.WakeApp is not { } wake || DateTime.UtcNow - _lastWake <= TimeSpan.FromMinutes(1)) return null;
        _lastWake = DateTime.UtcNow;
        Log("no Connect device answers: opening the Spotify app here");
        if (!await wake(uri).ConfigureAwait(false))
        {
            Log("couldn't open the Spotify app (installed?)");
            return null;
        }
        try
        {
            List<Device> devices = [];
            for (var i = 0; i < 15 && NeedsWake(devices, _provider.Here, chosen); i++)
            {
                await Task.Delay(_wakeLook, Clock, ct).ConfigureAwait(false);
                devices = await DevicesAsync(ct).ConfigureAwait(false);
            }
            Log(NeedsWake(devices, _provider.Here, chosen) ? "the Spotify app didn't join Connect in time" : "the Spotify app is awake");
            return devices;
        }
        finally
        {
            _provider.Woken?.Invoke();
        }
    }

    /// <summary>Between two looks for the app that was opened (tests don't wait).</summary>
    internal TimeSpan WakeLook { set => _wakeLook = value; }
    private TimeSpan _wakeLook = TimeSpan.FromSeconds(1);

    /// <param name="wanted">Asked before a second try: whether the song should still start.</param>
    private async Task StartAsync(string uri, double startAt, string? device, CancellationToken ct, Func<bool>? wanted = null)
    {
        var json = $"{{\"uris\":[{JsonSerializer.Serialize(uri, SpotifyJson.Default.String)}],\"position_ms\":{(long)(startAt * 1000)}}}";
        var query = device is null ? null : new Dictionary<string, string> { ["device_id"] = device };
        try
        {
            await Api.SendAsync(HttpMethod.Put, "me/player/play", query, json, ct).ConfigureAwait(false);
        }
        catch (ProviderException e) when (e.StatusCode is 500 or 502 or 503 or 504)
        {
            // Spotify couldn't reach the device: handing playback to it first sometimes wakes it. One more try.
            if (device is not null)
            {
                try { await Api.SendAsync(HttpMethod.Put, "me/player", json: $"{{\"device_ids\":[\"{device}\"],\"play\":false}}", ct: ct).ConfigureAwait(false); }
                catch (ProviderException) { }
            }
            await Task.Delay(TimeSpan.FromSeconds(1.5), Clock, ct).ConfigureAwait(false);
            if (wanted?.Invoke() == false) return;
            try
            {
                await Api.SendAsync(HttpMethod.Put, "me/player/play", query, json, ct).ConfigureAwait(false);
            }
            catch (ProviderException again) when (again.StatusCode is 500 or 502 or 503 or 504)
            {
                // Still listed, but the phone put it to sleep: opened, it answers.
                if (_provider.Here.IsPhone && _picked is { } asleep && _provider.Here.Holds(asleep)
                    && await WakeAsync(uri, null, ct).ConfigureAwait(false) is { } awake && wanted?.Invoke() != false
                    && awake.FirstOrDefault(_provider.Here.Holds) is { } up)
                {
                    try
                    {
                        await Api.SendAsync(HttpMethod.Put, "me/player/play", new Dictionary<string, string> { ["device_id"] = up.Id }, json, ct).ConfigureAwait(false);
                        return;
                    }
                    catch (ProviderException e2) when (e2.StatusCode is 500 or 502 or 503 or 504) { }
                }
                throw ProviderException.Unplayable("The Spotify device didn't answer. Play any song on it, then try again.");
            }
        }
    }

    public void Play()
    {
        if (_loading) (_loadPlays, _loadTold) = (true, true);
        else Command(PlayAsync);
    }

    private async Task PlayAsync(CancellationToken ct)
    {
        if (_needsStart)
        {
            await RestartAsync(ct).ConfigureAwait(false);
            return;
        }
        await Api.SendAsync(HttpMethod.Put, "me/player/play", ct: ct).ConfigureAwait(false);
        _playing = true;
        _rests = false;
        Resample(RemotePlayerState.Playing);
        LookSooner();
        Emit(new PlaybackEvent.StateChanged(PlaybackState.Playing));
    }

    /// <summary>Starts our song again where it was: something else is loaded in Spotify.</summary>
    private async Task RestartAsync(CancellationToken ct)
    {
        _playing = true;
        if (_restarting || _uri is not { } uri) return;
        var generation = _generation;
        _restarting = true;
        try
        {
            Emit(new PlaybackEvent.StateChanged(PlaybackState.Loading));
            var device = await PickDeviceAsync(uri, ct).ConfigureAwait(false);
            if (generation != _generation) return;
            var at = _last?.Position ?? 0;
            await StartAsync(uri, at, device, ct, () => generation == _generation).ConfigureAwait(false);
            if (generation != _generation)
            {
                // Stopped while Spotify was asked to play: what it started now goes quiet again. Not when another Spotify
                // song was loaded since, which plays there.
                if (_stopped) await Api.SendAsync(HttpMethod.Put, "me/player/pause", ct: ct).ConfigureAwait(false);
                return;
            }
            double? moved;
            var seek = 0;
            lock (_placing)
            {
                _needsStart = false;
                moved = _last?.Position is { } to && Math.Abs(to - at) > 0.5 ? to : null;
                _detector = new EndOfTrackDetector(uri, _trackDuration);
                _detector.Moved(moved ?? at, Now());
                _last = new RemoteSample(_playing ? RemotePlayerState.Playing : RemotePlayerState.Paused, uri, moved ?? at, _trackDuration, Now());
                _sought = moved is { } place ? (place, Now()) : null;
                if (moved is not null) seek = ++_seek;
                _rests = !_playing;
            }
            StartPolling();
            // Paused or moved while it started.
            if (moved is { } seconds) await SendSeekAsync(seconds, seek).ConfigureAwait(false);
            if (!_playing) await Api.SendAsync(HttpMethod.Put, "me/player/pause", ct: ct).ConfigureAwait(false);
            await SetVolumeAsync(ct).ConfigureAwait(false);
            if (generation == _generation) Emit(new PlaybackEvent.StateChanged(_playing ? PlaybackState.Playing : PlaybackState.Paused));
        }
        catch (ProviderException e) when (generation == _generation && _needsStart)
        {
            _playing = false;
            if (e.Kind is not ProviderErrorKind.Unplayable) Emit(new PlaybackEvent.StateChanged(PlaybackState.Paused));
            throw;
        }
        catch (ProviderException e) when (generation != _generation)
        {
            // Of a song that was left meanwhile: nothing to report.
            Log($"starting our song again failed after it was left: {e.Message}");
        }
        finally
        {
            _restarting = false;
        }
    }

    public void Pause()
    {
        if (_loading)
        {
            (_loadPlays, _loadTold) = (false, true);
            // What plays there until the song starts.
            Command(ct => Api.SendAsync(HttpMethod.Put, "me/player/pause", ct: ct));
        }
        else Command(PauseAsync);
    }

    private async Task PauseAsync(CancellationToken ct)
    {
        if (_needsStart)
        {
            _playing = false;
            Emit(new PlaybackEvent.StateChanged(PlaybackState.Paused));
            return;
        }
        await Api.SendAsync(HttpMethod.Put, "me/player/pause", ct: ct).ConfigureAwait(false);
        _playing = false;
        _rests = true;
        _pausedAt = Now();
        Resample(RemotePlayerState.Paused);
        Emit(new PlaybackEvent.StateChanged(PlaybackState.Paused));
    }

    public void Stop()
    {
        var wasActive = _detector is not null;
        StopPolling();
        _generation++;
        EndSeeks();
        _stopped = true;
        _loading = false;
        _needsStart = false;
        _detector = null;
        if (wasActive && _playing) Command(ct => Api.SendAsync(HttpMethod.Put, "me/player/pause", ct: ct));
        _playing = false;
    }

    public void Seek(double seconds)
    {
        var target = Math.Max(0, Math.Min(seconds, _duration ?? seconds));
        bool sends;
        int seek;
        // At once, and only once: what Spotify answers to it says nothing about where the song is by then.
        lock (_placing)
        {
            var now = Now();
            if (_last is { } last) _last = last with { Position = target, Timestamp = now };
            _detector?.Moved(target, now);
            sends = !_needsStart;
            if (sends) _sought = (target, now);
            if (!_playing) _rests = true;
            seek = ++_seek;
        }
        Emit(new PlaybackEvent.Time(target, _duration));
        if (!sends) return;
        _ = SendSeekAsync(target, seek);
        LookSooner();
    }

    private void EndSeeks()
    {
        _seeksEnd.Cancel();
        _seeksEnd = new CancellationTokenSource();
    }

    /// <summary>Behind the one before it: after quick jumps the last one counts in Spotify too, and those between it and the
    /// one on its way are left out. Not for a song that was left meanwhile.</summary>
    private async Task SendSeekAsync(double seconds, int seek)
    {
        var done = new TaskCompletionSource();
        Task before;
        int generation;
        CancellationToken end;
        lock (_placing) (before, _seeks, generation, end) = (_seeks, done.Task, _generation, _seeksEnd.Token);
        try
        {
            await before.ConfigureAwait(false);
            if (generation != _generation || _needsStart || seek != _seek) return;
            await Run(_ => Api.SendAsync(HttpMethod.Put, "me/player/seek",
                new Dictionary<string, string> { ["position_ms"] = ((long)(seconds * 1000)).ToString(System.Globalization.CultureInfo.InvariantCulture) }, ct: end)).ConfigureAwait(false);
        }
        finally
        {
            done.SetResult();
        }
    }

    public float Volume
    {
        get => _volume;
        set
        {
            if (Math.Abs(_volume - value) < 0.005) return;
            _volume = value;
            if (_detector is not null) Command(SetVolumeAsync);
        }
    }

    private async Task SetVolumeAsync(CancellationToken ct)
    {
        // A phone's is the phone's own: it would jump to full.
        if (_provider.Here.IsPhone) return;
        try
        {
            await Api.SendAsync(HttpMethod.Put, "me/player/volume",
                new Dictionary<string, string> { ["volume_percent"] = ((int)Math.Round(_volume * 100)).ToString(System.Globalization.CultureInfo.InvariantCulture) }, ct: ct).ConfigureAwait(false);
        }
        catch (ProviderException)
        {
            // Some devices (phones, speakers) don't take a volume: fine.
        }
    }

    public void PrepareNext(Track? track) { }

    /// <summary>A player command, fire and forget: a failure is reported as the engine failing (the app moves on).</summary>
    private void Command(Func<CancellationToken, Task> body) => _ = Run(body);

    private async Task Run(Func<CancellationToken, Task> body)
    {
        try
        {
            await body(CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ProviderException e)
        {
            Log($"command failed: {e.Message}");
            if (e.Kind is ProviderErrorKind.Unplayable) Emit(new PlaybackEvent.Failed(e.Detail ?? e.Message));
        }
    }

    private double Now() => Clock.GetTimestamp() / (double)Clock.TimestampFrequency;

    private double Project(RemoteSample? sample)
    {
        if (sample is not { } s) return 0;
        var p = s.State == RemotePlayerState.Playing ? s.Position + Math.Max(0, Now() - s.Timestamp) : s.Position;
        return _duration is { } d ? Math.Min(p, d) : p;
    }

    private void Resample(RemotePlayerState state)
    {
        lock (_placing)
            if (_last is { } last) _last = last with { State = state, Position = Project(last), Timestamp = Now() };
    }

    /// <summary>What <paramref name="sample"/> says, or after a seek the place asked for, until Spotify is there. A little
    /// behind it is there too: the seek went out late, or Spotify was paused meanwhile (Swift: <c>place(of:)</c>).</summary>
    private void Take(RemoteSample sample)
    {
        lock (_placing)
        {
            if (_sought is { } sought)
            {
                var waited = Now() - sought.At;
                if (waited < EndOfTrackDetector.Patience && (sample.Position < sought.Place - 1.2 || sample.Position > sought.Place + waited + 1.2))
                    sample = sample with { Position = Project(_last), Timestamp = Now() };
                else _sought = null;
            }
            _last = sample;
        }
    }

    // MARK: Polling

    private void StartPolling()
    {
        var cts = new CancellationTokenSource();
        _poll = cts;
        _ = PollAsync(cts.Token);
        _ = TickAsync(cts.Token);
    }

    private void StopPolling()
    {
        _poll?.Cancel();
        _poll = null;
    }

    /// <summary>Progress for the bar twice a second, projected from the last sample.</summary>
    private async Task TickAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(0.5), Clock, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            // The place when it is told: the listener may have moved before the app's thread gets to it.
            if (_context is null) Tell();
            else _context.Post(_ => Tell(), null);
        }

        void Tell()
        {
            if (!ct.IsCancellationRequested && _playing && _last is not null) OnEvent?.Invoke(new PlaybackEvent.Time(CurrentTime, _duration));
        }
    }

    private void LookSooner() => Interlocked.Exchange(ref _sooner, new TaskCompletionSource()).TrySetResult();

    /// <summary>Until the next look at the player is due. A seek or Play brings it forward, never back: shortly before the
    /// end Spotify's own next song would be heard.</summary>
    private async Task WaitForLookAsync(bool failed, CancellationToken ct)
    {
        for (var due = double.PositiveInfinity; ;)
        {
            var sooner = Volatile.Read(ref _sooner).Task;
            // A seek isn't there yet: asked again soon. A paused song comes no nearer to its end.
            var soon = !failed && _sought is { } sought && Now() - sought.At < EndOfTrackDetector.Patience;
            var wait = EndOfTrackDetector.NextPollInterval(CurrentTime, _playing ? _duration : null, soon ? Math.Min(1, PollInterval) : PollInterval);
            due = Math.Min(due, Now() + wait);
            using var rest = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var time = Task.Delay(TimeSpan.FromSeconds(Math.Max(0, due - Now())), Clock, rest.Token);
            if (await Task.WhenAny(time, sooner).ConfigureAwait(false) == time)
            {
                await time.ConfigureAwait(false);
                return;
            }
            rest.Cancel();
        }
    }

    private async Task PollAsync(CancellationToken ct)
    {
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            try { await WaitForLookAsync(failures > 0, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            RemoteSample sample;
            try
            {
                var body = await Api.SendAsync(HttpMethod.Get, "me/player", new Dictionary<string, string> { ["market"] = "from_token" }, ct: ct).ConfigureAwait(false);
                sample = Sample(body);
                failures = 0;
            }
            catch (OperationCanceledException) { return; }
            catch (ProviderException e)
            {
                if (++failures >= 5)
                {
                    Emit(new PlaybackEvent.Failed($"Lost Spotify: {e.Message}", NetworkErrors.Is(e)));
                    return;
                }
                continue;
            }
            if (ct.IsCancellationRequested || _detector is not { } detector) return;
            if (sample.Repeats && !_repeatOff)
            {
                // Songless starts one song at a time: with Repeat on there, Spotify would play it over and over.
                _repeatOff = true;
                Log("Spotify repeats: switched off there, Songless decides what's next");
                Command(SetRepeatOffAsync);
            }
            EndOfTrackDetector.Verdict verdict;
            lock (_placing) verdict = detector.Ingest(sample);
            if (verdict is EndOfTrackDetector.Verdict.Finished && _rests)
                verdict = !detector.IsOurs(sample) ? EndOfTrackDetector.Verdict.Replaced
                    : sample.State == RemotePlayerState.Playing ? EndOfTrackDetector.Verdict.Playing : EndOfTrackDetector.Verdict.Paused;
            if (verdict is EndOfTrackDetector.Verdict.Playing or EndOfTrackDetector.Verdict.Paused && sample.Duration is { } d) _duration = d;
            switch (verdict)
            {
                case EndOfTrackDetector.Verdict.Playing:
                    if (!_playing && Now() - _pausedAt < AnswersLag) break;
                    Take(sample);
                    if (!_playing)
                    {
                        _playing = true;
                        _rests = false;
                        Emit(new PlaybackEvent.StateChanged(PlaybackState.Playing));
                    }
                    break;
                case EndOfTrackDetector.Verdict.Paused:
                    Take(sample);
                    if (_playing)
                    {
                        _playing = false;
                        Emit(new PlaybackEvent.StateChanged(PlaybackState.Paused));
                    }
                    break;
                case EndOfTrackDetector.Verdict.Finished:
                    // Spotify goes on into its own queue: stop it there, the app decides what's next.
                    var paused = sample.State != RemotePlayerState.Playing || await PauseAtEndAsync(ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested) return; // another song was loaded meanwhile
                    LetGo(0);
                    if (!paused) _ = PauseLaterAsync(_generation);
                    Emit(PlaybackEvent.Finished.Instance);
                    return;
                case EndOfTrackDetector.Verdict.Replaced:
                    // The listener played something else in Spotify: let it be, and show this one as paused.
                    LetGo(CurrentTime);
                    Log("something else plays in Spotify now");
                    Emit(new PlaybackEvent.StateChanged(PlaybackState.Paused));
                    return;
            }
        }
    }

    /// <summary>Spotify no longer plays our song: nothing more is sent there until Play starts it again at
    /// <paramref name="position"/>.</summary>
    private void LetGo(double position)
    {
        StopPolling();
        lock (_placing)
        {
            _detector = null;
            _playing = false;
            _needsStart = true;
            _sought = null;
            if (_last is { } last) _last = last with { State = RemotePlayerState.Paused, Position = position, Timestamp = Now() };
        }
    }

    private async Task SetRepeatOffAsync(CancellationToken ct)
    {
        try { await Api.SendAsync(HttpMethod.Put, "me/player/repeat", new Dictionary<string, string> { ["state"] = "off" }, ct: ct).ConfigureAwait(false); }
        catch (ProviderException e) { Log($"couldn't switch Repeat off in Spotify: {e.Message}"); }
    }

    /// <summary>Spotify didn't take the pause at the end of our song: asked again, unless another Spotify song plays there
    /// by now.</summary>
    private async Task PauseLaterAsync(int generation)
    {
        for (var i = 0; i < 3; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(1.5), Clock).ConfigureAwait(false);
            if (generation != _generation && !_stopped) return;
            if (await PauseAtEndAsync(CancellationToken.None).ConfigureAwait(false)) return;
        }
    }

    /// <summary>Whether Spotify took it.</summary>
    private async Task<bool> PauseAtEndAsync(CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            await Api.SendAsync(HttpMethod.Put, "me/player/pause", ct: limit.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is ProviderException or OperationCanceledException)
        {
            if (!ct.IsCancellationRequested) Log("couldn't pause Spotify at the end of the song");
            return false;
        }
    }

    private RemoteSample Sample(byte[] body)
    {
        // 204 No Content: nothing is playing anywhere.
        if (body.Length == 0) return new RemoteSample(RemotePlayerState.Stopped, null, 0, null, Now());
        using var doc = JsonDocument.Parse(body);
        var r = doc.RootElement;
        var item = r.Prop("item");
        return new RemoteSample(r.Bool("is_playing") == true ? RemotePlayerState.Playing : RemotePlayerState.Paused,
            item?.Str("uri"), (r.Int("progress_ms") ?? 0) / 1000.0, item?.Int("duration_ms") / 1000.0, Now()) { Repeats = r.Str("repeat_state") is "track" or "context" };
    }
}

internal enum RemotePlayerState { Playing, Paused, Stopped }

/// <summary>One reading of a Connect device: what it has loaded, where, and when that was read (monotonic seconds).</summary>
internal readonly record struct RemoteSample(RemotePlayerState State, string? TrackUri, double Position, double? Duration, double Timestamp)
{
    /// <summary>Repeat is on in Spotify itself.</summary>
    public bool Repeats { get; init; }
}

/// <summary>Decides from successive samples whether our song still plays, was paused, ended or was replaced (Swift:
/// <c>EndOfTrackDetector</c>). Spotify keeps going after our song ends (into its own queue) or stops, so "the end" shows
/// up as: the loaded song changes, or the player stops or pauses back at 0, or the position jumps back (repeat-one), in
/// each case right after a sample that put us near the end. A song that starts over, or another one at its start, counts
/// for up to <see cref="StartWindow"/> seconds before the end: Spotify's own crossfade (12 s at most) begins that early,
/// and its answers can lag a few seconds behind.</summary>
internal sealed class EndOfTrackDetector(string expectedUri, double? expectedDuration, double endWindow = 2.5)
{
    public enum Verdict { Waiting, Playing, Paused, Finished, Replaced }

    internal const double StartWindow = 15;
    /// <summary>For so long (s) after a seek Spotify may still tell the old place (Swift: <c>RemotePosition.patience</c>).</summary>
    internal const double Patience = 3;

    private string _expected = expectedUri;
    private bool _started;
    private RemoteSample? _last;
    private (double To, double At)? _moved;
    /// <summary>Where it was before the listener went elsewhere, until Spotify tells the new place.</summary>
    private readonly List<RemoteSample> _left = [];

    /// <summary>The listener went to another place in the song: going back isn't the song starting over.</summary>
    public void Moved(double to, double at)
    {
        if (_last is { } before) _left.Add(before);
        _moved = (to, at);
        if (_last is { } last) _last = last with { Position = to, Timestamp = at };
    }

    private bool IsWhereMoved(RemoteSample sample) =>
        _moved is { } moved && sample.Timestamp - moved.At is >= 0 and < 12 and var since && sample.Position >= moved.To - 2 && sample.Position <= moved.To + since + 2;

    /// <summary>Spotify's answers lag: right after the listener went elsewhere it tells the place before that once more.
    /// From the song's first seconds to its last ones that looked like the song starting over. Once its answers must be
    /// newer, only playing on from there counts: the seek is still on its way, or was refused.</summary>
    private bool IsWhereLeft(RemoteSample sample) => _left.Any(l =>
    {
        var played = l.State == RemotePlayerState.Playing ? Math.Max(0, sample.Timestamp - l.Timestamp) : 0;
        return sample.State == l.State && sample.Position >= l.Position + (IsLate(sample) ? played : 0) - 2 && sample.Position <= l.Position + played + 2;
    });

    /// <summary>Long enough after the listener went elsewhere that Spotify no longer tells the place before that.</summary>
    private bool IsLate(RemoteSample sample) => _moved is not { } moved || sample.Timestamp - moved.At >= Patience;

    /// <summary>The song ended where the listener left it, before Spotify got the seek.</summary>
    private bool EndedBeforeMoving(RemoteSample sample)
    {
        if (_moved is not { } moved || sample.Timestamp - moved.At >= 12) return false;
        var window = sample.State == RemotePlayerState.Playing && sample.Position < StartWindow ? StartWindow : endWindow;
        return _left.Any(l => l.State == RemotePlayerState.Playing && IsNearEnd(l, sample.Timestamp, expectedDuration, window));
    }

    public bool IsOurs(RemoteSample sample) => sample.TrackUri == _expected;

    public Verdict Ingest(RemoteSample sample)
    {
        if (!_started || _last is not { } last)
        {
            if (sample.TrackUri == _expected)
            {
                _started = true;
                _last = sample;
                return sample.State == RemotePlayerState.Playing ? Verdict.Playing : Verdict.Paused;
            }
            // Track relinking: Spotify may play an equivalent song with another id in the listener's market.
            if (sample.TrackUri is { } uri && sample.State == RemotePlayerState.Playing && sample.Position < 10
                && expectedDuration is { } expected && sample.Duration is { } actual && Math.Abs(expected - actual) <= 2)
            {
                _expected = uri;
                _started = true;
                _last = sample;
                return Verdict.Playing;
            }
            return Verdict.Waiting;
        }
        if (sample.TrackUri == _expected)
        {
            if (IsWhereMoved(sample) || !IsWhereLeft(sample)) _left.Clear();
            else
            {
                if (IsLate(sample)) _last = sample;
                return sample.State == RemotePlayerState.Playing ? Verdict.Playing : Verdict.Paused;
            }
        }
        _last = sample;
        var wasNearEnd = IsNearEnd(last, sample.Timestamp, expectedDuration, endWindow);
        var startsNearEnd = sample.State == RemotePlayerState.Playing && sample.Position < StartWindow && !IsWhereMoved(sample)
            && IsNearEnd(last, sample.Timestamp, expectedDuration, StartWindow);
        if (sample.TrackUri != _expected) return wasNearEnd || startsNearEnd || EndedBeforeMoving(sample) ? Verdict.Finished : Verdict.Replaced;
        return sample.State switch
        {
            RemotePlayerState.Stopped => wasNearEnd ? Verdict.Finished : Verdict.Paused,
            // Spotify rewinds to 0 and pauses when nothing follows. Paused anywhere else is a real pause.
            // At the start again, or standing at its very end.
            RemotePlayerState.Paused => wasNearEnd && (sample.Position < 1 || sample.Position >= expectedDuration - 0.3) ? Verdict.Finished : Verdict.Paused,
            // Jumped back to the start at the end: Spotify repeats it.
            _ => startsNearEnd && sample.Position + StartWindow < last.Position ? Verdict.Finished : Verdict.Playing,
        };
    }

    internal static bool IsNearEnd(RemoteSample last, double now, double? fallbackDuration, double window)
    {
        if ((last.Duration ?? fallbackDuration) is not { } duration || duration <= 0) return false;
        var elapsed = last.State == RemotePlayerState.Playing ? Math.Max(0, now - last.Timestamp) : 0;
        return duration - (last.Position + elapsed) <= window;
    }

    /// <summary>Seconds until the next sample: <paramref name="baseInterval"/> normally, faster near the end so Spotify's
    /// next song is cut quickly.</summary>
    public static double NextPollInterval(double position, double? duration, double baseInterval)
    {
        if (duration is not { } d || d <= 0) return baseInterval;
        var remaining = d - position;
        if (remaining <= 1.5) return 0.25;
        if (remaining - baseInterval < 1.0) return Math.Max(0.25, remaining - 1.0);
        return baseInterval;
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
internal sealed partial class SpotifyJson : System.Text.Json.Serialization.JsonSerializerContext;
