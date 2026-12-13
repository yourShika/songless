using Songless.Hub.Client.Sync;
using Songless.Hub.Engine;
using Songless.Hub.Protocol;

namespace Songless.Hub.Tests.Support;

/// <summary>A hub and its devices in a time of their own: messages take as long as they take, clocks run wrong, players
/// start late. Everything random comes from one seed, so a run repeats.</summary>
internal sealed class SyncWorld
{
    private readonly PriorityQueue<Action, (double, long)> _due = new();
    private long _count;
    public Random Random { get; }
    public double Now { get; private set; } = 1_000;
    public SyncRoom Room { get; }
    public List<SyncDevice> Devices { get; } = [];
    private double _hubStep;
    /// <summary>The hub's clock: Unix ms.</summary>
    public long HubTime => (long)(1_765_000_000_000 + Now + _hubStep);

    public SyncWorld(int seed = 7)
    {
        Random = new Random(seed);
        Room = new SyncRoom(() => HubTime, () => Devices.Where(d => d.Online).Select(d => d.Id), (id, state) => Devices.First(d => d.Id == id).Receive(state));
        Every(1_000, () => Room.Sweep());
    }

    public void StepHubClock(double ms) => _hubStep += ms;

    public void After(double ms, Action action) => _due.Enqueue(action, (Now + Math.Max(0, ms), _count++));

    public void Every(double ms, Action action) => After(ms, () =>
    {
        action();
        Every(ms, action);
    });

    public void Run(double ms)
    {
        var until = Now + ms;
        while (_due.TryPeek(out _, out var at) && at.Item1 <= until)
        {
            _due.TryDequeue(out var action, out _);
            Now = at.Item1;
            action!();
        }
        Now = until;
    }

    /// <summary>How far the ears of the devices that play are apart right now.</summary>
    public double Spread()
    {
        var heard = Devices.Where(d => d.Heard is not null).Select(d => d.Heard!.Value).ToList();
        return heard.Count < 2 ? 0 : heard.Max() - heard.Min();
    }
}

/// <summary>A device with a player whose song loads, starts late and is cued, as the follower expects of one.</summary>
internal sealed class SyncDevice : ISyncPlayer, ISyncLink
{
    private readonly SyncWorld _world;
    private readonly double _clockStart;
    private int _token;
    private double _position;
    private double _since;
    private bool _runs;
    private double _rate = 1;
    private double? _toHub, _fromHub;

    public string Id { get; }
    public SyncFollower Follower { get; }
    public SyncClock Clock { get; } = new();
    public bool Online { get; set; } = true;
    /// <summary>Its clock and its sound card run this much too fast.</summary>
    public double Drift { get; init; }
    public double Latency { get; init; } = 8;
    public double Jitter { get; init; } = 6;
    public double LoadsIn { get; set; } = 500;
    /// <summary>From "play" to the sound, beyond what it counts on.</summary>
    public double StartsLate { get; init; }
    /// <summary>Its speaker's delay: what it plays is heard that much later.</summary>
    public double Speaker { get; init; }
    public HashSet<string> CannotPlay { get; } = [];
    public bool Stalled { get; set; }
    public List<string> Log { get; } = [];
    public IReadOnlyList<Track> Queue { get; private set; } = [];
    public int Index { get; private set; }
    public bool? LeftPaused { get; private set; }
    public string Repeat { get; set; } = "off";
    public string Song => Index < Queue.Count ? Queue[Index].Id : "";
    /// <summary>Goes on to the next song by itself at the end, as a player does.</summary>
    private double Length => 60_000;

    public SyncDevice(SyncWorld world, string id, SyncLimits? limits = null)
    {
        (_world, Id) = (world, id);
        _clockStart = world.Random.NextDouble() * 1e7;
        Follower = new SyncFollower(id, this, this, Clock, () => LocalNow, limits ?? new SyncLimits());
        world.Devices.Add(this);
        for (var i = 0; i < 8; i++) world.After(i * 100, Ping);
        world.Every(5_000, Ping);
        world.Every(200, () =>
        {
            Follower.Tick();
            if (_runs && Position >= Length) Finished();
        });
    }

    public double LocalNow => _clockStart + _world.Now * (1 + Drift);

    private double Travel() => Latency + _world.Random.NextDouble() * Jitter + (_world.Random.NextDouble() < 0.1 ? 120 : 0);

    private void Ping()
    {
        // Some never come back.
        if (!Online || _world.Random.NextDouble() < 0.1) return;
        var sent = LocalNow;
        _world.After(Travel(), () =>
        {
            var time = _world.HubTime;
            _world.After(Travel(), () => Clock.Add(sent, time, LocalNow));
        });
    }

    // One after the other, each way, as over a connection.
    private void Up(Action action)
    {
        if (!Online) return;
        var at = Math.Max(_toHub ?? 0, _world.Now + Travel());
        _toHub = at;
        _world.After(at - _world.Now, () => { if (Online) action(); });
    }

    public void Receive(SyncState? state)
    {
        if (!Online) return;
        var at = Math.Max(_fromHub ?? 0, _world.Now + Travel());
        _fromHub = at;
        _world.After(at - _world.Now, () => { if (Online) Follower.Apply(state); });
    }

