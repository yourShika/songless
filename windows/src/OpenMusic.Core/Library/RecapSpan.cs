using System.Globalization;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessLogic/RecapSpan.swift, with the same cases in Fixtures/recap-spans.json.

public enum RecapKind { Week, Month, Year }

/// <summary>The stretch a Recap tells about: a year, a month, or a week from Monday to Sunday (in every region). A date
/// on the calendar and not a moment, so one that was closed stays closed in another time zone.</summary>
/// <param name="First">Its first day: 1 January, the first of the month, or the week's Monday.</param>
public sealed record RecapSpan(RecapKind Kind, DateOnly First)
{
    public static RecapSpan Year(int year) => new(RecapKind.Year, new DateOnly(year, 1, 1));

    /// <summary>"2026", "2026-11", "2026-11-30".</summary>
    public string Id => First.ToString(Kind switch { RecapKind.Year => "yyyy", RecapKind.Month => "yyyy-MM", _ => "yyyy-MM-dd" }, CultureInfo.InvariantCulture);

    public static RecapSpan? Parse(string id)
    {
        foreach (var (kind, format) in new[] { (RecapKind.Year, "yyyy"), (RecapKind.Month, "yyyy-MM"), (RecapKind.Week, "yyyy-MM-dd") })
        {
            if (id.Length == format.Length && DateOnly.TryParseExact(id, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                return kind != RecapKind.Week || date.DayOfWeek == DayOfWeek.Monday ? new RecapSpan(kind, date) : null;
        }
        return null;
    }

    /// <summary>The stretch <paramref name="now"/> lies in.</summary>
    public static RecapSpan Current(RecapKind kind, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        var today = Today(now, zone);
        return kind switch
        {
            RecapKind.Year => Year(today.Year),
            RecapKind.Month => new RecapSpan(kind, new DateOnly(today.Year, today.Month, 1)),
            _ => new RecapSpan(kind, today.AddDays(-DayOfWeekFromMonday(today))),
        };
    }

    /// <summary>The last one that is over.</summary>
    public static RecapSpan Last(RecapKind kind, DateTimeOffset now, TimeZoneInfo? zone = null) => Current(kind, now, zone).Moved(-1);

    public RecapSpan Moved(int steps) => this with
    {
        First = Kind switch { RecapKind.Year => First.AddYears(steps), RecapKind.Month => First.AddMonths(steps), _ => First.AddDays(7 * steps) },
    };

    /// <summary>The last day that belongs to it.</summary>
    public DateOnly LastDay => Moved(1).First.AddDays(-1);

    /// <summary>Midnight on its first day, where the listener is now.</summary>
    public DateTimeOffset Start(TimeZoneInfo? zone = null) => ListeningStats.LocalMidnight(First.ToDateTime(TimeOnly.MinValue), zone ?? TimeZoneInfo.Local);

    /// <summary>The midnight after its last day.</summary>
    public DateTimeOffset End(TimeZoneInfo? zone = null) => Moved(1).Start(zone);

    private static DateOnly Today(DateTimeOffset now, TimeZoneInfo? zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone ?? TimeZoneInfo.Local).DateTime);

    private static int DayOfWeekFromMonday(DateOnly date) => ((int)date.DayOfWeek + 6) % 7;

    // MARK: Which ones there are

    /// <summary>Fewer plays than this say nothing about a stretch (the year keeps its ten).</summary>
    public int LeastPlays => Kind == RecapKind.Week ? 5 : 10;

    private int PlayCount(IReadOnlyList<PlayLog.Play> plays, TimeZoneInfo? zone)
    {
        var (from, to) = Between(plays, Start(zone), End(zone));
        return to - from;
    }

    /// <summary>Where the plays from <paramref name="start"/> up to <paramref name="end"/> are in a log that is oldest first.</summary>
    internal static (int From, int To) Between(IReadOnlyList<PlayLog.Play> plays, DateTimeOffset start, DateTimeOffset end)
    {
        var from = FirstNotBefore(plays, start);
        return (from, Math.Max(from, FirstNotBefore(plays, end)));
    }

    private static int FirstNotBefore(IReadOnlyList<PlayLog.Play> plays, DateTimeOffset date)
    {
        int low = 0, high = plays.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (plays[middle].At < date) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    /// <summary>The ones that are over and have enough plays, newest first.</summary>
    /// <param name="plays">Oldest first.</param>
    public static IReadOnlyList<RecapSpan> Past(RecapKind kind, IReadOnlyList<PlayLog.Play> plays, DateTimeOffset now, TimeZoneInfo? zone = null, int limit = 12)
    {
        var found = new List<RecapSpan>();
        if (plays.Count == 0) return found;
        var span = Last(kind, now, zone);
        // Two years of weeks: a play with a wrong date long ago doesn't make it count through centuries.
        for (var i = 0; i < 104 && found.Count < limit && span.End(zone) > plays[0].At; i++, span = span.Moved(-1))
            if (span.PlayCount(plays, zone) >= span.LeastPlays) found.Add(span);
        return found;
    }

    /// <summary>The year's Recap Home offers: in December this year's, in January the last one's, until it is closed. Only
    /// with enough plays in it.</summary>
    public static RecapSpan? DueYear(IReadOnlyList<PlayLog.Play> plays, IReadOnlyCollection<string> closed, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        var today = Today(now, zone);
        if (today.Month is not (12 or 1)) return null;
        var span = Year(today.Month == 12 ? today.Year : today.Year - 1);
        return !closed.Contains(span.Id) && span.PlayCount(plays, zone) >= span.LeastPlays ? span : null;
    }

    /// <summary>The Recap Home offers: the last month in the first week of a month, the last week from Monday to Wednesday,
    /// until it is closed. Only with enough plays.</summary>
    public static RecapSpan? Due(IReadOnlyList<PlayLog.Play> plays, IReadOnlyCollection<string> closed, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        var today = Today(now, zone);
        var month = Last(RecapKind.Month, now, zone);
        if (today.Day <= 7 && !closed.Contains(month.Id) && month.PlayCount(plays, zone) >= month.LeastPlays) return month;
        var week = Last(RecapKind.Week, now, zone);
        return DayOfWeekFromMonday(today) < 3 && !closed.Contains(week.Id) && week.PlayCount(plays, zone) >= week.LeastPlays ? week : null;
    }
}

/// <summary>A Recap's pages. The year has them all, as ever; a week and a month are shorter and leave out what little
/// listening can't fill.</summary>
/// <remarks>FirstSong and OnRepeat (a year's first song, the song played most on one day) only come in a <see cref="RecapMix"/>.</remarks>
public enum RecapPage { Intro, Minutes, Services, TopArtist, Artists, TopSong, Songs, Clock, Discoveries, Months, Days, Summary, FirstSong, OnRepeat }

/// <summary>A year's song played most often on one day, with that day.</summary>
public sealed record SongOnRepeat(Track Track, DateOnly Day, int Plays);

/// <summary>What a Recap shows: the numbers of its stretch, and for a week or a month its days and how it compares.</summary>
public sealed class RecapNumbers
{
    public RecapSpan Span { get; }
    public ListeningStats Stats { get; }
    /// <summary>Minutes for each day of a week or a month; empty for a year.</summary>
    public IReadOnlyList<int> Days { get; } = [];
    /// <summary>Minutes in the week or month before; null for a year, and when nothing was played then.</summary>
    public int? MinutesBefore { get; }
    /// <summary>The log goes back further than the stretch, so it knows what was new in it.</summary>
    public bool KnowsWhatIsNew { get; }
    /// <summary>A year's first song; null for a week or a month.</summary>
    public Track? FirstSong { get; }
    /// <summary>For a year, the song played most often on one day (at least <see cref="RecapMix.RepeatPlays"/> times; the
    /// first of the day and song that tie).</summary>
    public SongOnRepeat? OnRepeat { get; }

    /// <param name="plays">Oldest first.</param>
    public RecapNumbers(RecapSpan span, IReadOnlyList<PlayLog.Play> plays, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        Span = span;
        DateTimeOffset start = span.Start(zone), end = span.End(zone);
        KnowsWhatIsNew = plays.Count > 0 && plays[0].At < start;
        if (span.Kind == RecapKind.Year)
        {
            Stats = ListeningStats.Year(span.First.Year, plays, zone);
            var (first, last) = RecapSpan.Between(plays, start, end);
            if (first < last) FirstSong = plays[first].Track;
            var counts = new Dictionary<(string, DateOnly), int>();
            for (var i = first; i < last; i++)
            {
                var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(plays[i].At, zone).DateTime);
                var count = counts[(plays[i].Track.Id, day)] = counts.GetValueOrDefault((plays[i].Track.Id, day)) + 1;
                if (count > (OnRepeat?.Plays ?? 0)) OnRepeat = new(plays[i].Track, day, count);
            }
            if (OnRepeat is { Plays: < RecapMix.RepeatPlays }) OnRepeat = null;
            return;
        }
        Stats = new ListeningStats(plays, start, end, zone, DayOfWeek.Monday);
        var seconds = new double[span.LastDay.DayNumber - span.First.DayNumber + 1];
        var (from, to) = RecapSpan.Between(plays, start, end);
        for (var i = from; i < to; i++)
        {
            var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(plays[i].At, zone).DateTime).DayNumber - span.First.DayNumber;
            if (day >= 0 && day < seconds.Length) seconds[day] += plays[i].Seconds;
        }
        Days = [.. seconds.Select(s => (int)(s / 60))];
        var (before, _) = RecapSpan.Between(plays, span.Moved(-1).Start(zone), start);
        double secondsBefore = 0;
        for (var i = before; i < from; i++) secondsBefore += plays[i].Seconds;
        MinutesBefore = secondsBefore >= 60 ? (int)(secondsBefore / 60) : null;
    }

