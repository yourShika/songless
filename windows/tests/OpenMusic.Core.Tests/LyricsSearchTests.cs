using System.Text.Json.Nodes;
using OpenMusic.Core.Library;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>Finding songs by a line. The Swift twin is Tests/SonglessLogicTests/LyricsSearchTests.swift; both read
/// Fixtures/swift/lyrics-search.json (made-up lines).</summary>
public sealed class LyricsSearchTests : IDisposable
{
    private static readonly JsonObject Root = (JsonObject)JsonNode.Parse(Fixture("swift/lyrics-search"))!;
    private static IEnumerable<JsonNode> Cases(string name) => Root[name]!.AsArray().Select(c => c!);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "songless-lyrics-" + Guid.NewGuid().ToString("N"));
    private DateTimeOffset _now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    [Fact]
    public void Folding()
    {
        foreach (var c in Cases("folds")) Assert.Equal((string)c["want"]!, LyricsSearch.Fold((string)c["text"]!));
        foreach (var c in Cases("worth")) Assert.True((bool)c["want"]! == LyricsSearch.IsWorthIt((string)c["text"]!), (string)c["text"]!);
        Assert.Equal("a", LyricsSearch.Fold("a\ud800"));
    }

    [Fact]
    public void Finds()
    {
        var songs = Cases("songs").ToList();
        var entries = songs.Select(s => LyricsSearchEntry.Make((string)s["id"]!, new Lyrics([.. s["lines"]!.AsArray().Select(l => new LyricLine(null, (string)l!))]))).OfType<LyricsSearchEntry>().ToList();
        Assert.Equal(songs.Count - 1, entries.Count);
        foreach (var c in Cases("queries"))
        {
            var wanted = c["want"]!.AsArray().Select(w => new LyricsSearch.Hit((string)w![0]!, (int)w[1]!));
            Assert.Equal(wanted, LyricsSearch.Hits((string)c["query"]!, entries));
        }
    }

    // MARK: The kept lyrics

    private LyricsLibrary Library(int max = 1000) => new(_folder, max, () => _now);

    private static Track Song(string title, string id) => new()
    {
        ProviderID = id, Provider = ProviderId.YouTubeMusic, Title = title, Artists = [new ArtistRef(null, "Mara Vale")],
        Extra = new Dictionary<string, string> { ["substituteFor"] = "x" },
    };

    private static Lyrics Lines(bool synced, params string[] lines) => new([.. lines.Select((l, i) => new LyricLine(synced ? i * 4 : null, l))], "Test");

    [Fact]
    public async Task KeepsAndFinds()
    {
        var library = Library();
        Track a = Song("Harbour Light", "aB"), b = Song("Night Drive", "Ab");
        await library.KeepAsync(a, Lines(true, "first test line", "the blue train leaves at nine"));
        Assert.Equal([a.Id], (await library.SearchAsync("blue train leaves")).Select(f => f.Track.Id));
        // Kept after the index was made, and under an id that differs only in case.
        await library.KeepAsync(b, Lines(false, "nobody sees the blue train leaves turn", "second test line"));
        var found = await library.SearchAsync("blue train leaves");
        Assert.Equal([b.Id, a.Id], found.Select(f => f.Track.Id));
        Assert.Equal([null, 4], found.Select(f => f.Time));
        Assert.Equal("the blue train leaves at nine", found[1].Text);
        Assert.Empty(found[1].Track.Extra);
        // The same from the files, without the index.
        await library.ForgetIndexAsync();
        Assert.Equal(2, (await library.SearchAsync("blue train leaves")).Count);
        Assert.Equal(2, (await library.SizeAsync()).Songs);
        await library.ClearAsync();
        Assert.Empty(await library.SearchAsync("blue train leaves"));
        Assert.Equal(0, (await library.SizeAsync()).Songs);
    }

    [Fact]
    public async Task UsableWithoutALookup()
    {
        var library = Library();
        Track synced = Song("One", "1"), plain = Song("Two", "2"), chosen = Song("Three", "3");
        await library.KeepAsync(synced, Lines(true, "first test line", "second"));
        await library.KeepAsync(plain, Lines(false, "first test line", "second"));
        await library.KeepAsync(chosen, Lines(false, "first test line", "second"), "lrclib:7");
        Assert.NotNull(await library.UsableAsync(synced.Id, null));
        Assert.Null(await library.UsableAsync(plain.Id, null));
        Assert.Null(await library.UsableAsync(chosen.Id, null));
        Assert.Null(await library.UsableAsync(chosen.Id, "lrclib:8"));
        _now = _now.AddDays(31);
        Assert.Null(await library.UsableAsync(synced.Id, null));
        Assert.NotNull(await library.UsableAsync(chosen.Id, "lrclib:7"));
        // Nothing to read in it: the old ones go too. A damaged file counts as none.
        await library.KeepAsync(chosen, Lines(false, "♪"));
        Assert.Null(await library.LyricsAsync(chosen.Id));
        File.WriteAllText(Directory.GetFiles(_folder)[0], "{");
        Assert.Single(new[] { await library.LyricsAsync(synced.Id), await library.LyricsAsync(plain.Id) }, k => k is not null);
    }

    [Fact]
    public async Task KeepsOnlySoMany()
    {
        var library = Library(5);
        for (var i = 0; i < 21; i++) await library.KeepAsync(Song("S" + i, "s" + i), Lines(true, "first test line", "second"));
        Assert.Equal(5, (await library.SizeAsync()).Songs);
    }

    [Fact]
    public async Task SongsHeardAgainStay()
    {
        var library = Library(5);
        var first = Song("S0", "s0");
        for (var i = 0; i < 21; i++)
        {
            _now = _now.AddMinutes(1);
            await library.KeepAsync(Song("S" + i, "s" + i), Lines(true, "first test line", "second"));
            if (i > 0) Assert.NotNull(await library.UsableAsync(first.Id, null));
            // Only in a Private Session.
            if (i is > 1 and < 16) Assert.NotNull(await library.UsableAsync(Song("S1", "s1").Id, null, renews: false));
        }
        Assert.NotNull(await library.LyricsAsync(first.Id));
        Assert.Null(await library.LyricsAsync(Song("S1", "s1").Id));
        Assert.Equal(5, (await library.SizeAsync()).Songs);
    }

    // MARK: Without the service (LyricsLookup)

    private static Task<Lyrics?> Offline() => Task.FromException<Lyrics?>(new HttpRequestException("offline"));
    private static Func<Task<Lyrics?>> Says(Lyrics? lyrics) => () => Task.FromResult(lyrics);
    private static Func<Task<LyricsLookup.Answer>> Answers(Lyrics? lyrics) => () => Task.FromResult(new LyricsLookup.Answer(lyrics));

    /// <summary>The first line's text, and whether it stands in for an answer.</summary>
    private static (string? Line, bool StandIn) Seen(LyricsLookup.Answer answer) => (answer.Lyrics?.Lines[0].Text, answer.IsStandIn);

    [Fact]
    public async Task KeptLyricsStandInForTheService()
    {
        var library = Library();
        Track synced = Song("One", "1"), plain = Song("Two", "2"), unknown = Song("Three", "3");
        await library.KeepAsync(synced, Lines(true, "first test line", "second"));
        await library.KeepAsync(plain, Lines(false, "plain test line", "second"));
        // Without times: the service is asked, they may have some by now. It doesn't answer.
        Assert.Equal(("plain test line", true), Seen(await LyricsLookup.FoundAsync(plain.Id, library, Offline)));
        Assert.Equal(("first test line", false), Seen(await LyricsLookup.FoundAsync(synced.Id, library, Offline)));
        _now = _now.AddDays(40);
        Assert.Equal(("first test line", true), Seen(await LyricsLookup.FoundAsync(synced.Id, library, Offline)));
        // The service answers: that counts, also when it says there are none.
        Assert.Equal(("new test line", false), Seen(await LyricsLookup.FoundAsync(synced.Id, library, Says(Lines(false, "new test line")))));
        Assert.Equal((null, false), Seen(await LyricsLookup.FoundAsync(synced.Id, library, Says(null))));
        await Assert.ThrowsAsync<HttpRequestException>(() => LyricsLookup.FoundAsync(unknown.Id, library, Offline));
    }

    [Fact]
    public async Task FoundLyricsStandInForAChosenVersion()
    {
        var library = Library();
        var id = Song("One", "1").Id;
        const string choice = "lrclib:7";
        Lyrics chosen = Lines(true, "chosen test line", "second"), found = Lines(true, "first test line", "second");
        // Not to be reached: the found ones for now. Nothing there either: the first error.
        Assert.Equal(("first test line", true), Seen(await LyricsLookup.ChosenAsync(id, choice, library, Offline, Answers(found))));
        await Assert.ThrowsAsync<HttpRequestException>(() => LyricsLookup.ChosenAsync(id, choice, library, Offline, Answers(null)));
        await Assert.ThrowsAsync<HttpRequestException>(() => LyricsLookup.ChosenAsync(id, choice, library, Offline, () => throw new InvalidOperationException()));
        // Gone for good: the found ones, without asking again.
        Assert.Equal(("first test line", false), Seen(await LyricsLookup.ChosenAsync(id, choice, library, Says(null), Answers(found))));
        Assert.Equal(("chosen test line", false), Seen(await LyricsLookup.ChosenAsync(id, choice, library, Says(chosen), Answers(found))));
        await library.KeepAsync(Song("One", "1"), chosen, choice);
        Assert.Equal(("chosen test line", false), Seen(await LyricsLookup.ChosenAsync(id, choice, library, Offline, Answers(found))));
    }

    [Fact]
    public async Task ACancelledSearchLeavesTheNextOneWhole()
    {
        var library = Library();
        for (var i = 0; i < 60; i++) await library.KeepAsync(Song("S" + i, "s" + i), Lines(true, "the blue train leaves", "line " + i));
        using var stop = new CancellationTokenSource();
        var search = library.SearchAsync("blue train leaves", stop.Token);
        await stop.CancelAsync();
        try { await search; }
        catch (OperationCanceledException) { }
        Assert.Equal(LyricsSearch.MaxHits, (await library.SearchAsync("blue train leaves")).Count);
    }
}
