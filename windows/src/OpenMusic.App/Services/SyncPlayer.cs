using OpenMusic.Core;
using Songless.Hub.Client.Sync;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Services;

/// <summary>
/// Between the player and <see cref="SyncFollower"/> (playing in sync): the group's songs as this player's queue, and what
/// is done here as orders for everybody. No window and no network, so the tests run it with a made-up engine.
/// </summary>
public sealed class SyncPlayer : ISyncPlayer, ISyncGate
{
    /// <summary>A stand-in may be this much longer or shorter than the song the others play (ms).</summary>
    private const double OtherVersionMs = 3_000;

    private readonly PlayerController _player;
    private readonly Func<Track, H.Track> _toHub;
    private readonly Func<H.Track, Track?> _fromHub;
    private readonly IPlaybackScheduler _scheduler;
    /// <summary>The group's songs as the hub has them: what this PC plays instead of one goes out as that one.</summary>
    private Dictionary<string, H.Track> _known = [];
    private ScheduledAction? _queueSoon;
    private Guid? _changes;
    private bool _wantedToPlay;

    public SyncFollower Follower { get; }

    /// <summary>This PC doesn't play along any more.</summary>
    public event Action? Ended;

    public SyncPlayer(PlayerController player, string deviceId, ISyncLink link, SyncClock clock, Func<double> now, IPlaybackScheduler scheduler,
        Func<Track, H.Track> toHub, Func<H.Track, Track?> fromHub)
    {
        (_player, _toHub, _fromHub, _scheduler) = (player, toHub, fromHub, scheduler);
        // MediaPlayer is silent for 0.12 s whenever its speed changes; a hop costs a third of that.
        Follower = new SyncFollower(deviceId, this, link, clock, now, new SyncLimits(ToleranceMs: 45, JumpAboveMs: 400, Bends: false));
    }

    /// <summary>What <c>sync.start</c> sends: this PC's queue as it plays.</summary>
    public H.SyncStartData? StartData(int delayMs)
    {
        if (_player.CurrentIndex is not { } index) return null;
        var (songs, at) = Songs(index);
        return new H.SyncStartData
        {
            Queue = [.. songs], Index = at, PositionMs = (long)(_player.CurrentTime * 1000), IsPlaying = _player.IsPlaying, Repeat = Repeat, DelayMs = delayMs,
            Private = _player.IsPrivate ? true : null,
        };
    }

    /// <param name="own">What <see cref="StartData"/> sent, when this PC started the group.</param>
    public void Begin(H.SyncState room, int delayMs, IReadOnlyList<H.Track>? own = null)
    {
        _wantedToPlay = false;
        if (own is not null) Remember(own);
        // Still this PC's own: it isn't in the group yet.
        Follower.SetPrivate(_player.IsPrivate);
        _player.StartSync(this);
        _changes ??= _player.AddChangeHandler(change =>
        {
            if (change == PlayerChange.Queue) SendQueueSoon();
        });
        Follower.Begin(room, delayMs, own);
    }

    /// <summary>An order couldn't be sent: no hub. This PC goes on by itself, with what was asked.</summary>
    public void Disconnected()
    {
        if (!Follower.IsActive) return;
        var play = _wantedToPlay;
        Follower.Lost();
        if (play) _player.Resume();
    }

    // MARK: The queue, both ways

    private string Repeat => _player.RepeatMode switch { RepeatMode.All => "all", RepeatMode.One => "one", _ => "off" };
    private static RepeatMode Mode(string repeat) => repeat switch { "all" => RepeatMode.All, "one" => RepeatMode.One, _ => RepeatMode.Off };
    private static string KeyOf(Track track) => track.Extra.GetValueOrDefault("substituteFor") ?? track.Id;
    private static string KeyOf(H.Track track) => track.Extra?.GetValueOrDefault("substituteFor") ?? $"{track.Provider}:{track.Id}";

    private void Remember(IReadOnlyList<H.Track> queue) => _known = queue.GroupBy(KeyOf).ToDictionary(g => g.Key, g => g.First());

    /// <summary>The part of the queue the others get, as the hub knows its songs, and the place of <paramref name="index"/>.</summary>
    private (List<H.Track> Songs, int Index) Songs(int index)
    {
        var (start, end) = SyncWindow.Of(_player.Queue.Count, index);
        return ([.. _player.Queue.Skip(start).Take(end - start).Select(e => (_known.GetValueOrDefault(KeyOf(e.Track)) ?? _toHub(e.Track)) with { Origin = PlayerController.OriginOf(e) })], index - start);
    }

