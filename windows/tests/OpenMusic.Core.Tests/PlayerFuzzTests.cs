using System.Text.RegularExpressions;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Xunit.Abstractions;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>Random sequences of what a listener, the engine and the network do, with songs that can't play among them. After
/// every step the queue has to be sound (<see cref="Check"/>). FUZZ_RUNS, FUZZ_STEPS, FUZZ_SEED and FUZZ_SECONDS steer it; a failure
/// prints its steps.</summary>
public partial class PlayerFuzzTests(ITestOutputHelper output)
{
    private sealed class FuzzEngine : FakeEngine, IPrepareReportingEngine, IDurationReportingEngine
    {
        /// <summary>What can't play, and why.</summary>
        public Dictionary<string, Exception> Broken { get; } = [];
        /// <summary>What it holds and would be heard.</summary>
        public string? Loaded { get; private set; }
        public int Prepares { get; private set; }

        async Task IPlaybackEngine.LoadAsync(Track track, double startAt, bool autoplay, CancellationToken ct)
        {
            var adopts = HandedOffTrackId == track.Id && startAt <= 0;
            Loaded = adopts ? track.Id : null;
            FailingIds = [.. Broken.Keys];
            FailWith = Broken.GetValueOrDefault(track.Id);
            if (!adopts && FailWith is null) Loaded = track.Id;
            await LoadAsync(track, startAt, autoplay, ct);
        }

        void IPlaybackEngine.Stop()
        {
            Loaded = null;
            Stop();
        }

        // Without a song a real engine says nothing.
        void IPlaybackEngine.Play() { if (Loaded is not null) Play(); }
        void IPlaybackEngine.Pause() { if (Loaded is not null) Pause(); }

        void IPlaybackEngine.PrepareNext(Track? track) => Prepare(track, false);
        void IPlaybackEngine.PrepareNext(Track? track, bool repeating) => Prepare(track, repeating);

        private async void Prepare(Track? track, bool repeating)
        {
            Prepares++;
            PrepareNext(track, repeating);
            if (track is null || !Broken.TryGetValue(track.Id, out var why)) return;
            await Task.Yield();
            if (LastPrepared.Id == track.Id) OnPrepareFailed?.Invoke(track.Id, why);
        }
    }

    private static readonly PlaybackContext List = new(PlaybackContextKind.Playlist, "List", "PL1", ProviderId.YouTubeMusic);

    private sealed partial class World
    {
        public ManualScheduler Scheduler { get; } = new();
        public FuzzEngine Engine { get; } = new();
        public FakeProvider Provider { get; }
        public PlayerController Player { get; }
        public Random Random { get; }
        public List<string> Steps { get; } = [];
        public bool Online = true;
        public HashSet<string> Downloaded { get; } = [];
        public HashSet<string> Copies { get; } = [];
        public Dictionary<Guid, string> SongOfEntry { get; } = [];
        public HashSet<Guid> Expected = [];
        public HashSet<Guid> MayBeGone { get; } = [];
        /// <summary>What was current once.</summary>
        public HashSet<Guid> Reached { get; } = [];
        /// <summary>What may stand before the current song without that: it couldn't play when its turn came, or the listener put it there.</summary>
        public HashSet<Guid> Excused { get; } = [];
        public PlayerController.ClearedUpNext? Cleared;
        /// <summary>What it was started from; its later pages come from there too.</summary>
        public PlaybackContext? Context;
        private int _radios;
        /// <summary>There was no connection when the last songs were chosen.</summary>
        private bool _offline;
        private Guid _current;
        /// <summary>The song of the last jump.</summary>
        public Guid Picked;
        /// <summary>A song that had been current before became it again.</summary>
        private bool _returned;
        public string Tag { get; }

