using OpenMusic.Core.Library;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>Stats and the Recap (ListeningStats in iOS PlayLog.swift), Private Session (PrivateSession.swift) and
/// Search › Your Music (YourMusicSearch.swift).</summary>
public class ListeningStatsTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    private static Track Song(string id, string artist, ProviderId provider = ProviderId.YouTubeMusic, string? title = null) => new()
    {
        ProviderID = id, Provider = provider, Title = title ?? id.ToUpperInvariant(), Artists = [new ArtistRef(null, artist)],
        Artwork = Artwork.FromUrl(new Uri($"https://example.com/{id}.jpg")),
    };

    private static PlayLog.Play Play(Track track, int year, int month, int day, int hour, double seconds = 180) =>
        new() { Track = track, At = new DateTimeOffset(year, month, day, hour, 0, 0, TimeSpan.Zero), Seconds = seconds };

    private static readonly Track A1 = Song("a1", "Alpha"), A2 = Song("a2", "alpha"), B1 = Song("b1", "Beta", ProviderId.Spotify),
        C1 = Song("c1", "Gamma", ProviderId.SoundCloud);

    private static List<PlayLog.Play> Log() =>
    [
        Play(C1, 2025, 12, 30, 9),            // last year: C1 isn't a discovery in 2026
        Play(A1, 2026, 1, 5, 23, 240),
        Play(A1, 2026, 1, 6, 23, 240),
        Play(A2, 2026, 1, 7, 22, 120),
        Play(B1, 2026, 1, 7, 23, 300),
        Play(A1, 2026, 3, 1, 8, 240),
        Play(C1, 2026, 3, 2, 23, 60),
        Play(B1, 2026, 3, 9, 23, 300),
    ];

    [Fact]
    public void CountsAYearAsTheIPhoneDoes()
    {
        var stats = ListeningStats.Year(2026, Log(), Utc, DayOfWeek.Monday);
        Assert.Equal(7, stats.Plays);
        Assert.Equal((240 * 3 + 120 + 300 * 2 + 60) / 60, stats.Minutes);
        Assert.Equal(4, stats.Songs);
        // Artists by their first artist, the name compared without case: "Alpha" and "alpha" are one.
        Assert.Equal(3, stats.Artists);
        Assert.Equal("Alpha", stats.TopArtists[0].Name);
        Assert.Equal(4, stats.TopArtists[0].Plays);
        Assert.Equal((240 * 3 + 120) / 60, stats.TopArtists[0].Minutes);
        Assert.Equal(A1.Artwork, stats.TopArtists[0].Artwork); // the artist's most played song's cover
        Assert.Equal(A1.Id, stats.TopSongs[0].Track.Id);
        Assert.Equal(3, stats.TopSongs[0].Plays);
        Assert.Equal([A1.Id, B1.Id, A2.Id, C1.Id], stats.TopSongs.Select(s => s.Track.Id)); // ties by title
        // Minutes per service, most first.
        Assert.Equal([ProviderId.YouTubeMusic, ProviderId.Spotify, ProviderId.SoundCloud], stats.Services.Select(s => s.Service));
        Assert.Equal(14, stats.Services[0].Minutes);
        Assert.Equal(5, stats.Hours[23]);
        Assert.Equal(1, stats.Hours[22]);
        Assert.Equal(1, stats.Hours[8]);
        Assert.Equal(ListenerKind.NightOwl, ListeningStats.Kind(stats.Hours));
        // 2026-01-05 is a Monday.
        Assert.Equal(3, stats.Weekdays[0]); // Jan 5, Mar 2 and Mar 9
        Assert.Equal(2, stats.Weekdays[2]);
        // Jan 7: 2 + 5 minutes.
        Assert.Equal(new DateTime(2026, 1, 7), stats.BusiestDay!.Date);
        Assert.Equal(7, stats.BusiestDay.Minutes);
        Assert.Equal(3, stats.Streak);
        Assert.Equal(3, stats.Discoveries);
        Assert.Equal(A1.Id, stats.FirstPlay!.Track.Id);
        Assert.Equal(4 + 4 + 2 + 5, stats.Months[0]);
        Assert.Equal(4 + 1 + 5, stats.Months[2]);
        Assert.Equal(0, ListeningStats.BestMonth(stats.Months));
    }

    [Fact]
    public void AnArtistsPageComesFromTheFirstPlayThatNamesIt()
    {
        // Some plays come without it (an upload, a playlist file).
        Track With(string id, string? artistId, ProviderId provider) => Song(id, "Alpha", provider) with { Artists = [new ArtistRef(artistId, "Alpha")] };
        var stats = ListeningStats.Year(2026,
        [
            Play(With("a", null, ProviderId.YouTubeMusic), 2026, 1, 5, 10),
            Play(With("b", "sp1", ProviderId.Spotify), 2026, 1, 6, 10),
            Play(With("c", "yt1", ProviderId.YouTubeMusic), 2026, 1, 7, 10),
        ], Utc, DayOfWeek.Monday);
        var artist = Assert.Single(stats.TopArtists);
        Assert.Equal(("sp1", ProviderId.Spotify, 3), (artist.ArtistId, artist.Provider, artist.Plays));
    }

    [Fact]
    public void TopSongsTieOnTitleAndStopAt25()
    {
        var log = Enumerable.Range(0, 30).Select(i => Play(Song($"s{i:00}", $"Artist {i}", title: $"Song {29 - i:00}"), 2026, 2, 1, 12)).ToList();
        var stats = ListeningStats.Year(2026, log, Utc);
        Assert.Equal(25, stats.TopSongs.Count);
        Assert.Equal("Song 00", stats.TopSongs[0].Track.Title);
        Assert.Equal(10, stats.TopArtists.Count);
        Assert.Equal(ListenerKind.Daytime, ListeningStats.Kind(stats.Hours));
    }

    [Fact]
    public void MonthsAddUpTheirSecondsBeforeMinutes()
    {
        // 100 plays of 2:59 in March, 60 of 4:00 in April: March has more (audit 2026-12-20, BUG-28; LibraryTests.swift).
        var log = Enumerable.Range(0, 100).Select(i => Play(A1, 2026, 3, 1 + i % 28, 8, 179))
            .Concat(Enumerable.Range(0, 60).Select(i => Play(B1, 2026, 4, 1 + i % 28, 8, 240))).ToList();
        var stats = ListeningStats.Year(2026, log, Utc);
        Assert.Equal(298, stats.Months[2]);
        Assert.Equal(240, stats.Months[3]);
        Assert.Equal(2, ListeningStats.BestMonth(stats.Months));
    }

    [Theory]
    [InlineData(2026, 10, 27, 2026, 10, 21, 2)] // the clocks went back on 25 October
    [InlineData(2026, 3, 31, 2026, 3, 25, 1)] // and forward on 29 March
    public void TheLastSevenDaysStartAtMidnightAcrossAChangeOfClocks(int y, int m, int d, int sy, int sm, int sd, int offset)
    {
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        var now = TimeZoneInfo.ConvertTime(new DateTimeOffset(y, m, d, 11, 0, 0, TimeSpan.Zero), berlin);
        var (start, _) = ListeningStats.Range(StatsPeriod.Week, now, berlin);
        Assert.Equal(new DateTimeOffset(sy, sm, sd, 0, 0, 0, TimeSpan.FromHours(offset)), start);
        Assert.Equal(TimeSpan.Zero, TimeZoneInfo.ConvertTime(start, berlin).TimeOfDay);
        Assert.Equal(TimeSpan.Zero, TimeZoneInfo.ConvertTime(ListeningStats.Range(StatsPeriod.Month, now, berlin).Start, berlin).TimeOfDay);
    }

    [Fact]
    public void PeriodsEndWithTodayAndRecapNeedsTenPlays()
    {
        var now = new DateTimeOffset(2026, 12, 11, 15, 0, 0, TimeSpan.Zero);
        var (start, end) = ListeningStats.Range(StatsPeriod.Week, now, Utc);
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 0, 0, 0, TimeSpan.Zero), end);
        Assert.Equal(end.AddDays(-7), start);
        Assert.Equal(end.AddDays(-30), ListeningStats.Range(StatsPeriod.Month, now, Utc).Start);
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), ListeningStats.Range(StatsPeriod.Year, now, Utc).Start);
        Assert.Equal(DateTimeOffset.MinValue, ListeningStats.Range(StatsPeriod.AllTime, now, Utc).Start);

        var log = Log();
        Assert.Empty(ListeningStats.RecapYears(log, Utc));
        log.AddRange(Enumerable.Range(0, 3).Select(i => Play(A1, 2026, 5, 1 + i, 7)));
        Assert.Equal([2026], ListeningStats.RecapYears(log, Utc));
        Assert.True(ListeningStats.Year(2024, log, Utc).IsEmpty);
        Assert.Equal(0, ListeningStats.Year(2024, log, Utc).Streak);
        Assert.Equal(ListenerKind.None, ListeningStats.Kind(new int[24]));
        Assert.Equal(ListenerKind.EarlyBird, ListeningStats.Kind([.. Enumerable.Range(0, 24).Select(h => h == 6 ? 3 : 1)]));
        Assert.Equal(ListenerKind.Evening, ListeningStats.Kind([.. Enumerable.Range(0, 24).Select(h => h == 19 ? 3 : 1)]));
    }

    [Fact]
    public void DaysAndHoursAreLocal()
    {
        // 23:30 UTC on Jan 1 is 00:30 on Jan 2 in Berlin.
        var berlin = TimeZoneInfo.CreateCustomTimeZone("Test+1", TimeSpan.FromHours(1), "Test+1", "Test+1");
        var log = new List<PlayLog.Play> { new() { Track = A1, At = new DateTimeOffset(2026, 1, 1, 23, 30, 0, TimeSpan.Zero), Seconds = 120 } };
        var stats = ListeningStats.Year(2026, log, berlin);
        Assert.Equal(1, stats.Hours[0]);
        Assert.Equal(new DateTime(2026, 1, 2), stats.BusiestDay!.Date);
    }
}

