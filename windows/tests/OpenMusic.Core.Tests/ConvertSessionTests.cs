using OpenMusic.Core.Library;
using OpenMusic.Core.Mock;
using OpenMusic.Core.Support;
using static OpenMusic.Core.Support.SongMatching;

namespace OpenMusic.Core.Tests;

/// <summary>Convert Playlist's verdicts (the same cases as Tests/SonglessLogicTests/SongMatchingTests.swift).</summary>
public class SongMatchingRankTests
{
    private static Track Song(string title, string artist = "", double? duration = null, ProviderId provider = ProviderId.YouTubeMusic,
        string? id = null, bool playable = true, Dictionary<string, string>? extra = null) => new()
    {
        ProviderID = id ?? $"{title}|{artist}|{duration}", Provider = provider, Title = title, Artists = artist.Length == 0 ? [] : [new ArtistRef(null, artist)],
        Duration = duration, IsPlayable = playable, Extra = extra ?? [],
    };

    private static readonly Track Krzyz = Song("Krzyż", "Kaśka Sochacka", 200, ProviderId.Spotify);

    [Fact]
    public void RankIsConfidentOnlyWithoutADoubtfulRunnerUp()
    {
        var exact = Song("Krzyż", "Kaśka Sochacka", 200, id: "exact");
        // The single and the album copy of the same recording (3 s apart): no doubt.
        var sure = Rank([Song("Krzyż", "Kaśka Sochacka", 203, id: "album"), exact], Krzyz);
        Assert.Equal(Confidence.Confident, sure.Confidence);
        Assert.Equal("exact", sure.Ranked[0].Track.ProviderID);
        // Another cut close behind: ask.
        Assert.Equal(Confidence.Unsure, Rank([exact, Song("Krzyż", "Kaśka Sochacka", 205, id: "cut")], Krzyz).Confidence);
        // Only a live take: offered, not taken.
        Assert.Equal(Confidence.Unsure, Rank([Song("Krzyż (Live)", "Kaśka Sochacka", 201)], Krzyz).Confidence);
        // Nothing near.
        Assert.Equal(Confidence.NotFound, Rank([Song("Something Else", "Kaśka Sochacka", 200)], Krzyz).Confidence);
        Assert.Equal(Confidence.NotFound, Rank([], Krzyz).Confidence);
    }

    [Fact]
    public void RankDropsUnplayableAndRepeatedCandidatesAndPutsProtectedOnesLower()
    {
        var exact = Song("Krzyż", "Kaśka Sochacka", 200, id: "exact");
        var ranked = Rank([Song("Krzyż", "Kaśka Sochacka", 200, id: "blocked", playable: false), exact, exact], Krzyz).Ranked;
        Assert.Equal("exact", Assert.Single(ranked).Track.ProviderID);
        // A protected copy (plays only through a stand-in) gives way to a slightly worse free one.
        var locked = Song("Krzyż", "Kaśka Sochacka", 200, id: "protected", extra: new() { ["protected"] = "1" });
        Assert.Equal("free", Rank([locked, Song("Krzyż", "Kaśka Sochacka", 204, id: "free")], Krzyz).Ranked[0].Track.ProviderID);
    }

    [Fact]
    public void QueryKeepsTheSpellingAndTheVersion()
    {
        Assert.Equal("Don't Stop Me Now Queen", Query(Song("Don't Stop Me Now - 2011 Remaster", "Queen")));
        Assert.Equal("Get Lucky live Daft Punk", Query(Song("Get Lucky (Live at Wembley)", "Daft Punk")));
        Assert.Equal("Instrumental Piece", Query(Song("Instrumental Piece")));
    }
}