        public World(int seed)
        {
            Tag = $"s{seed}";
            Random = new Random(seed);
            Provider = new FakeProvider(engine: Engine);
            Player = new PlayerController(Scheduler);
            Player.Register(Provider);
            Player.Register(new FakeProvider(ProviderId.SoundCloud, Engine));
            Player.AddChangeHandler(_ =>
            {
                Excused.UnionWith(Player.Queue.Where(e => Player.IsPassedOver(e.Uid)).Select(e => e.Uid));
                if (Player.CurrentEntry is not { } now || now.Uid == _current) return;
                _current = now.Uid;
                _returned |= !Reached.Add(now.Uid);
            });
            Player.IsOnline = () => Online;
            // (As in the app: a file that can't be played isn't a download any more.)
            Player.PlaysOffline = t => Downloaded.Contains(SongKey.Of(t)) && !(Engine.Loads.Any(l => l.TrackId == t.Id) && Engine.Broken.ContainsKey(t.Id));
            Player.Substitute = async (song, _) =>
            {
                await Task.Yield();
                if (!Online) throw new HttpRequestException("offline");
                return Copies.Contains(song.Id) ? Copy(song) : null;
            };
            // Some set YouTube Music's songs to play from elsewhere, always or with their own service as the fallback.
            if (!Chance(25)) return;
            Player.PlaysElsewhere = t => t.Provider == ProviderId.YouTubeMusic && !Player.PlaysOffline(t);
            var itself = Chance(50);
            Player.PlaysItself = _ => itself;
            if (Chance(70)) Player.StandInAhead = (song, _) => Player.Substitute(song, ProviderException.NotFound());
        }

        public static Track Copy(Track song) => new()
        {
            ProviderID = "copy-" + song.ProviderID, Provider = ProviderId.SoundCloud, Title = song.Title, Artists = song.Artists, Duration = song.Duration,
            Extra = new Dictionary<string, string> { ["substituteFor"] = song.Id, ["substituteFrom"] = song.Provider.RawValue(), ["substituteTitle"] = song.Title },
        };

        public int Pick(int n) => Random.Next(Math.Max(1, n));
        public bool Chance(int percent) => Pick(100) < percent;

        public void Dress(List<Track> songs, int broken)
        {
            foreach (var song in songs)
            {
                if (Chance(broken))
                {
                    Engine.Broken[song.Id] = Chance(80) ? ProviderException.NotFound() : ProviderException.Network("busy");
                    if (Chance(40)) Copies.Add(song.Id);
                    if (Chance(30)) Engine.Broken["soundcloud:copy-" + song.ProviderID] = ProviderException.Unplayable("no");
                }
                if (Chance(30)) Downloaded.Add(song.Id);
            }
        }

        public List<Track> Strangers()
        {
            _radios++;
            var songs = Enumerable.Range(0, 4).Select(i => new Track
            {
                ProviderID = $"{Tag}new{_radios}-{i}", Provider = ProviderId.YouTubeMusic, Title = $"Radio {Tag} {_radios} {i}", Artists = [new ArtistRef(null, $"R{_radios}-{i}")], Duration = 200,
            }).ToList();
            Dress(songs, 25);
            return songs;
        }

        public async Task Settle()
        {
            for (var n = 0; n < 4; n++)
            {
                await Player.SettleAsync();
                for (var i = 0; i < 40; i++) await Task.Yield();
            }
            Note();
        }

        public void Note()
        {
            foreach (var e in Player.Queue) SongOfEntry.TryAdd(e.Uid, SongKey.Of(e.Track));
        }

        /// <summary>The first entry before the current one that was never reached.</summary>
        public int? Unreached(string step, bool settled)
        {
            // (Previous that finds nothing to play returns to where it was, past what was queued meanwhile.)
            var moved = step.StartsWith("move", StringComparison.Ordinal) || (_returned && !(step.StartsWith("jump", StringComparison.Ordinal) && Player.CurrentEntry?.Uid == Picked));
            _returned = false;
            _offline |= !Online;
            var offline = _offline;
            if (settled) _offline = !Online;
            for (var i = 0; i < Player.CurrentIndex; i++)
            {
                var e = Player.Queue[i];
                if (Reached.Contains(e.Uid) || Excused.Contains(e.Uid)) continue;
                // (Failed: none of them played, and they aren't marked any more.)
                var cant = Player.State == PlaybackState.Failed || Engine.Broken.ContainsKey(e.Track.Id) || (offline && !Downloaded.Contains(SongKey.Of(e.Track)));
                if (!cant && !moved) return i;
                Excused.Add(e.Uid);
            }
            return null;
        }

