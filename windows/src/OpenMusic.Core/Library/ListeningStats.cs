namespace OpenMusic.Core.Library;

// Port of ListeningStats in Sources/SonglessLogic/PlayRecord.swift and the period and Recap rules of StatsPage.swift. The
// numbers must come out the same as on the iPhone for the same play log (both read the plays the hub shares).

/// <summary>The stretch History › Stats shows.</summary>
public enum StatsPeriod { Week, Month, Year, AllTime }

/// <summary>"Night Owl" and friends, from the hour most played (iOS <c>listenerKind</c>).</summary>
public enum ListenerKind { None, EarlyBird, Daytime, Evening, NightOwl }

/// <summary>Statistics for a stretch of time, worked out from the play log.</summary>
public sealed class ListeningStats
{
    public sealed record SongCount(Track Track, int Plays);

    /// <param name="Artwork">A cover from the artist's most played song (the closest thing to a photo the log has).</param>
    public sealed record ArtistCount(string Name, string? ArtistId, ProviderId Provider, int Plays, int Minutes, Artwork? Artwork);

    /// <param name="Date">The local day (midnight).</param>
    public sealed record Day(DateTime Date, int Minutes);

    public DateTimeOffset Start { get; }
    public DateTimeOffset End { get; }
    public int Plays { get; }
    public int Minutes { get; }
    public int Songs { get; }
    public int Artists { get; }
    /// <summary>The 25 most played songs, most first (ties by title).</summary>
    public IReadOnlyList<SongCount> TopSongs { get; }
    /// <summary>The 10 most played artists (by their first artist), most first (ties by name).</summary>
    public IReadOnlyList<ArtistCount> TopArtists { get; }
    /// <summary>Minutes per service, most first.</summary>
    public IReadOnlyList<(ProviderId Service, int Minutes)> Services { get; }
    /// <summary>Plays per hour of the day (0…23).</summary>
    public IReadOnlyList<int> Hours { get; }
    /// <summary>Plays per weekday, 0 = the first day of the week.</summary>
    public IReadOnlyList<int> Weekdays { get; }
    public Day? BusiestDay { get; }
    /// <summary>The most days in a row with at least one play.</summary>
    public int Streak { get; }
    public PlayLog.Play? FirstPlay { get; }
    /// <summary>Songs first heard in this stretch (not in the log before it).</summary>
    public int Discoveries { get; }
    /// <summary>Minutes per month (12 values, January first).</summary>
    public IReadOnlyList<int> Months { get; }

    public bool IsEmpty => Plays == 0;

    /// <param name="plays">The play log, oldest first.</param>
    /// <param name="zone">The listener's time zone (days, hours, months); the PC's own by default.</param>
    /// <param name="firstDay">The first day of the week (index 0 of <see cref="Weekdays"/>).</param>
    public ListeningStats(IReadOnlyList<PlayLog.Play> plays, DateTimeOffset start, DateTimeOffset end, TimeZoneInfo? zone = null, DayOfWeek? firstDay = null)
    {
        zone ??= TimeZoneInfo.Local;
        var first = firstDay ?? System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        Start = start;
        End = end;
        var inRange = plays.Where(p => p.At >= start && p.At < end).ToList();
        Plays = inRange.Count;
        Minutes = (int)(inRange.Sum(p => p.Seconds) / 60);
        Songs = inRange.Select(p => p.Track.Id).Distinct().Count();

        var songPlays = new Dictionary<string, (Track Track, int Plays)>();
        foreach (var p in inRange)
            songPlays[p.Track.Id] = songPlays.TryGetValue(p.Track.Id, out var s) ? (s.Track, s.Plays + 1) : (p.Track, 1);
        TopSongs = songPlays.Values
            .OrderByDescending(s => s.Plays).ThenBy(s => s.Track.Title, StringComparer.Ordinal)
            .Take(25).Select(s => new SongCount(s.Track, s.Plays)).ToList();

        var artistPlays = new Dictionary<string, ArtistTally>();
        foreach (var p in inRange)
        {
            if (p.Track.Artists.FirstOrDefault() is not { } artist) continue;
            var key = artist.Name.ToLowerInvariant();
            if (!artistPlays.TryGetValue(key, out var tally)) artistPlays[key] = tally = new ArtistTally(artist.Name, artist.Id, p.Track.Provider);
            // The first play that names the artist's page; some plays come without it.
            if (tally.Id is null && artist.Id is not null) (tally.Id, tally.Provider) = (artist.Id, p.Track.Provider);
            tally.Plays++;
            tally.Seconds += p.Seconds;
            tally.Songs[p.Track.Id] = tally.Songs.TryGetValue(p.Track.Id, out var song) ? (song.Track, song.Plays + 1) : (p.Track, 1);
        }
        Artists = artistPlays.Count;
        TopArtists = artistPlays.Values
            .OrderByDescending(a => a.Plays).ThenBy(a => a.Name, StringComparer.Ordinal)
            .Take(10)
            .Select(a => new ArtistCount(a.Name, a.Id, a.Provider, a.Plays, (int)(a.Seconds / 60),
                a.Songs.Values.Aggregate((best, next) => next.Plays > best.Plays ? next : best).Track.Artwork))
            .ToList();

        var perService = new Dictionary<ProviderId, double>();
        foreach (var p in inRange) perService[p.Track.Provider] = perService.GetValueOrDefault(p.Track.Provider) + p.Seconds;
        Services = perService.Select(e => (e.Key, (int)(e.Value / 60))).OrderByDescending(e => e.Item2).ToList();

        var hours = new int[24];
        var weekdays = new int[7];
        var months = new int[12];
        var perDay = new Dictionary<DateTime, double>();
        var monthSeconds = new double[12];
        foreach (var p in inRange)
        {
            var local = TimeZoneInfo.ConvertTime(p.At, zone).DateTime;
            hours[local.Hour]++;
            weekdays[((int)local.DayOfWeek - (int)first + 7) % 7]++;
            perDay[local.Date] = perDay.GetValueOrDefault(local.Date) + p.Seconds;
            monthSeconds[local.Month - 1] += p.Seconds;
        }
        Hours = hours;
        Weekdays = weekdays;
        // Seconds added up first, minutes at the end: cut per play, up to a minute of each went missing
        // (audit 2026-12-20, BUG-28).
        for (var m = 0; m < 12; m++) months[m] = (int)(monthSeconds[m] / 60);
        Months = months;
        if (perDay.Count > 0)
        {
            var busiest = perDay.Aggregate((most, next) => next.Value > most.Value ? next : most);
            BusiestDay = new Day(busiest.Key, (int)(busiest.Value / 60));
        }

        var days = perDay.Keys.Order().ToList();
        int best = days.Count == 0 ? 0 : 1, run = 1;
        for (var i = 1; i < days.Count; i++)
        {
            if (days[i - 1].AddDays(1) == days[i])
            {
                run++;
                best = Math.Max(best, run);
            }
            else
            {
                run = 1;
            }
        }
        Streak = best;
        FirstPlay = inRange.FirstOrDefault();
        var before = plays.Where(p => p.At < start).Select(p => p.Track.Id).ToHashSet();
        Discoveries = inRange.Select(p => p.Track.Id).Distinct().Count(id => !before.Contains(id));
    }