/// <summary>Converting a playlist: matching, remembered choices, and going on with one that broke off.</summary>
public class ConvertSessionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "songless-convert-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (DirectoryNotFoundException) { }
    }

    private static Track Song(string id, string title, string artist, double? duration, ProviderId provider) => new()
    {
        ProviderID = id, Provider = provider, Title = title, Artists = [new ArtistRef(null, artist)], Duration = duration,
    };

    private static Track Spot(int i) => Song($"s{i}", $"Song {i}", "Artist", 200, ProviderId.Spotify);
    private static Track Yt(int i) => Song($"y{i}", $"Song {i}", "Artist", 200, ProviderId.YouTubeMusic);

    private static PlaylistWriteAccount Account(IMusicProvider p) => new(p.AuthStatus.Account?.Id, p.Session);

    /// <summary>A session whose songs are all remembered, so nothing is searched for.</summary>
    private async Task<(ConvertSession Session, MockProvider Target, ConvertJobs Jobs)> Matched(int count)
    {
        var memory = new ConvertMemory(null);
        memory.Remember(Enumerable.Range(0, count).Select(i => (Spot(i), (Track?)Yt(i))), ProviderId.YouTubeMusic);
        var target = new MockProvider(ProviderId.YouTubeMusic);
        var jobs = new ConvertJobs(Path.Combine(_dir, "convert-pending.json"));
        var session = new ConvertSession("Mine", "spotify:pl", [.. Enumerable.Range(0, count).Select(Spot)], target, memory, jobs);
        await session.MatchAsync();
        return (session, target, jobs);
    }

    [Fact]
    public async Task MatchingSortsSongsBySure()
    {
        var target = new FakeProvider
        {
            SearchResult = new SearchResults { Tracks = [Yt(1), Song("live", "Song 2 (Live)", "Artist", 200, ProviderId.YouTubeMusic)] },
        };
        var own = Yt(9);
        var session = new ConvertSession("Mine", "x", [Spot(1), Spot(2), Song("s3", "Elsewhere", "Nobody", 100, ProviderId.Spotify), own], target, new ConvertMemory(null), new ConvertJobs(null));
        var seen = new List<int>();

        await session.MatchAsync(n => { lock (seen) seen.Add(n); });

        Assert.Equal([1, 2, 3, 4], seen.Order());
        Assert.Equal([Confidence.Confident, Confidence.Unsure, Confidence.NotFound, Confidence.Confident], session.Rows.Select(r => r.Confidence));
        Assert.Equal("y1", session.Rows[0].Choice?.ProviderID);
        Assert.Equal("live", session.Rows[1].Choice?.ProviderID);
        Assert.Null(session.Rows[2].Choice);
        // A song already on the target stays as it is.
        Assert.Same(own, session.Rows[3].Choice);
        Assert.Equal(3, session.Included.Count);
        Assert.Equal("s3", Assert.Single(session.LeftOut).ProviderID);
    }

    [Fact]
    public async Task AFailedSearchIsNotNothingFound()
    {
        var target = new FakeProvider { RefuseSearches = 1 };
        var session = new ConvertSession("Mine", "x", [Spot(1)], target, new ConvertMemory(null), new ConvertJobs(null), delay: (_, _) => Task.CompletedTask);
        await session.MatchAsync();
        // Refused once ("too many requests"): asked again after a wait.
        Assert.False(session.Rows[0].Failed);

        target.RefuseSearches = 99;
        session = new ConvertSession("Mine", "x", [Spot(1)], target, new ConvertMemory(null), new ConvertJobs(null), delay: (_, _) => Task.CompletedTask);
        await session.MatchAsync();
        Assert.True(session.Rows[0].Failed);
        Assert.Equal(Confidence.NotFound, session.Rows[0].Confidence);
    }

    [Fact]
    public async Task ChoicesAreRememberedAndReadAgain()
    {
        var path = Path.Combine(_dir, "convert-choices.json");
        var target = new MockProvider(ProviderId.YouTubeMusic);
        var first = new ConvertSession("Mine", "x", [Spot(1), Spot(2), Spot(3)], target, new ConvertMemory(path), new ConvertJobs(null));
        first.Choose(first.Rows[0], Yt(1));
        first.Choose(first.Rows[1], Yt(2));
        first.SetSkipped(first.Rows[1], true);
        first.Remember();

        var memory = new ConvertMemory(path);
        Assert.Equal(2, memory.Count);
        Assert.Null(memory.Choice(Spot(3), ProviderId.YouTubeMusic));
        Assert.Null(memory.Choice(Spot(1), ProviderId.SoundCloud));
        var again = new ConvertSession("Mine", "x", [Spot(1), Spot(2)], target, memory, new ConvertJobs(null));
        await again.MatchAsync();
        Assert.True(again.Rows.All(r => r.Remembered));
        Assert.Equal("y1", again.Rows[0].Choice?.ProviderID);
        Assert.True(again.Rows[1].Skipped);
        // The iPhone's format: "<song>><service>", no song for a skipped one.
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal("y1", json["spotify:s1>youtubeMusic"]!["track"]!["providerID"]!.GetValue<string>());
        Assert.Null(json["spotify:s2>youtubeMusic"]!["track"]);
    }

    [Fact]
    public void TheMemoryKeepsTheNewestChoices()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var memory = new ConvertMemory(null, clock: () => now);
        memory.Remember([(Spot(-1), Yt(-1))], ProviderId.YouTubeMusic);
        now = now.AddDays(1);
        memory.Remember(Enumerable.Range(0, ConvertMemory.Limit).Select(i => (Spot(i), (Track?)Yt(i))), ProviderId.YouTubeMusic);
        Assert.Equal(ConvertMemory.Limit, memory.Count);
        Assert.Null(memory.Choice(Spot(-1), ProviderId.YouTubeMusic));
    }

    [Fact]
    public async Task SongsFromOtherServicesOnlyGoIntoASonglessPlaylist()
    {
        var (session, _, _) = await Matched(3);
        session.Choose(session.Rows[1], Song("sc", "Song 1", "Artist", 200, ProviderId.SoundCloud));
        Assert.Equal(1, session.ForeignCount);
        Assert.Equal(["y0", "y2"], session.Included.Select(t => t.ProviderID));
        Assert.Equal("s1", Assert.Single(session.LeftOut).ProviderID);
        session.SaveAsMix = true;
        Assert.Equal(["y0", "sc", "y2"], session.Included.Select(t => t.ProviderID));
    }

    [Fact]
    public async Task ABrokenConversionGoesOnInTheSamePlaylist()
    {
        var (session, target, jobs) = await Matched(120);
        var adds = 0;
        target.PlaylistEditGate = kind => kind == "add" && ++adds == 2 ? throw ProviderException.Network("gone") : Task.CompletedTask;

        await Assert.ThrowsAsync<ProviderException>(() => session.CreateAsync(Account(target), null));

        Assert.False(session.IsCreating);
        var job = session.Job!;
        Assert.Equal((50, 120), (job.Done, job.Total));
        Assert.Equal(50, session.Rows.Count(r => r.Added));
        // Read back after a restart.
        var saved = Assert.Single(new ConvertJobs(Path.Combine(_dir, "convert-pending.json")).All);
        Assert.Equal((job.Id, 50, 120, job.PlaylistId, "Mine"), (saved.Id, saved.Done, saved.Total, saved.PlaylistId, saved.Title));
        Assert.Equal(job.Id, jobs.For("spotify:pl", ProviderId.YouTubeMusic)?.Id);
        Assert.Null(jobs.For("spotify:other", ProviderId.YouTubeMusic));
        Assert.Null(jobs.For("spotify:pl", ProviderId.Spotify));

        // A song that is in the playlist stays; another can still change.
        session.SetSkipped(session.Rows[0], true);
        session.SetSkipped(session.Rows[60], true);
        var count = target.Catalog.Playlists.Count;
        var done = await session.CreateAsync(Account(target), null);

        Assert.Equal(119, done.Done);
        Assert.Equal(count, target.Catalog.Playlists.Count);
        Assert.Equal(Enumerable.Range(0, 120).Where(i => i != 60).Select(i => $"y{i}"), target.Catalog.PlaylistTracks[done.PlaylistId].Select(t => t.ProviderID));
        Assert.Null(session.Job);
        Assert.Empty(jobs.All);
    }

    [Fact]
    public async Task ABatchThatArrivedAnywayIsNotAddedTwice()
    {
        var (session, target, _) = await Matched(120);
        // The service took the first batch, but its answer got lost.
        target.AddFailure = (50, ProviderException.Network("timeout"));
        await Assert.ThrowsAsync<ProviderException>(() => session.CreateAsync(Account(target), null));
        Assert.Equal(0, session.Job!.Done);

        var done = await session.CreateAsync(Account(target), null);

        Assert.Equal(Enumerable.Range(0, 120).Select(i => $"y{i}"), target.Catalog.PlaylistTracks[done.PlaylistId].Select(t => t.ProviderID));
    }

    [Fact]
    public async Task AnUnfinishedPlaylistCanBeDeleted()
    {
        var (session, target, jobs) = await Matched(60);
        target.AddFailure = (0, ProviderException.Network("gone"));
        await Assert.ThrowsAsync<ProviderException>(() => session.CreateAsync(Account(target), null));
        var id = session.Job!.PlaylistId;

        await session.DiscardAsync(Account(target));

        Assert.Null(target.Catalog.Playlist(id));
        Assert.Null(session.Job);
        Assert.Empty(jobs.All);
        // One that is gone on the service already is forgotten as well.
        var gone = new ConvertJob(Guid.NewGuid(), "x", ProviderId.YouTubeMusic, "nowhere", "Gone", [Yt(1)], 0, DateTimeOffset.UtcNow);
        jobs.Save(gone);
        await jobs.DeleteAsync(gone, target, Account(target));
        Assert.Empty(jobs.All);
        // And creating starts from nothing.
        Assert.Equal(60, (await session.CreateAsync(Account(target), null)).Done);
    }

    [Fact]
    public async Task AJobFinishedElsewhereIsNotGoneOnWith()
    {
        var (session, target, jobs) = await Matched(60);
        target.AddFailure = (0, ProviderException.Network("gone"));
        await Assert.ThrowsAsync<ProviderException>(() => session.CreateAsync(Account(target), null));
        var job = session.Job!;
        jobs.Removed += session.CheckJob;
        var gate = new TaskCompletionSource();
        target.PlaylistEditGate = _ => gate.Task;
        var fill = jobs.FillAsync(job, target, Account(target), resumes: true);

        // Only one at a time adds its songs.
        Assert.True(jobs.IsFilling(job.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => jobs.FillAsync(job, target, Account(target), resumes: true));
        gate.SetResult();
        await fill;

        Assert.False(jobs.IsFilling(job.Id));
        Assert.Null(session.Job);
        Assert.Equal(60, target.Catalog.PlaylistTracks[job.PlaylistId].Count);
    }

    [Fact]
    public void OldConversionsAreForgotten()
    {
        var path = Path.Combine(_dir, "convert-pending.json");
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        new ConvertJobs(path, clock: () => now).Save(new ConvertJob(Guid.NewGuid(), "x", ProviderId.Spotify, "p", "Mine", [Spot(1), Spot(2)], 1, now));
        Assert.Equal(1, Assert.Single(new ConvertJobs(path, clock: () => now.AddDays(29)).All).Done);
        Assert.Empty(new ConvertJobs(path, clock: () => now.AddDays(31)).All);
    }
}