        public string Picture() =>
            $"{Player.State} rep={Player.RepeatMode} shf={Player.ShuffleMode} on={Online} auto={Player.Autoplay} prep={Engine.LastPrepared.Id ?? "-"} wait={Player.IsWaitingForConnection} ["
            + string.Join(' ', Player.Queue.Select((e, i) => (i == Player.CurrentIndex ? ">" : "") + e.Track.ProviderID.Replace(Tag, "")
                + (PlaylistRepeat.PartOf(e) switch { PlaylistRepeat.Part.Pick => "*", PlaylistRepeat.Part.Listeners => "+", _ => "" })
                + (Player.IsPassedOver(e.Uid) ? "x" : Engine.Broken.ContainsKey(e.Track.Id) ? "!" : ""))) + "]";
    }

    private static string Act(World w)
    {
        var (p, e) = (w.Player, w.Engine);
        switch (w.Pick(100))
        {
            case < 14: p.Next(); return "next";
            case < 21: p.Previous(); return "previous";
            case < 25: p.BackOneEntry(); return "back";
            case < 38:
                if (p.State != PlaybackState.Playing) return "-";
                e.PlayUntil(Math.Min(200, e.CurrentTime + 40)); e.Finish(); return "finish";
            case < 44:
                // A transition goes into what is prepared.
                if (p.State != PlaybackState.Playing || e.LastPrepared.Id is not { } next || e.Broken.ContainsKey(next) || p.RepeatMode == RepeatMode.One) return "-";
                if (!w.Online && !w.Downloaded.Contains(next)) return "-"; // (Known: a song that comes in while there is no connection is cut off.)
                e.PlayUntil(Math.Min(200, e.CurrentTime + 40)); e.HandOff(5); return $"handOff {next}";
            case < 50:
            {
                if (p.Queue.Count == 0) return "-";
                var at = w.Pick(p.Queue.Count); var uid = p.Queue[at].Uid;
                w.MayBeGone.Add(uid); p.Remove(uid); return $"remove {at}";
            }
            case < 52:
                if (p.CurrentEntry is not { } current) return "-";
                w.MayBeGone.Add(current.Uid); p.Remove(current.Uid); return "remove current";
            case < 54:
            {
                var doomed = p.Queue.Where(_ => w.Chance(40)).Select(x => x.Uid).ToList();
                w.MayBeGone.UnionWith(doomed); p.Remove(doomed); return $"remove {doomed.Count}";
            }
            case < 59:
            {
                if (p.Queue.Count < 2) return "-";
                var (from, to) = (w.Pick(p.Queue.Count), w.Pick(p.Queue.Count + 1));
                p.Move([from], to); return $"move {from} {to}";
            }
            case < 65: p.RepeatMode = p.RepeatMode switch { RepeatMode.Off => RepeatMode.All, RepeatMode.All => RepeatMode.One, _ => RepeatMode.Off }; return $"repeat {p.RepeatMode}";
            case < 70: p.ShuffleMode = p.ShuffleMode switch { ShuffleMode.Off => ShuffleMode.On, ShuffleMode.On => ShuffleMode.Discover, _ => ShuffleMode.Off }; return $"shuffle {p.ShuffleMode}";
            case < 73: w.Online = !w.Online; p.ConnectionChanged(); return w.Online ? "online" : "offline";
            case < 76:
                if (p.State != PlaybackState.Playing || p.Current is not { } song) return "-";
                e.Broken[song.Id] = ProviderException.NotFound(); e.FailMidTrack("gone"); return "breaks midway";
            case < 79:
            {
                var seconds = new[] { 1.0, 5, 30, 60, 90, 1801 }[w.Pick(6)];
                w.Scheduler.Advance(seconds); return $"wait {seconds}";
            }
            case < 82: p.Pause(); return "pause";
            case < 86: p.Resume(); return "resume";
            case < 88:
            {
                if (p.Queue.Count == 0) return "-";
                var at = w.Pick(p.Queue.Count); w.Picked = p.Queue[at].Uid; p.Jump(w.Picked); return $"jump {at}";
            }
            case < 90:
            {
                var songs = MakeTracks(2, prefix: $"{w.Tag}q{w.Pick(9999)}-"); w.Dress(songs, 30);
                if (w.Chance(50)) { p.PlayNext(songs); return "play next 2"; }
                if (w.Chance(40)) { p.Append(songs, p.ListGeneration, w.Context); return "page of 2"; }
                p.AddToQueue(songs); return "add 2";
            }
            case 90: w.Cleared = p.ClearUpNext(); w.MayBeGone.UnionWith(w.Cleared?.Entries.Select(x => x.Uid) ?? []); return "clear";
            case 91: if (w.Cleared is { } c) p.RestoreUpNext(c); return "undo clear";
            case 92: p.SourcesChanged(); return "sources changed";
            case 93: if (w.Chance(50)) { p.SetSleepTimerEndOfTrack(); return "sleep at end of song"; } p.SetSleepTimerEndOfList(); return "sleep at end of list";
            case 94: p.Autoplay = !p.Autoplay; return $"autoplay {p.Autoplay}";
            case 95: p.Restore(p.Snapshot()); return "restart app";
            case 96:
            {
                if (p.Queue.Count == 0) return "-";
                var entry = p.Queue[w.Pick(p.Queue.Count)];
                var own = entry.PlaysFor ?? entry.Track;
                if (own.Extra.ContainsKey("substituteFor")) return "-";
                p.ChooseCopy(World.Copy(own), own); return "choose copy";
            }
            case 97: foreach (var id in e.Broken.Keys.Where(_ => w.Chance(30)).ToList()) e.Broken.Remove(id); return "some play again";
            case 98: p.Seek(w.Pick(200)); return "seek";
            default: e.PlayUntil(Math.Min(199, e.CurrentTime + 10)); return "play 10 s";
        }
    }

