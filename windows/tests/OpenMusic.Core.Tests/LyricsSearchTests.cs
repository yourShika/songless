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