    private void Asks(Func<SyncState> ask, Action<SyncState> then) => Up(() =>
    {
        var answer = ask();
        _world.After(Travel(), () => then(answer));
    });

    public void Start(IReadOnlyList<Track> queue, int delay = 0)
    {
        (Queue, _position, _since, _runs) = (queue, 0, _world.Now, true);
        Asks(() => _roomStart(queue, delay), room => Follower.Begin(room, delay, queue));
        SyncState _roomStart(IReadOnlyList<Track> songs, int d) =>
            _world.Room.Start(Id, new SyncStartData { Queue = [.. songs], PositionMs = (long)_position, IsPlaying = true, DelayMs = d });
    }

    public void Join(int delay = 0) => Asks(() => _world.Room.Join(Id, new SyncStartData { DelayMs = delay }), room => Follower.Begin(room, delay));

    public void DropOff()
    {
        Online = false;
        _world.Room.WentAway(Id);
    }

    public void ComeBack()
    {
        Online = true;
        _world.Room.CameBack(Id);
    }

    // MARK: The player

    private double Position => _runs ? _position + (_world.Now - _since) * _rate * (1 + Drift) : _position;
    /// <summary>What an ear next to it hears.</summary>
    public double? Heard => _runs && !Stalled ? Position - Speaker : null;
    double? ISyncPlayer.PositionMs => _runs && !Stalled ? Position + (_world.Random.NextDouble() - 0.5) * 16 : null;

    private void Keep()
    {
        _position = Position;
        _since = _world.Now;
    }

    void ISyncPlayer.Load(IReadOnlyList<Track> queue, int index, double positionMs, bool plays, string repeat)
    {
        Log.Add($"load {queue[index].Id}");
        Repeat = repeat;
        Load(queue, index, positionMs);
    }

    private void Load(IReadOnlyList<Track> queue, int index, double positionMs)
    {
        (Queue, Index, _runs, _position) = (queue, index, false, positionMs);
        var token = ++_token;
        _world.After(LoadsIn * (0.5 + _world.Random.NextDouble()), () =>
        {
            if (token != _token) return;
            if (CannotPlay.Contains(Song)) Follower.Failed(SyncReasons.Failed);
            else Follower.Loaded();
        });
    }

    void ISyncPlayer.SetQueue(IReadOnlyList<Track> queue, int index, string repeat) => (Queue, Index, Repeat) = (queue, index, repeat);

    void ISyncPlayer.Cue(double positionMs, bool plays)
    {
        (_runs, _position) = (false, positionMs);
        var token = ++_token;
        _world.After(50 + _world.Random.NextDouble() * 100, () => { if (token == _token) Follower.Loaded(); });
    }

    void ISyncPlayer.StartAt(double positionMs, double inMs)
    {
        // From where it stands, as the real players do: one that wasn't cued there is heard somewhere else.
        var token = ++_token;
        _world.After(inMs / (1 + Drift) + StartsLate, () => { if (token == _token && !_runs) (_since, _runs) = (_world.Now, true); });
    }

    void ISyncPlayer.Bend(double rate)
    {
        Log.Add($"bend {rate:F3}");
        Keep();
        _rate = rate;
    }

    void ISyncPlayer.Nudge(double ms)
    {
        Log.Add($"nudge {ms:F0}");
        Keep();
        _position += ms;
    }

    void ISyncPlayer.Left(bool pause)
    {
        LeftPaused = pause;
        if (!pause) return;
        Keep();
        _runs = false;
    }

    private void Finished()
    {
        _runs = false;
        if (Repeat == "one") Pick(Index, atEnd: true);
        else if (Index + 1 < Queue.Count) Pick(Index + 1, atEnd: true);
        else if (Repeat == "all") Pick(0, atEnd: true);
        else Follower.LocalEnded();
    }

    // MARK: The listener

    public void Pick(int index, bool atEnd = false)
    {
        Load(Queue, index, 0);
        Follower.LocalStarted(Queue, index, 0, true, Repeat, atEnd);
    }

    /// <summary>To another place of the song: silent until everybody is there.</summary>
    public void Seek(double positionMs)
    {
        _runs = false;
        _token++;
        _position = positionMs;
        Follower.LocalSeeked(positionMs);
    }

    public void Pause()
    {
        Keep();
        _runs = false;
        Follower.LocalPaused();
    }

    /// <summary>Stopped by a phone call: the group isn't meant.</summary>
    public void Interrupted()
    {
        Keep();
        _runs = false;
    }

    // MARK: To the hub

    private void Order(Action<SyncRoom> order) => Up(() =>
    {
        try
        {
            order(_world.Room);
        }
        catch (HubRequestException e) when (e.Code == ErrorCodes.SyncStale)
        {
            Log.Add("stale");
            Asks(() => _world.Room.Join(Id, new SyncStartData { DelayMs = Follower.DelayMs }), Follower.Refused);
        }
    });

    void ISyncLink.Set(SyncSetData data) => Order(r => r.Set(Id, data));
    void ISyncLink.SetQueue(SyncQueueData data) => Order(r => r.SetQueue(Id, data));
    void ISyncLink.Report(SyncReportData data) => Order(r => r.Report(Id, data));
    void ISyncLink.Leave() => Order(r => r.Leave(Id));
}
