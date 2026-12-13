namespace OpenMusic.Core;

// Port of Sources/SonglessLogic/Flow/FlowOrder.swift; both run Fixtures/flow-order.json.

/// <summary>Sort for Flow: an order of a playlist in which one song goes over into the next well. Worked out from what
/// Flow has measured; nothing is fetched here.</summary>
public static class FlowOrder
{
    /// <summary>What counts about one song.</summary>
    /// <param name="Artist">Somebody else's song than the one before is nicer to hear.</param>
    /// <param name="Start">The tempo at its start (only beats Flow trusts), null: no steady beat.</param>
    /// <param name="End">The tempo at its end.</param>
    /// <param name="StartEnergy">How loud it starts, 0…1.</param>
    /// <param name="EndEnergy">How loud it ends, 0…1.</param>
    /// <param name="Key">0…11 C to B major, 12…23 C to B minor. Null: not known.</param>
    /// <param name="IsMeasured">False: Flow hasn't heard this song yet, and nothing else here says anything.</param>
    public sealed record Song(string Artist, double? Start = null, double? End = null, double StartEnergy = 0, double EndEnergy = 0, int? Key = null, bool IsMeasured = true)
    {
        public static Song Of(string artist, FlowInfo? info)
        {
            var intro = info?.Intro is { IsTrusted: true } i ? i.Bpm : (double?)null;
            var tail = info?.Tail is { IsTrusted: true } t ? t.Bpm : (double?)null;
            return new Song(artist, intro ?? tail, tail ?? intro, Energy(info?.Intro), Energy(info?.Tail), IsMeasured: info is not null);
        }

        private static double Energy(BeatGrid? grid)
        {
            if (grid is null || grid.Energy.Length == 0) return 0;
            var sum = 0.0f;
            foreach (var value in grid.Energy) sum += value;
            return Math.Clamp((double)sum / grid.Energy.Length, 0, 1);
        }
    }

    /// <param name="Order">Places in the list as it was, in the new order.</param>
    /// <param name="Before">Transitions on the beat before…</param>
    /// <param name="After">… and after, of <paramref name="Transitions"/>.</param>
    /// <param name="Unmeasured">Songs Flow hasn't measured. They go last, as they were among each other.</param>
    public sealed record Result(IReadOnlyList<int> Order, int Before, int After, int Transitions, IReadOnlyList<int> Unmeasured)
    {
        public bool IsSame => Order.Select((place, i) => place == i).All(same => same);
    }

    /// <summary>The new order: from each song to the one that fits best, then songs moved as long as that gets
    /// better.</summary>
    /// <param name="keepsStart">The first song stays the first.</param>
    public static Result Arrange(IReadOnlyList<Song> songs, bool keepsStart)
    {
        var all = Enumerable.Range(0, songs.Count).ToList();
        var unmeasured = all.Where(i => !songs[i].IsMeasured).ToList();
        var left = all.Where(i => songs[i].IsMeasured && !(keepsStart && i == 0)).ToList();
        var order = new List<int>(songs.Count);
        if (keepsStart && songs.Count > 0) order.Add(0);
        else if (left.Count > 0)
        {
            // A quiet song to begin with: the one that starts with the least energy, the slower one of two.
            var start = left.OrderBy(i => Steps(songs[i].StartEnergy)).ThenBy(i => songs[i].Start ?? 0).ThenBy(i => i).First();
            order.Add(start);
            left.Remove(start);
        }
        var facts = songs.Select(s => new Facts(s)).ToArray();
        while (left.Count > 0 && order.Count > 0)
        {
            var (best, least) = (0, int.MaxValue);
            for (var i = 0; i < left.Count; i++)
                if (Cost(facts[order[^1]], facts[left[i]]) is var cost && cost < least) (best, least) = (i, cost);
            order.Add(left[best]);
            left.RemoveAt(best);
        }
        Improve(order, facts, keepsStart ? 1 : 0);
        order.AddRange(unmeasured.Where(i => !(keepsStart && i == 0)));
        return new Result(order, OnBeat(all, facts), OnBeat(order, facts), Math.Max(0, songs.Count - 1), unmeasured);
    }

    private static int Steps(double energy) => (int)Math.Round(energy * 1000, MidpointRounding.AwayFromZero);

