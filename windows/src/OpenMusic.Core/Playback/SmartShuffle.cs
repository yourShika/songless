namespace OpenMusic.Core;

/// <summary>
/// Shuffle that sounds less random by accident (Swift <c>SmartShuffle</c>): the same artist not twice in a row when
/// another can come between, songs heard in the last days further back, and of the next few that may come, the one
/// closest in tempo to the song before (half or double the tempo counts as close).
/// </summary>
public static class SmartShuffle
{
    /// <summary>How long a song counts as just heard; heard now it comes this much later (a share of the list).</summary>
    public const double RecentDays = 7, RecentWeight = 0.5;
    /// <summary>For each place: up to this many candidates with another artist, among the next ones in random order.</summary>
    public const int Choices = 3, LookAhead = 12;

    public static List<T> Order<T>(IReadOnlyList<T> items, Func<T, string?> artist, Func<T, DateTimeOffset?> lastPlayed,
        Func<T, double?> tempo, DateTimeOffset now, Random random)
    {
        // Each song a random place, one heard lately further back (the more lately, the further).
        var left = items.Select(item => (Item: item, Key: random.NextDouble() + Recency(lastPlayed(item), now) * RecentWeight))
            .OrderBy(p => p.Key).Select(p => p.Item).ToList();
        var result = new List<T>(items.Count);
        string? lastArtist = null;
        double? lastTempo = null;
        var picks = new List<int>(Choices);
        while (left.Count > 0)
        {
            picks.Clear();
            for (var i = 0; i < left.Count && i < LookAhead && picks.Count < Choices; i++)
                if (lastArtist is null || Fold(artist(left[i])) != lastArtist) picks.Add(i);
            var at = picks.Count == 0 ? 0 : picks[0];
            if (lastTempo is { } before)
            {
                var best = double.MaxValue;
                foreach (var i in picks)
                    if (tempo(left[i]) is { } bpm && Distance(before, bpm) < best) (best, at) = (Distance(before, bpm), i);
            }
            var next = left[at];
            left.RemoveAt(at);
            result.Add(next);
            lastArtist = Fold(artist(next));
            lastTempo = tempo(next);
        }
        return result;
    }

    /// <summary>1 heard just now, 0 a week ago or never.</summary>
    public static double Recency(DateTimeOffset? played, DateTimeOffset now) =>
        played is { } at ? Math.Clamp(1 - (now - at).TotalDays / RecentDays, 0, 1) : 0;

    /// <summary>Beats a minute apart; half or double the tempo is near.</summary>
    public static double Distance(double a, double b) => Math.Min(Math.Abs(a - b), Math.Min(Math.Abs(a - 2 * b), Math.Abs(2 * a - b)));

    private static string Fold(string? name) => (name ?? "").Trim().ToLowerInvariant();
}