    /// <summary>What comes after the current song.</summary>
    private static string? Next(PlayerController p) =>
        typeof(PlayerController).GetMethod("NextIndex", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(p, [p.RepeatMode == RepeatMode.All]) is int n && n != p.CurrentIndex ? p.Queue[n].Track.Id : null;

    private static string? Check(World w, string step, bool settled, QueueEntry? was, string? prepared, int loads, int prepares)
    {
        var (p, q) = (w.Player, w.Player.Queue);
        if (p.CurrentIndex is { } at && (at < 0 || at >= q.Count)) return $"index {at} of {q.Count}";
        if (p.CurrentIndex is null && q.Count > 0) return $"no current song in a queue of {q.Count}";
        if (q.Select(e => e.Uid).Distinct().Count() != q.Count) return "an entry twice";
        foreach (var e in q) if (w.SongOfEntry[e.Uid] != SongKey.Of(e.Track)) return "entry changed its song";
        if (w.Unreached(step, settled) is { } early) return $"never reached at {early}, before the current song";
        var gone = w.Expected.Except(q.Select(e => e.Uid)).Except(w.MayBeGone).Count();
        if (gone > 0) return $"{gone} own songs lost";
        if (p.RepeatsPlaylist)
        {
            for (var i = 0; i < q.Count; i++)
                if (i != p.CurrentIndex && PlaylistRepeat.PartOf(q[i]) == PlaylistRepeat.Part.Pick) return $"stranger at {i} in a playlist that repeats";
            if (p.CurrentEntry is { } now && PlaylistRepeat.PartOf(now) == PlaylistRepeat.Part.Pick && now.Uid != was?.Uid) return "a stranger began in a playlist that repeats";
        }
        if (w.Engine.Loads.Count - loads > 12) return $"{w.Engine.Loads.Count - loads} loads in one step";
        if (w.Engine.Prepares - prepares > 60) return $"{w.Engine.Prepares - prepares} prepares in one step";
        if (!settled) return null;
        if (p.State == PlaybackState.Loading && !p.IsWaitingForConnection) return "stuck loading";
        if (p.State == PlaybackState.Playing)
        {
            if (w.Engine.Loaded != p.Current?.Id) return $"plays {w.Engine.Loaded ?? "nothing"}, shows {p.Current?.Id ?? "nothing"}";
            if (w.Engine.LastPrepared.Id is { } next && p.RepeatMode != RepeatMode.One && next != Next(p)) return $"prepared {next}, next is {Next(p) ?? "nothing"}";
        }
        if (step.StartsWith("handOff", StringComparison.Ordinal) && p.CurrentIndex is not null && prepared != p.Current?.Id && p.SleepTimer.Kind == SleepTimerKind.Off) return $"went into {prepared ?? "-"}, plays {p.Current?.Id ?? "-"}";
        return null;
    }

    [GeneratedRegex(@"(youtubeMusic|soundcloud):\S+|[0-9]+")] private static partial Regex Changing();

    private static int Env(string name, int or) => int.TryParse(Environment.GetEnvironmentVariable(name), out var n) ? n : or;

    [Fact]
    public void RandomSteps() => OnMain(async () =>
    {
        int runs = Env("FUZZ_RUNS", 300), length = Env("FUZZ_STEPS", 60), first = Env("FUZZ_SEED", 1);
        var kinds = new Dictionary<string, (int Count, string Example)>();
        var (steps, repeated, passed) = (0, 0, 0);
        var began = DateTime.UtcNow;
        for (var seed = first; seed < first + runs && (DateTime.UtcNow - began).TotalSeconds < Env("FUZZ_SECONDS", 60); seed++)
        {
            var w = new World(seed);
            var songs = MakeTracks(3 + w.Pick(8), prefix: w.Tag + "t");
            w.Dress(songs, new[] { 0, 20, 40, 100 }[w.Pick(4)]);
            w.Player.Autoplay = w.Chance(70);
            w.Player.RepeatMode = new[] { RepeatMode.Off, RepeatMode.All, RepeatMode.All, RepeatMode.One }[w.Pick(4)];
            w.Provider.RadioResult = w.Strangers();
            var (at, shuffled) = (w.Pick(songs.Count), w.Chance(40));
            w.Context = w.Chance(80) ? List : null;
            w.Player.Play(songs, at, shuffled, w.Context);
            await w.Settle();
            w.Expected = [.. w.Player.Queue.Where(e => PlaylistRepeat.PartOf(e) != PlaylistRepeat.Part.Pick).Select(e => e.Uid)];
            w.Steps.Add("start: " + w.Picture());
            for (var n = 0; n < length; n++)
            {
                w.Provider.RadioResult = w.Strangers();
                var (was, prepared, loads, prepares) = (w.Player.CurrentEntry, w.Engine.LastPrepared.Id, w.Engine.Loads.Count, w.Engine.Prepares);
                var step = Act(w);
                // Now and then the next command comes while songs load or copies are looked for.
                var hurried = w.Chance(30);
                if (hurried) { for (var i = w.Pick(6); i > 0; i--) await Task.Yield(); w.Note(); } else await w.Settle();
                steps++;
                if (w.Player.RepeatsPlaylist) repeated++;
                if (w.Player.Queue.Any(e => w.Player.IsPassedOver(e.Uid))) passed++;
                w.Steps.Add($"{step}{(hurried ? "…" : "")}: {w.Picture()}");
                if (Check(w, step, !hurried, was, prepared, loads, prepares) is not { } wrong) continue;
                var kind = Changing().Replace(wrong, "#");
                var example = $"seed {seed}: {wrong}\n   " + string.Join("\n   ", w.Steps.TakeLast(6));
                var known = kinds.GetValueOrDefault(kind);
                kinds[kind] = (known.Count + 1, known.Example is { } e && e.Length <= example.Length ? e : example);
                break;
            }
        }
        output.WriteLine($"fuzz: {steps} steps, {repeated} in a playlist that repeats, {passed} with a song passed over, {(DateTime.UtcNow - began).TotalSeconds:0} s");
        foreach (var (kind, found) in kinds.OrderByDescending(k => k.Value.Count)) output.WriteLine($"FUND {found.Count}x {kind}\n   {found.Example}");
        Assert.Empty(kinds);
    });
}