    /// <summary>The day with the most minutes (0 is the first; the first of several).</summary>
    public int? BestDay
    {
        get
        {
            var most = Days.Count == 0 ? 0 : Days.Max();
            return most > 0 ? Days.ToList().IndexOf(most) : null;
        }
    }

    public IReadOnlyList<RecapPage> Pages
    {
        get
        {
            List<RecapPage> pages = [RecapPage.Intro, RecapPage.Minutes];
            if (Span.Kind == RecapKind.Year)
            {
                if (Stats.Services.Count > 0) pages.Add(RecapPage.Services);
                if (Stats.TopArtists.Count > 0) pages.AddRange([RecapPage.TopArtist, RecapPage.Artists]);
                if (Stats.TopSongs.Count > 0) pages.AddRange([RecapPage.TopSong, RecapPage.Songs]);
                pages.AddRange([RecapPage.Clock, RecapPage.Discoveries]);
                if (Stats.Months.Count(m => m > 0) >= 2) pages.Add(RecapPage.Months);
                pages.Add(RecapPage.Summary);
                return pages;
            }
            if (Days.Count(d => d > 0) >= 2) pages.Add(RecapPage.Days);
            if (Stats.Services.Count >= 2) pages.Add(RecapPage.Services);
            if (Stats.TopArtists.Count > 0) pages.Add(RecapPage.TopArtist);
            if (Stats.TopArtists.Count >= 3) pages.Add(RecapPage.Artists);
            if (Stats.TopSongs is [{ Plays: >= 2 }, ..]) pages.Add(RecapPage.TopSong);
            if (Stats.TopSongs.Count >= 3) pages.Add(RecapPage.Songs);
            if (Span.Kind == RecapKind.Month) pages.Add(RecapPage.Clock);
            if (KnowsWhatIsNew && Stats.Discoveries > 0) pages.Add(RecapPage.Discoveries);
            pages.Add(RecapPage.Summary);
            return pages;
        }
    }
}
