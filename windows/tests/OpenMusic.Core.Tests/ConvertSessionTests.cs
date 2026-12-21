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

    [Theory]
    [InlineData("Daft Punk - Get Lucky", "Daft Punk", "Get Lucky")]
    [InlineData("Daft Punk - Get Lucky", "DaftPunkVEVO", "Get Lucky")]
    [InlineData("Daft Punk - Get Lucky", "Daft Punk - Topic", "Get Lucky")]
    [InlineData("Daft Punk – Get Lucky (Official Audio)", "daft punk", "Get Lucky (Official Audio)")]
    [InlineData("Daft Punk feat. Pharrell Williams - Get Lucky", "Daft Punk", "Get Lucky")]
    [InlineData("Oasis - Live Forever", "Oasis", "Live Forever")]
    [InlineData("Prince - 1999", "Prince", "1999")]
    // A note about the recording is no name, also when the song is called like the artist.
    [InlineData("Iron Maiden - Live", "Iron Maiden", "Iron Maiden - Live")]
    [InlineData("Iron Maiden - Live at Donington", "Iron Maiden", "Iron Maiden - Live at Donington")]
    [InlineData("Bad Company - 2015 Remaster", "Bad Company", "Bad Company - 2015 Remaster")]
    [InlineData("Black Sabbath - Single Version", "Black Sabbath", "Black Sabbath - Single Version")]
    // Nobody called that: the title stays.
    [InlineData("Get Lucky - Live", "Daft Punk", "Get Lucky - Live")]
    [InlineData("RAZEGOD - Goodnight", "some channel", "RAZEGOD - Goodnight")]
    public void OwnNameLeavesOutTheArtistInFront(string title, string artist, string name) =>
        Assert.Equal(name, OwnName(title, [new ArtistRef(null, artist)]));

    [Theory]
    [InlineData("Daft Punk")]
    [InlineData("DaftPunkVEVO")]
    public void AnUploadTitledWithItsArtistIsFound(string channel)
    {
        var upload = Song("Daft Punk - Get Lucky", channel, 248);
        Assert.Equal($"Get Lucky {channel}", Query(upload));
        var ranked = Rank([Song("Get Lucky", "Daft Punk", 248, ProviderId.Spotify), Song("One More Time", "Daft Punk", 320, ProviderId.Spotify)], upload);
        Assert.Equal("Get Lucky", ranked.Ranked[0].Track.Title);
        Assert.True(ranked.Ranked[0].Score.TitleMatches);
        Assert.NotEqual(Confidence.NotFound, ranked.Confidence);
        if (channel == "Daft Punk") Assert.Equal(Confidence.Confident, ranked.Confidence);
        // A live take of it is still another recording.
        Assert.Equal(Confidence.Unsure, Rank([Song("Get Lucky (Live)", "Daft Punk", 248, ProviderId.Spotify)], Song("Daft Punk - Get Lucky", "Daft Punk", 248)).Confidence);
        // The other way round: the upload stands for the song.
        Assert.Equal(Confidence.Confident, Rank([upload], Song("Get Lucky", "Daft Punk", 248, ProviderId.Spotify)).Confidence);
    }

    [Fact]
    public void AReuploadOfAnotherArtistIsOfferedNotTaken()
    {
        var upload = Song("RAZEGOD - Goodnight", "some channel", 130);
        Assert.Equal(Confidence.Unsure, Rank([Song("Goodnight", "RAZEGOD", 130, ProviderId.Spotify)], upload).Confidence);
        // Nothing found by what stands before the dash: the whole title is searched for.
        Assert.Equal("some channel RAZEGOD - Goodnight", SecondQuery(upload, nothingFound: true));
        Assert.Equal("razegod some channel", SecondQuery(upload, nothingFound: false));
        Assert.Equal("don t stop me now queen", SecondQuery(Song("Don't Stop Me Now - 2011 Remaster", "Queen"), nothingFound: true));
        Assert.Equal("get lucky daft punk", SecondQuery(Song("Daft Punk - Get Lucky (Live)", "Daft Punk"), nothingFound: true));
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

    // MARK: A create whose answer got lost (audit 2026-12-20, BUG-29)

    [Fact]
    public async Task ACreateWhoseAnswerGotLostLeavesOnePlaylist()
    {
        var (session, target, _) = await Matched(3);
        var lost = true;
        target.PlaylistEditGate = async kind =>
        {
            if (kind != "create" || !lost) return;
            lost = false;
            // The service makes it, and the answer doesn't come back.
            await target.CreatePlaylistAsync("Mine", null);
            throw ProviderException.Network("timeout");
        };
        await session.CreateAsync(Account(target), null);
        var made = Assert.Single(target.Catalog.Playlists, p => p.Title == "Mine");
        Assert.Equal(3, target.Catalog.PlaylistTracks[made.ProviderID].Count);
    }

    [Fact]
    public async Task OfflineAfterALostAnswerTheNextTryTakesThatPlaylist()
    {
        var (session, target, _) = await Matched(2);
        var lost = true;
        target.PlaylistEditGate = async kind =>
        {
            if (kind != "create" || !lost) return;
            lost = false;
            await target.CreatePlaylistAsync("Mine", null);
            // Gone at once: looking for it fails too.
            target.LibraryFailure = ProviderException.Network("offline");
            throw ProviderException.Network("timeout");
        };
        await Assert.ThrowsAsync<ProviderException>(() => session.CreateAsync(Account(target), null));
        target.LibraryFailure = null;
        await session.CreateAsync(Account(target), null);
        var made = Assert.Single(target.Catalog.Playlists, p => p.Title == "Mine");
        Assert.Equal(2, target.Catalog.PlaylistTracks[made.ProviderID].Count);
    }

    [Fact]
    public async Task AnEmptyPlaylistOfTheNameFromBeforeIsNotTaken()
    {
        var (session, target, _) = await Matched(1);
        var old = await target.CreatePlaylistAsync("Mine", null);
        var fails = true;
        // Nothing made, the answer is an error: the listener's own empty "Mine" stays as it is.
        target.PlaylistEditGate = kind => kind == "create" && fails ? throw ProviderException.Network("timeout") : Task.CompletedTask;
        await Assert.ThrowsAsync<ProviderException>(() => session.CreateAsync(Account(target), null));
        fails = false;
        await session.CreateAsync(Account(target), null);
        Assert.Equal(2, target.Catalog.Playlists.Count(p => p.Title == "Mine"));
        Assert.Empty(target.Catalog.PlaylistTracks.GetValueOrDefault(old.ProviderID) ?? []);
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
        Assert.Equal(job.Id, jobs.For("spotify:pl", ProviderId.YouTubeMusic, null)?.Id);
        Assert.Null(jobs.For("spotify:other", ProviderId.YouTubeMusic, null));
        Assert.Null(jobs.For("spotify:pl", ProviderId.Spotify, null));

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

    private static IEnumerable<string> Ids(IEnumerable<int> numbers) => numbers.Select(i => $"y{i}");
    private static IEnumerable<string> In(MockProvider target, string playlist) => target.Catalog.PlaylistTracks[playlist].Select(t => t.ProviderID);

    [Fact]
    public async Task SongsTheListenerAddedMeanwhileDontCountAsConverted()
    {
        var (session, target, jobs) = await Matched(120);
        var adds = 0;
        target.PlaylistEditGate = kind => kind == "add" && ++adds == 2 ? throw ProviderException.Network("gone") : Task.CompletedTask;
        await Assert.ThrowsAsync<ProviderException>(() => session.CreateAsync(Account(target), null));
        var job = session.Job!;
        target.Catalog.Append([.. Enumerable.Range(500, 5).Select(Yt)], job.PlaylistId);

        // Convert asked for again, after a restart.
        var later = new ConvertJobs(Path.Combine(_dir, "convert-pending.json"));
        var saved = later.For("spotify:pl", ProviderId.YouTubeMusic, null)!;
        Assert.Equal((50, 50), (saved.Done, saved.Sending));
        await later.FillAsync(saved, target, Account(target), resumes: true);

        Assert.Equal(Ids([.. Enumerable.Range(0, 50), .. Enumerable.Range(500, 5), .. Enumerable.Range(50, 70)]), In(target, job.PlaylistId));
        Assert.Empty(later.All);
    }

    [Fact]
    public async Task ChoicesChangedAfterABatchArrivedUnnoticed()
    {
        var (session, target, _) = await Matched(120);
        var adds = 0;
        target.PlaylistEditGate = kind =>
        {
            // The second batch arrives whole, its answer doesn't.
            if (kind == "add" && ++adds == 2) target.AddFailure = (50, ProviderException.Network("timeout"));
            return Task.CompletedTask;
        };
        await Assert.ThrowsAsync<ProviderException>(() => session.CreateAsync(Account(target), null));
        session.SetSkipped(session.Rows[61], true);
        session.Choose(session.Rows[62], Yt(900));
        session.SetSkipped(session.Rows[110], true);

        var done = await session.CreateAsync(Account(target), null);

        // Skipped and exchanged songs are taken out again, and none of the rest is left out or added twice.
        Assert.Equal(118, done.Total);
        Assert.Equal(Ids(Enumerable.Range(0, 120).Except([61, 62, 110]).Append(900)).Order(), In(target, done.PlaylistId).Order());
        Assert.True(session.Rows.Where(r => r.IsIncluded).All(r => r.Added));
    }

    [Fact]
    public async Task OnlyTheMissingPartOfABatchIsAdded()
    {
        // Song 3 is in the source twice.
        var (session, target, _) = await Matched(10);
        session.Choose(session.Rows[8], Yt(3));
        target.AddFailure = (4, ProviderException.Network("timeout"));
        await Assert.ThrowsAsync<ProviderException>(() => session.CreateAsync(Account(target), null));
        // A song the listener put in by hand and skipped here stays.
        session.SetSkipped(session.Rows[2], true);

        var done = await session.CreateAsync(Account(target), null);

        Assert.Equal(Ids([0, 1, 2, 3, 4, 5, 6, 7, 9]), In(target, done.PlaylistId));
        Assert.DoesNotContain(target.PlaylistEdits, e => e.StartsWith("remove"));
    }

    [Fact]
    public async Task AnUnreadablePlaylistIsNotGuessedAt()
    {
        var (session, target, jobs) = await Matched(120);
        target.AddFailure = (50, ProviderException.Network("timeout"));
        await Assert.ThrowsAsync<ProviderException>(() => session.CreateAsync(Account(target), null));
        target.DetailFailure = ProviderException.Network("offline");
        await Assert.ThrowsAsync<ProviderException>(() => session.CreateAsync(Account(target), null));
        // Nothing went out, and what is known stayed.
        Assert.Equal(50, In(target, session.Job!.PlaylistId).Count());
        Assert.Equal((0, 50), (jobs.All[0].Done, jobs.All[0].Sending));
        // A list that never ends isn't read to its end either.
        target.DetailFailure = null;
        target.RepeatsContinuations = true;
        await Assert.ThrowsAsync<ProviderException>(() => session.CreateAsync(Account(target), null));
        target.RepeatsContinuations = false;

        var done = await session.CreateAsync(Account(target), null);

        Assert.Equal(Ids(Enumerable.Range(0, 120)), In(target, done.PlaylistId));
    }

    [Fact]
    public async Task AJobBelongsToItsAccount()
    {
        var (_, target, jobs) = await Matched(1);
        var b = new PlaylistWriteAccount("b", target.Session);
        var made = await target.CreatePlaylistAsync("Mine", null);
        var job = new ConvertJob(Guid.NewGuid(), "spotify:pl", ProviderId.YouTubeMusic, made.ProviderID, "Mine", [Yt(1), Yt(2)], 0, DateTimeOffset.UtcNow) { AccountId = "a" };
        jobs.Save(job);
        // Read back with its account.
        jobs = new ConvertJobs(Path.Combine(_dir, "convert-pending.json"));

        Assert.Equal(job.Id, jobs.For("spotify:pl", ProviderId.YouTubeMusic, "a")?.Id);
        Assert.Null(jobs.For("spotify:pl", ProviderId.YouTubeMusic, "b"));
        Assert.True((await Assert.ThrowsAsync<PlaylistEditException>(() => jobs.FillAsync(job, target, b, resumes: true))).IsAccountChanged);
        Assert.True((await Assert.ThrowsAsync<PlaylistEditException>(() => jobs.DeleteAsync(job, target, b))).IsAccountChanged);
        Assert.False(jobs.IsFilling(job.Id));
        Assert.NotNull(target.Catalog.Playlist(made.ProviderID));
        Assert.Empty(In(target, made.ProviderID));
        Assert.Single(jobs.All);
        // Forgotten: the playlist stays, the next conversion starts anew.
        jobs.Remove(job.Id);
        Assert.Null(jobs.For("spotify:pl", ProviderId.YouTubeMusic, "a"));
        Assert.NotNull(target.Catalog.Playlist(made.ProviderID));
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
