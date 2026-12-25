using System.ComponentModel;
using OpenMusic.Core.Threading;

namespace OpenMusic.Core.Tests;

// Port of Tests/OpenMusicCoreTests/TestSupport.swift. Every test that touches PlayerController runs inside
// MainThreadContext.Run, the stand-in for Swift's main actor.

internal static class T
{
    public static List<Track> MakeTracks(int count, string prefix = "t", ProviderId provider = ProviderId.YouTubeMusic, double? duration = 200) =>
        Enumerable.Range(0, count).Select(i => new Track
        {
            ProviderID = $"{prefix}{i}", Provider = provider, Title = $"{prefix.ToUpperInvariant()} {i}",
            Artists = [new ArtistRef(null, "Artist")], Album = new AlbumRef(null, "Album"), Duration = duration,
        }).ToList();

    public static void OnMain(Func<Task> body) => MainThreadContext.Run(body);

    /// <summary>A list played in order from its first song on, up to the one at <paramref name="at"/>: the ones before it were
    /// current and stand before it. (A list started there has them behind its end.)</summary>
    public static void PlayUpTo(this PlayerController player, IReadOnlyList<Track> tracks, int at, PlaybackContext? context = null)
    {
        player.Play(tracks, 0, shuffled: false, context);
        for (var i = 0; i < at; i++) player.Next();
    }

    /// <summary>Polls <paramref name="condition"/> on the context until it's true or the timeout passes.</summary>
    public static async Task<bool> WaitUntil(Func<bool> condition, double timeout = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeout);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            await Task.Delay(20);
        }
        return condition();
    }

    public static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".json"));
}

/// <summary>Time only moves when the test says so.</summary>
internal sealed class ManualScheduler : IPlaybackScheduler
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    private readonly List<(int Id, DateTimeOffset At, Action Action)> _items = [];
    private int _nextId;

    public int PendingCount => _items.Count;

    public ScheduledAction Schedule(double delaySeconds, Action action)
    {
        var id = ++_nextId;
        _items.Add((id, Now.AddSeconds(delaySeconds), action));
        return new ScheduledAction(() => _items.RemoveAll(i => i.Id == id));
    }

    public void Advance(double seconds)
    {
        var target = Now.AddSeconds(seconds);
        while (_items.Where(i => i.At <= target).OrderBy(i => i.At).Cast<(int Id, DateTimeOffset At, Action Action)?>().FirstOrDefault() is { } next)
        {
            _items.RemoveAll(i => i.Id == next.Id);
            if (next.At > Now) Now = next.At;
            next.Action();
        }
        Now = target;
    }
}

/// <summary>Scriptable engine: records commands, can hold or fail loads, and emits events on demand.</summary>
internal class FakeEngine : IDurationReportingEngine, IPrepareReportingEngine
{
    public Action<PlaybackEvent>? OnEvent { get; set; }
    public Action<string, double>? OnDurationResolved { get; set; }
    public float Volume { get; set; } = 1;
    public double CurrentTime { get; set; }
    public double? Duration { get; set; }
    public double StartPosition { get; set; }
    /// <summary>As a Flow transition's bend: the song is heard at this rate, not its own tempo.</summary>
    public double? HeardRate { get; set; }
    /// <summary>Repeat One may hand it the playing song (as the real engines, which say themselves whether a transition
    /// goes into it).</summary>
    public bool PreparesItself { get; set; }
    /// <summary>Set by <see cref="HandOff"/>: the song that took over by itself, until a load of it adopts it.</summary>
    public string? HandedOffTrackId { get; set; }
    /// <summary>Each load that adopted a handed-over song instead of loading it (not in <see cref="Loads"/>).</summary>
    public List<string> Adopted { get; } = [];

    public sealed record LoadCall(string TrackId, double StartAt, bool Autoplay);

    public List<LoadCall> Loads { get; } = [];
    /// <summary>Each <see cref="PrepareNext(Track?, bool)"/> call's track id (null for none).</summary>
    public List<string?> Prepared { get; } = [];
    /// <summary>And whether it was Repeat One's song itself (<c>repeating</c>), call by call.</summary>
    public List<bool> PreparedRepeating { get; } = [];
    public int Plays { get; private set; }
    public int Pauses { get; private set; }
    public int Stops { get; private set; }
    public List<double> Seeks { get; } = [];
    public HashSet<string> FailingIds { get; set; } = [];
    /// <summary>What <see cref="FailingIds"/> fail with; null: an unplayable song.</summary>
    public Exception? FailWith { get; set; }
    public bool HoldLoads { get; set; }
    /// <summary>As the real engines (ExoEngine, MediaPlaybackEngine): a pause while a load is held says nothing, so the
    /// player stays in Loading.</summary>
    public bool QuietWhileLoading { get; set; }
    private readonly List<(string Id, TaskCompletionSource Gate)> _held = [];