    private sealed class ArtistTally(string name, string? id, ProviderId provider)
    {
        public string Name { get; } = name;
        public string? Id { get; set; } = id;
        public ProviderId Provider { get; set; } = provider;
        public int Plays { get; set; }
        public double Seconds { get; set; }
        public Dictionary<string, (Track Track, int Plays)> Songs { get; } = [];
    }

    /// <summary>A calendar year (local time), for the Recap.</summary>
    public static ListeningStats Year(int year, IReadOnlyList<PlayLog.Play> plays, TimeZoneInfo? zone = null, DayOfWeek? firstDay = null)
    {
        zone ??= TimeZoneInfo.Local;
        return new ListeningStats(plays, LocalMidnight(new DateTime(year, 1, 1), zone), LocalMidnight(new DateTime(year + 1, 1, 1), zone), zone, firstDay);
    }

    /// <summary>History › Stats' stretch: the last 7 or 30 days up to the end of today, this calendar year, or all time.</summary>
    public static ListeningStats For(StatsPeriod period, IReadOnlyList<PlayLog.Play> plays, DateTimeOffset now, TimeZoneInfo? zone = null, DayOfWeek? firstDay = null)
    {
        var (start, end) = Range(period, now, zone);
        return new ListeningStats(plays, start, end, zone, firstDay);
    }

    public static (DateTimeOffset Start, DateTimeOffset End) Range(StatsPeriod period, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        var end = LocalMidnight(today.AddDays(1), zone);
        var start = period switch
        {
            // Calendar days, as on the iPhone: across a change of clocks the range still starts at midnight (audit
            // 2026-12-20, BUG-28).
            StatsPeriod.Week => LocalMidnight(today.AddDays(-6), zone),
            StatsPeriod.Month => LocalMidnight(today.AddDays(-29), zone),
            StatsPeriod.Year => LocalMidnight(new DateTime(today.Year, 1, 1), zone),
            _ => DateTimeOffset.MinValue,
        };
        return (start, end);
    }

    /// <summary>Years with enough listening for a Recap (at least 10 plays), newest first.</summary>
    public static IReadOnlyList<int> RecapYears(IReadOnlyList<PlayLog.Play> plays, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        return plays.GroupBy(p => TimeZoneInfo.ConvertTime(p.At, zone).Year)
            .Where(g => g.Count() >= 10).Select(g => g.Key).OrderDescending().ToList();
    }

    /// <summary>The hour most played (the first such hour), or null with no plays.</summary>
    public static int? PeakHour(IReadOnlyList<int> hours)
    {
        if (hours.Count == 0) return null;
        var peak = 0;
        for (var h = 1; h < hours.Count; h++)
            if (hours[h] > hours[peak]) peak = h;
        return hours[peak] > 0 ? peak : null;
    }

    public static ListenerKind Kind(IReadOnlyList<int> hours) => PeakHour(hours) switch
    {
        null => ListenerKind.None,
        >= 5 and < 10 => ListenerKind.EarlyBird,
        >= 10 and < 17 => ListenerKind.Daytime,
        >= 17 and < 22 => ListenerKind.Evening,
        _ => ListenerKind.NightOwl,
    };

    /// <summary>The month with the most minutes (0 = January; the first such month).</summary>
    public static int BestMonth(IReadOnlyList<int> months)
    {
        var best = 0;
        for (var m = 1; m < months.Count; m++)
            if (months[m] > months[best]) best = m;
        return best;
    }

    internal static DateTimeOffset LocalMidnight(DateTime date, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified);
        // A midnight that doesn't exist (a DST jump at 0:00) is taken an hour later.
        if (zone.IsInvalidTime(local)) local = local.AddHours(1);
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }
}
