namespace OpenMusic.Core.Library;

/// <summary>"A Year Ago Today" (Home › For You): the songs played on this day a year ago, most played first. With fewer
/// than three that day, the days around it (three either side). Null when the play log has none there (Swift
/// <c>YearAgo</c>).</summary>
public static class YearAgo
{
    /// <param name="Day">The day a year ago (its midnight, in the zone asked with).</param>
    /// <param name="Around">The days around it, not that day alone.</param>
    public sealed record Result(IReadOnlyList<Track> Songs, DateTimeOffset Day, bool Around);

    public const int AroundDays = 3, Enough = 3;

    public static Result? Songs(IReadOnlyList<PlayLog.Play> log, DateTimeOffset now, TimeZoneInfo? zone = null, int limit = 30)
    {
        zone ??= TimeZoneInfo.Local;
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var then = local.Date.AddYears(-1);
        DateTimeOffset At(DateTime day) => new(day, zone.GetUtcOffset(day));
        var (start, end) = (At(then), At(then.AddDays(1)));
        var day = Ranked(log, start, end, limit);
        if (day.Count >= Enough) return new Result(day, start, false);
        var wide = Ranked(log, At(then.AddDays(-AroundDays)), At(then.AddDays(1 + AroundDays)), limit);
        if (wide.Count > day.Count) return new Result(wide, start, true);
        return day.Count == 0 ? null : new Result(day, start, false);
    }

    /// <summary>Played in [from, to): each song once, most plays first, then the one heard first.</summary>
    private static List<Track> Ranked(IReadOnlyList<PlayLog.Play> log, DateTimeOffset from, DateTimeOffset to, int limit)
    {
        var counts = new Dictionary<string, (Track Track, int Plays, DateTimeOffset First)>();
        foreach (var play in log)
        {
            if (play.At < from || play.At >= to) continue;
            counts[play.Track.Id] = counts.TryGetValue(play.Track.Id, out var known)
                ? (known.Track, known.Plays + 1, play.At < known.First ? play.At : known.First)
                : (play.Track, 1, play.At);
        }
        return [.. counts.Values.OrderByDescending(c => c.Plays).ThenBy(c => c.First).Take(limit).Select(c => c.Track)];
    }
}