    private sealed class Facts(Song song)
    {
        public readonly string Artist = song.Artist;
        /// <summary>log2 of the tempo; NaN: none.</summary>
        public readonly double Start = song.Start is > 0 and var s ? Math.Log2(s) : double.NaN;
        public readonly double End = song.End is > 0 and var e ? Math.Log2(e) : double.NaN;
        public readonly double StartEnergy = song.StartEnergy;
        public readonly double EndEnergy = song.EndEnergy;
        public readonly int? Key = song.Key;
    }

    /// <summary>How far apart two tempos are (log2, with its sign), one counted in halves or doubles when that is closer, as
    /// <see cref="FlowPlanner"/> does. NaN: one has no beat.</summary>
    private static double Distance(Facts a, Facts b)
    {
        var d = a.End - b.Start;
        var best = d;
        if (Math.Abs(d - 1) < Math.Abs(best)) best = d - 1;
        if (Math.Abs(d + 1) < Math.Abs(best)) best = d + 1;
        return best;
    }

    /// <summary>Whether Flow would play this transition on the beat (<see cref="FlowPlanner.MaxBend"/>).</summary>
    private static bool IsOnBeat(double distance) => Math.Abs(Math.Pow(2, distance) - 1) <= FlowPlanner.MaxBend;

    private static int OnBeat(List<int> order, Facts[] facts)
    {
        var count = 0;
        for (var i = 1; i < order.Count; i++)
            if (IsOnBeat(Distance(facts[order[i - 1]], facts[order[i]]))) count++;
        return count;
    }

    /// <summary>What a transition costs, in whole numbers so that both apps pick the same:
    /// <list type="bullet">
    /// <item>tempo: 12 for each percent or so, 2000 more when the beats can't be matched, 2500 without a beat on one side</item>
    /// <item>energy: up to 2000 for quiet into loud or loud into quiet</item>
    /// <item>the same artist again: 1200; a key that clashes: 600</item>
    /// </list></summary>
    private static int Cost(Facts a, Facts b)
    {
        var distance = Distance(a, b);
        var cost = double.IsNaN(distance) ? 2500 : Math.Abs(distance) * 8000 + (IsOnBeat(distance) ? 0 : 2000);
        cost += Math.Min(2000, Math.Abs(a.EndEnergy - b.StartEnergy) * 6000);
        if (a.Artist.Length > 0 && a.Artist == b.Artist) cost += 1200;
        if (a.Key is { } x && b.Key is { } y && !Fit(x, y)) cost += 600;
        return (int)Math.Round(cost, MidpointRounding.AwayFromZero);
    }

    /// <summary>Keys that sound well one after the other: the same, its relative minor or major, a fifth up or down.</summary>
    internal static bool Fit(int a, int b)
    {
        static (int Wheel, bool Minor) Place(int key)
        {
            var minor = key >= 12;
            // A minor key sits where its relative major does, three semitones up.
            var major = minor ? (key - 12 + 3) % 12 : key % 12;
            return (major * 7 % 12, minor);
        }
        var (x, y) = (Place(a), Place(b));
        var apart = Math.Min((x.Wheel - y.Wheel + 12) % 12, (y.Wheel - x.Wheel + 12) % 12);
        return x.Minor == y.Minor ? apart <= 1 : apart == 0;
    }

    /// <summary>Takes a song out and puts it where it costs less, while that helps. Long lists skip it: it grows with the
    /// square, and the first pass already found neighbors for nearly all of them.</summary>
    private static void Improve(List<int> order, Facts[] facts, int first)
    {
        if (order.Count is <= 2 or > 600) return;
        int Link(int a, int b) => a < 0 || b < 0 ? 0 : Cost(facts[a], facts[b]);
        for (var pass = 0; pass < 4; pass++)
        {
            var moved = false;
            for (var i = first; i < order.Count; i++)
            {
                var (song, before, after) = (order[i], i > 0 ? order[i - 1] : -1, i + 1 < order.Count ? order[i + 1] : -1);
                var gain = Link(before, song) + Link(song, after) - Link(before, after);
                if (gain <= 0) continue;
                var rest = order.ToList();
                rest.RemoveAt(i);
                var (best, least) = (i, gain);
                for (var j = first; j <= rest.Count; j++)
                {
                    if (j == i) continue;
                    var (left, right) = (j > 0 ? rest[j - 1] : -1, j < rest.Count ? rest[j] : -1);
                    var loss = Link(left, song) + Link(song, right) - Link(left, right);
                    if (loss < least) (best, least) = (j, loss);
                }
                if (best == i) continue;
                rest.Insert(best, song);
                order.Clear();
                order.AddRange(rest);
                moved = true;
            }
            if (!moved) return;
        }
    }
}