    /// <summary>The group's songs as this player's, with those of a long queue here that the others don't have, and what
    /// they are in the group's queue.</summary>
    private (List<Track> Songs, int Index, List<string?> Origins) Whole(IReadOnlyList<H.Track> queue, int index)
    {
        var songs = queue.Select(t => _fromHub(t) ?? Unknown(t)).ToList();
        var origins = queue.Select(t => t.Origin).ToList();
        var mine = _player.Queue;
        Remember(queue);
        if (mine.Count <= SyncWindow.Max || _player.CurrentIndex is not { } at || !mine.Any(e => _known.ContainsKey(KeyOf(e.Track)))) return (songs, index, origins);
        var (start, end) = SyncWindow.Of(mine.Count, at);
        return ([.. mine.Take(start).Select(e => e.Track), .. songs, .. mine.Skip(end).Select(e => e.Track)], start + index, [.. mine.Take(start).Select(_ => (string?)null), .. origins]);
    }

    /// <summary>A song of a service this app doesn't know: it keeps its place, and doesn't play here.</summary>
    private static Track Unknown(H.Track track) => new()
    {
        ProviderID = track.Id,
        Provider = ProviderId.YouTubeMusic,
        Title = track.Title,
        Artists = [.. track.Artists.Select(a => new ArtistRef(a.Id, a.Name))],
        Duration = track.DurationMs / 1000.0,
        IsPlayable = false,
        Extra = new Dictionary<string, string> { ["substituteFor"] = KeyOf(track) },
    };

    private void SendQueueSoon()
    {
        _queueSoon?.Cancel();
        _queueSoon = _scheduler.Schedule(0.4, () =>
        {
            _queueSoon = null;
            if (!Follower.IsActive || _player.CurrentIndex is not { } index) return;
            // A song that was just picked goes out with its own queue.
            if (Follower.IsAsking) SendQueueSoon();
            else
            {
                var (songs, at) = Songs(index);
                Follower.LocalQueue(songs, at, Repeat);
            }
        });
    }

    // MARK: ISyncPlayer

    void ISyncPlayer.Load(IReadOnlyList<H.Track> queue, int index, double positionMs, bool plays, string repeat)
    {
        _wantedToPlay = false;
        var (songs, at, origins) = Whole(queue, index);
        _player.SyncLoad(songs, at, positionMs / 1000, plays, Mode(repeat), origins);
    }

    void ISyncPlayer.SetQueue(IReadOnlyList<H.Track> queue, int index, string repeat)
    {
        var (songs, at, origins) = Whole(queue, index);
        _player.SyncQueue(songs, at, Mode(repeat), origins);
    }

    void ISyncPlayer.Cue(double positionMs, bool plays)
    {
        _wantedToPlay = false;
        _player.SyncCue(positionMs / 1000, plays);
    }

    void ISyncPlayer.StartAt(double positionMs, double inMs) => _player.SyncStartAt(positionMs / 1000, inMs / 1000);
    double? ISyncPlayer.PositionMs => _player.SyncPosition * 1000;

    void ISyncPlayer.Bend(double rate)
    {
        // Never asked: this player doesn't bend (SyncLimits.Bends).
    }

    void ISyncPlayer.Nudge(double ms) => _player.SyncNudge(ms / 1000);

    void ISyncPlayer.Left(bool pause)
    {
        _queueSoon?.Cancel();
        if (_changes is { } id) _player.RemoveChangeHandler(id);
        _changes = null;
        _player.EndSync(pause);
        Ended?.Invoke();
    }

    // MARK: ISyncGate

    bool ISyncGate.Extends => Follower.IsLead;
    bool ISyncGate.IsPrivate => Follower.IsPrivate;

    void ISyncGate.Starts(int index, double position, bool plays, bool atEnd)
    {
        _wantedToPlay = false;
        var (songs, at) = Songs(index);
        Follower.LocalStarted(songs, at, position * 1000, plays, Repeat, atEnd);
        Remember(songs);
    }

    void ISyncGate.Loaded()
    {
        if (_player.Current is { } playing && playing.Extra.ContainsKey("substituteFor") && _known.GetValueOrDefault(KeyOf(playing)) is { } wanted
            && wanted.Id != playing.ProviderID && wanted.DurationMs is > 0 and var length && _player.Duration is { } own && Math.Abs(own * 1000 - length) > OtherVersionMs)
        {
            _player.SyncRefuse(new OtherVersionException("Another recording than the others play."));
            return;
        }
        Follower.Loaded();
    }

    void ISyncGate.Failed(Exception? error) => Follower.Failed(error switch
    {
        NotTimedException when _player.Current is { IsPlayable: false } => H.SyncReasons.Service,
        NotTimedException => H.SyncReasons.NotTimed,
        ProviderException { Kind: ProviderErrorKind.NotSignedIn } => H.SyncReasons.Service,
        OtherVersionException => H.SyncReasons.OtherVersion,
        _ => H.SyncReasons.Failed,
    });

    void ISyncGate.Resumes()
    {
        _wantedToPlay = true;
        Follower.LocalResumed();
    }

    void ISyncGate.Paused()
    {
        _wantedToPlay = false;
        Follower.LocalPaused();
    }

    void ISyncGate.Seeks(double position)
    {
        _wantedToPlay = false;
        Follower.LocalSeeked(position * 1000);
    }

    void ISyncGate.QueueEnded(bool stops) => Follower.LocalEnded(stops);
    void ISyncGate.Stopped() => Follower.Leave();
}