public class PrivateSessionTests
{
    private sealed class Clock
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 11, 20, 0, 0, TimeSpan.Zero);
    }

    [Fact]
    public void LengthsEndWhereTheIPhonesDo()
    {
        var clock = new Clock();
        var session = new PrivateSession(null, () => clock.Now, TimeZoneInfo.Utc);
        Assert.Equal(clock.Now.AddHours(1), session.End(PrivateSession.Length.Hour));
        Assert.Equal(clock.Now.AddHours(3), session.End(PrivateSession.Length.ThreeHours));
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 6, 0, 0, TimeSpan.Zero), session.End(PrivateSession.Length.UntilTomorrow));
        clock.Now = new DateTimeOffset(2026, 12, 12, 2, 0, 0, TimeSpan.Zero); // after midnight: this morning
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 6, 0, 0, TimeSpan.Zero), session.End(PrivateSession.Length.UntilTomorrow));
        Assert.Equal(PrivateSession.Forever, session.End(PrivateSession.Length.UntilOff));
    }

    [Fact]
    public void StartsStopsRunsOutAndRemembersTheTimes()
    {
        var path = Path.Combine(Path.GetTempPath(), $"private-{Guid.NewGuid():N}.json");
        try
        {
            var clock = new Clock();
            var start = clock.Now;
            var changes = 0;
            var session = new PrivateSession(path, () => clock.Now, TimeZoneInfo.Utc);
            session.Changed += () => changes++;
            Assert.False(session.IsOn);
            session.Start(PrivateSession.Length.Hour);
            Assert.True(session.IsOn);
            Assert.False(session.IsUntilOff);
            // Starting again while on stretches the same window.
            clock.Now = start.AddMinutes(10);
            session.Start(PrivateSession.Length.ThreeHours);
            Assert.Single(session.Windows);
            Assert.Equal(start.AddMinutes(10).AddHours(3), session.Until);

            // Saved with its end, and read back.
            var again = new PrivateSession(path, () => clock.Now, TimeZoneInfo.Utc);
            Assert.True(again.IsOn);
            Assert.Equal(session.Until, again.Until);

            // Running out: Refresh turns it off, the window stays.
            clock.Now = start.AddHours(4);
            Assert.False(session.IsOn);
            Assert.True(session.Refresh());
            Assert.Null(session.Until);
            Assert.False(session.Refresh());
            Assert.True(session.Covers(start.AddHours(1)));
            Assert.False(session.Covers(start.AddHours(3.5)));
            Assert.False(new PrivateSession(path, () => clock.Now, TimeZoneInfo.Utc).IsOn);

            // Until turned off, then turned off: the window ends now.
            session.Start(PrivateSession.Length.UntilOff);
            Assert.True(session.IsUntilOff);
            clock.Now = start.AddHours(5);
            session.Stop();
            Assert.False(session.IsOn);
            Assert.Equal(2, session.Windows.Count);
            Assert.Equal(start.AddHours(5), session.Windows[1].End);
            Assert.Equal(5, changes);

            // Still there when a listening history comes weeks later; forgotten after 400 days, at the next change.
            clock.Now = start.AddDays(40);
            session.Start(PrivateSession.Length.Hour);
            Assert.Equal(3, session.Windows.Count);
            Assert.True(session.Covers(start.AddHours(1)));
            clock.Now = start.AddDays(410);
            session.Start(PrivateSession.Length.Hour);
            Assert.Equal(2, session.Windows.Count);
            Assert.False(session.Covers(start.AddHours(1)));
            var reread = new PrivateSession(path, () => clock.Now, TimeZoneInfo.Utc);
            Assert.Equal(2, reread.Windows.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PrivatePlaysStayOutOfHistoryAndThePlayLog() => OnMain(async () =>
    {
        var player = new PlayerController(new ManualScheduler());
        var provider = new FakeProvider();
        player.Register(provider);
        player.Autoplay = false;
        var log = new PlayLog(null);
        player.OnTrackPlayed = log.Record;
        var tracks = MakeTracks(2, duration: 240);
        player.IsPrivate = true;
        player.Play(tracks);
        await player.SettleAsync();
        provider.Engine.PlayUntil(60);
        Assert.Empty(player.RecentlyPlayed);
        Assert.True(log.IsEmpty);
        // Turned off mid-song: the song already heard privately still doesn't count; the next one does.
        player.IsPrivate = false;
        provider.Engine.PlayUntil(120);
        Assert.Empty(player.RecentlyPlayed);
        player.Next();
        await player.SettleAsync();
        provider.Engine.PlayUntil(40);
        Assert.Equal([tracks[1].Id], player.RecentlyPlayed.Select(p => p.Track.Id));
        Assert.Equal([tracks[1].Id], log.Plays.Select(p => p.Track.Id));
    });
}

public class YourMusicTests
{
    private static Track Song(string id, string title, string artist, string? album = null) => new()
    {
        ProviderID = id, Provider = ProviderId.YouTubeMusic, Title = title, Artists = [new ArtistRef(null, artist)],
        Album = album is null ? null : new AlbumRef(null, album),
    };

    [Fact]
    public void EveryWordMustMatchCaseAndAccentsIgnored()
    {
        var words = YourMusicResults.Words("  beyonce   HALO ");
        Assert.Equal(["beyonce", "halo"], words);
        Assert.True(YourMusicResults.Matches(words, "Halo Beyoncé"));
        Assert.False(YourMusicResults.Matches(words, "Halo"));
        Assert.True(YourMusicResults.Matches(YourMusicResults.Words("lodz"), "Łódź Nights"));
        Assert.True(YourMusicResults.Matches(YourMusicResults.Words("ÜBER"), "uber alles"));
        Assert.False(YourMusicResults.Matches([], "anything"));
    }

    [Fact]
    public void FindsPlaylistsSavedThingsAndPlayedSongsInTheIPhonesOrder()
    {
        var inMix = Song("m1", "Night Drive", "Alpha");
        var liked = Song("l1", "Night Moves", "Beta");
        var playedOnce = Song("p1", "Night Shift", "Gamma");
        var playedThrice = Song("p2", "Night Fever", "Delta");
        var other = Song("o1", "Morning", "Night Owl Band");
        var mixes = new[]
        {
            new Mix { Id = Guid.NewGuid(), Title = "Night Mix", Tracks = [inMix] },
            new Mix { Id = Guid.NewGuid(), Title = "Morning Mix", Tracks = [] },
        };
        var t0 = DateTimeOffset.UtcNow;
        var plays = new List<PlayLog.Play>
        {
            new() { Track = playedOnce, At = t0, Seconds = 100 },
            new() { Track = playedThrice, At = t0.AddMinutes(5), Seconds = 100 },
            new() { Track = playedThrice, At = t0.AddMinutes(10), Seconds = 100 },
            new() { Track = playedThrice, At = t0.AddMinutes(15), Seconds = 100 },
            new() { Track = inMix, At = t0.AddMinutes(20), Seconds = 100 },
        };
        var saved = new List<MediaItem>
        {
            MediaItem.Of(liked),
            MediaItem.Of(new Playlist { ProviderID = "pl", Provider = ProviderId.Spotify, Title = "Night Bus", Owner = "me" }),
            MediaItem.Of(new Playlist { ProviderID = "pl2", Provider = ProviderId.Spotify, Title = "Gym" }),
            MediaItem.Of(new Album { ProviderID = "al", Provider = ProviderId.YouTubeMusic, Title = "After Dark", Artists = [new ArtistRef(null, "Night Club")] }),
            MediaItem.Of(new Artist { ProviderID = "ar", Provider = ProviderId.YouTubeMusic, Name = "Nightwish" }),
        };
        var history = new[] { new PlayedTrack(other, t0) };

        var results = YourMusicResults.Search("night", mixes, plays, history, saved);
        Assert.Equal(["Night Mix"], results.Mixes.Select(m => m.Title));
        // Playlist songs, then saved songs, then played songs (most played first), each once.
        Assert.Equal([inMix.Id, liked.Id, playedThrice.Id, playedOnce.Id, other.Id], results.Tracks.Select(t => t.Id));
        Assert.Equal(3, results.Items.Count);
        Assert.True(YourMusicResults.Search("   ", mixes, plays, history, saved).IsEmpty);
        Assert.True(YourMusicResults.Search("night zzz", mixes, plays, history, saved).IsEmpty);
    }

    [Fact]
    public void FindsDownloadsAndEveryLikedSongItIsGiven()
    {
        // BUG-18: Windows passed only the first page of liked songs and no downloads.
        var liked = Enumerable.Range(0, 143).Select(i => MediaItem.Of(Song($"l{i}", $"Liked {i:000}", "Beta"))).ToList();
        var download = Song("d1", "Offline Anthem", "Gamma");
        var results = YourMusicResults.Search("liked 142", [], [], [], liked, [download]);
        Assert.Equal(["l142"], results.Tracks.Select(t => t.ProviderID));
        Assert.Equal(["d1"], YourMusicResults.Search("offline", [], [], [], liked, [download]).Tracks.Select(t => t.ProviderID));
    }
}