    public LoadCall? LastLoad => Loads.LastOrDefault();
    /// <summary>Whether anything was prepared, and the last id (null = "nothing next").</summary>
    public (bool Any, string? Id) LastPrepared => Prepared.Count == 0 ? (false, null) : (true, Prepared[^1]);
    /// <summary>The last prepared song was Repeat One's song itself, not a next queue entry.</summary>
    public bool LastPreparedRepeats => PreparedRepeating.Count > 0 && PreparedRepeating[^1];
    public int HeldCount => _held.Count;

    public async Task LoadAsync(Track track, double startAt, bool autoplay, CancellationToken ct)
    {
        if (HandedOffTrackId == track.Id && startAt <= 0)
        {
            // As the real engines: it plays already, only the controller catches up.
            HandedOffTrackId = null;
            Adopted.Add(track.Id);
            OnEvent?.Invoke(new PlaybackEvent.Time(CurrentTime, Duration));
            OnEvent?.Invoke(new PlaybackEvent.StateChanged(autoplay ? PlaybackState.Playing : PlaybackState.Paused));
            return;
        }
        HandedOffTrackId = null;
        Loads.Add(new LoadCall(track.Id, startAt, autoplay));
        if (HoldLoads)
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _held.Add((track.Id, gate));
            await gate.Task;
        }
        if (FailingIds.Contains(track.Id)) throw FailWith ?? ProviderException.Unplayable($"fake failure for {track.Id}");
        Duration = track.Duration;
        CurrentTime = startAt;
        OnEvent?.Invoke(new PlaybackEvent.StateChanged(autoplay ? PlaybackState.Playing : PlaybackState.Paused));
    }

    /// <summary>Resume a held load (by position in the held list).</summary>
    public void Release(int index)
    {
        var item = _held[index];
        _held.RemoveAt(index);
        item.Gate.SetResult();
    }

    public void ReleaseAll()
    {
        while (_held.Count > 0) Release(0);
    }

    public void Play()
    {
        Plays++;
        OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Playing));
    }

    public void Pause()
    {
        Pauses++;
        if (QuietWhileLoading && _held.Count > 0) return;
        OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Paused));
    }

    public void Stop()
    {
        Stops++;
        OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Idle));
    }

    public virtual void Seek(double seconds)
    {
        Seeks.Add(seconds);
        CurrentTime = seconds;
    }

    public void PrepareNext(Track? track) => PrepareNext(track, repeating: false);

    public void PrepareNext(Track? track, bool repeating)
    {
        Prepared.Add(track?.Id);
        PreparedRepeating.Add(repeating);
        if (track is not null && UnpreparableIds.Contains(track.Id)) RefuseSoon(track.Id);
    }

    public Action<string, Exception>? OnPrepareFailed { get; set; }
    /// <summary>Songs that can't be opened while they are the next one, and with what.</summary>
    public HashSet<string> UnpreparableIds { get; set; } = [];
    public Exception PrepareError { get; set; } = ProviderException.Unplayable("gone");

    /// <summary>As the real engines: a moment later, and never for a song that isn't the prepared one any more.</summary>
    private async void RefuseSoon(string id)
    {
        await Task.Yield();
        if (LastPrepared.Id == id) OnPrepareFailed?.Invoke(id, PrepareError);
    }

    /// <summary>Each <see cref="DropRepeat"/> call, with the song handed over at the time.</summary>
    public List<string?> RepeatDrops { get; } = [];

    /// <summary>As the real engines: the copy that came in stops, nothing waits to be adopted.</summary>
    public void DropRepeat()
    {
        RepeatDrops.Add(HandedOffTrackId);
        HandedOffTrackId = null;
    }

    // Event helpers
    public void Tick(double t)
    {
        CurrentTime = t;
        OnEvent?.Invoke(new PlaybackEvent.Time(t, Duration));
    }

    /// <summary>Ticks once per second from the current time up to <paramref name="t"/>, like real playback.</summary>
    public void PlayUntil(double t)
    {
        var now = CurrentTime;
        while (now < t)
        {
            now = Math.Min(t, now + 1);
            Tick(now);
        }
    }

    /// <summary>The prepared song took over by itself (a crossfade or Flow), from <paramref name="at"/> in it, and the
    /// song before is reported finished, as the real engines do.</summary>
    public void HandOff(double at = 0)
    {
        HandedOffTrackId = LastPrepared.Id ?? throw new InvalidOperationException("nothing prepared");
        CurrentTime = at;
        OnEvent?.Invoke(PlaybackEvent.Finished.Instance);
    }

    public void Finish()
    {
        OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Ended));
        OnEvent?.Invoke(PlaybackEvent.Finished.Instance);
    }

    public void FailMidTrack(string message = "stream died", bool network = false)
    {
        OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Failed));
        OnEvent?.Invoke(new PlaybackEvent.Failed(message, network));
    }

    public void Emit(PlaybackEvent ev) => OnEvent?.Invoke(ev);
}

internal sealed class FakeProvider(ProviderId id = ProviderId.YouTubeMusic, FakeEngine? engine = null) : IMusicProvider
{
    public ProviderId Id { get; } = id;
    public ProviderCapabilities Capabilities { get; set; } = ProviderCapabilities.Radio | ProviderCapabilities.Playback;
    public AuthStatus AuthStatus { get; set; } = AuthStatus.SignedIn(new AccountInfo("Test"));
    public FakeEngine Engine { get; } = engine ?? new FakeEngine();
    public IPlaybackEngine PlaybackEngine => Engine;

    public List<Track> RadioResult { get; set; } = [];
    public List<string> RadioCalls { get; } = [];
    public bool HoldRadio { get; set; }
    /// <summary>What radio requests fail with, null when they work.</summary>
    public Exception? RadioError { get; set; }
    private readonly List<TaskCompletionSource> _heldRadio = [];

    public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }

    public void ReleaseRadio()
    {
        var pending = _heldRadio.ToList();
        _heldRadio.Clear();
        foreach (var g in pending) g.SetResult();
    }

    public Task RestoreSessionAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task SignOutAsync() => Task.CompletedTask;
    public Task<IReadOnlyList<Shelf>> HomeAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Shelf>>([]);
    public Task<IReadOnlyList<Shelf>> ExploreAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Shelf>>([]);
    public Task<Shelf> ShelfAsync(string moreToken, CancellationToken ct = default) => throw ProviderException.NotSupported("shelf");
    /// <summary>What every search answers, and how many were made.</summary>
    public SearchResults SearchResult { get; set; } = new();
    public int Searches { get; private set; }
    /// <summary>So many searches are refused first ("too many requests").</summary>
    public int RefuseSearches { get; set; }
    public Task<SearchResults> SearchAsync(string query, SearchScope scope, CancellationToken ct = default)
    {
        Searches++;
        if (RefuseSearches-- > 0) throw ProviderException.RateLimited();
        return Task.FromResult(SearchResult);
    }
    public Task<IReadOnlyList<string>> SearchSuggestionsAsync(string query, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([]);
    public Task<AlbumDetail> AlbumAsync(string id, CancellationToken ct = default) => throw ProviderException.NotFound();
    public Task<ArtistDetail> ArtistAsync(string id, CancellationToken ct = default) => throw ProviderException.NotFound();
    public Task<PlaylistDetail> PlaylistAsync(string id, CancellationToken ct = default) => throw ProviderException.NotFound();
    public Task<Page<Track>> PlaylistTracksAsync(string continuation, CancellationToken ct = default) => Task.FromResult(new Page<Track>([]));
    public Task<Page<MediaItem>> LibraryAsync(LibraryKind kind, string? continuation, CancellationToken ct = default) => Task.FromResult(new Page<MediaItem>([]));
    public Task SetLikedAsync(Track track, bool liked, CancellationToken ct = default) => Task.CompletedTask;
    public Task<bool> IsLikedAsync(Track track, CancellationToken ct = default) => Task.FromResult(false);
    public Task SetSavedAsync(MediaItem item, bool saved, CancellationToken ct = default) => Task.CompletedTask;
    public Task<Playlist> CreatePlaylistAsync(string title, string? description, CancellationToken ct = default) => throw ProviderException.NotSupported("create");
    public Task AddAsync(IReadOnlyList<Track> tracks, string playlistId, CancellationToken ct = default) => Task.CompletedTask;
    public Task RemoveAsync(IReadOnlyList<Track> tracks, string playlistId, CancellationToken ct = default) => Task.CompletedTask;

    public async Task<IReadOnlyList<Track>> RadioAsync(Track seed, CancellationToken ct = default)
    {
        RadioCalls.Add(seed.Id);
        if (HoldRadio)
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _heldRadio.Add(gate);
            await gate.Task;
        }
        if (RadioError is { } error) throw error;
        return RadioResult.ToList();
    }

    public async Task<IReadOnlyList<Track>> RadioAsync(string seedId, CancellationToken ct = default)
    {
        RadioCalls.Add(seedId);
        if (HoldRadio)
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _heldRadio.Add(gate);
            await gate.Task;
        }
        if (RadioError is { } error) throw error;
        return RadioResult.ToList();
    }

    public Task<Lyrics?> LyricsAsync(Track track, CancellationToken ct = default) => Task.FromResult<Lyrics?>(null);
}

/// <summary>A <see cref="FakeEngine"/> that plays on this device (the sleep timer fades only such a sound).</summary>
internal sealed class FakeMixingEngine : FakeEngine, IConfigurableAudioEngine
{
    public bool NormalizationEnabled { get; set; }
    public double CrossfadeDuration { get; set; }
    public string? OutputDeviceId { get; set; }
}
