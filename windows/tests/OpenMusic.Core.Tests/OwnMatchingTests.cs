using System.Text.Json.Nodes;
using OpenMusic.Core.Library;
using static OpenMusic.Core.Tests.MixMergeTests;

namespace OpenMusic.Core.Tests;

/// <summary>Which service's song a file is, and when that is asked (docs/own-files.md, "Matching"). The iPhone's twins read the
/// same Fixtures/own-matching.json and "own" in shared-records.json.</summary>
[Collection("YouTubeBotCheck")]
public sealed class OwnMatchingTests : IDisposable
{
    private readonly string _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"own-matching-{Guid.NewGuid():N}")).FullName;

    public void Dispose()
    {
        YouTubeBotCheck.Reset();
        YouTubeRequests.Reset();
        YouTubeBotCheck.Now = () => DateTimeOffset.UtcNow;
        Directory.Delete(_folder, recursive: true);
    }

    internal static Track Found(string id) => Found(new JsonObject { ["id"] = id, ["title"] = "Testton 1", ["artists"] = new JsonArray("Testkünstler"), ["seconds"] = 200.0 });

    /// <summary>A song as the fixtures have it.</summary>
    internal static Track Found(JsonNode node)
    {
        var id = (string?)node["id"] ?? "local:x";
        var extra = new Dictionary<string, string>();
        if ((string?)node["isrc"] is { } isrc) extra["isrc"] = isrc;
        if (node["alsoOn"] is JsonArray also) extra["alsoOn"] = string.Join(',', also.Select(a => (string)a!));
        return new Track
        {
            ProviderID = id[(id.IndexOf(':') + 1)..], Provider = ProviderIdExtensions.Parse(id[..id.IndexOf(':')])!.Value, Title = (string)node["title"]!,
            Artists = [.. (node["artists"]?.AsArray() ?? []).Select(a => new ArtistRef(null, (string)a!))], Duration = (double?)node["seconds"],
            Album = (string?)node["album"] is { } album ? new AlbumRef(null, album) : null, IsPlayable = (bool?)node["plays"] ?? true, Extra = extra,
        };
    }

    private static List<string> Texts(JsonNode? list) => [.. (list?.AsArray() ?? []).Select(s => (string)s!)];

    private static JsonArray Cases(string group, int least)
    {
        var cases = Fixture("own-matching")[group]!.AsArray();
        Assert.True(cases.Count >= least, group);
        return cases;
    }

    [Fact]
    public void AnAnswerIsSureOrNotAsTheSharedCasesSay()
    {
        foreach (var c in Cases("answers", 38))
        {
            var answer = OwnMatching.Answer([.. c!["candidates"]!.AsArray().Select(s => Found(s!))], Found(c["song"]!), (string?)c["song"]!["isrc"], (bool?)c["song"]!["guessed"] == true);
            var expect = c["expect"]!;
            var said = $"{answer.Kind} {answer.Song?.Id} {string.Join(", ", answer.Maybe.Select(m => m.Id))}";
            Assert.True((string)expect["answer"]! == answer.Kind.ToString().ToLowerInvariant() && (string?)expect["song"] == answer.Song?.Id, $"{c["name"]}: {said}");
            Assert.True(Texts(expect["maybe"]).SequenceEqual(answer.Maybe.Select(m => m.Id)), $"{c["name"]}: {said}");
        }
    }

    [Fact]
    public async Task TheServicesAreAskedInTurnAsTheSharedCasesSay()
    {
        var song = Found("local:x");
        foreach (var c in Cases("asks", 9))
        {
            var asked = new List<string>();
            // Handed over in another order: the rules have their own.
            var services = ((JsonObject)c!["says"]!).Reverse().Select(p => (ProviderIdExtensions.Parse(p.Key)!.Value, Search(p.Key, (string)p.Value!)));
            var answer = await OwnMatching.AskAsync(song, null, services);
            var expect = c["expect"]!;
            Assert.True(Texts(expect["asked"]).SequenceEqual(asked), $"{c["name"]}: {string.Join(", ", asked)}");
            Assert.True((string)expect["answer"]! == answer.Kind.ToString().ToLowerInvariant(), $"{c["name"]}: {answer.Kind}");
            Assert.True((bool)expect["looked"]! == answer.IsLooked, $"{c["name"]}: looked {answer.IsLooked}");

            Func<string, CancellationToken, Task<IReadOnlyList<Track>>> Search(string service, string says) => (_, _) =>
            {
                asked.Add(service);
                return says switch
                {
                    "sure" => Task.FromResult<IReadOnlyList<Track>>([Found($"{service}:1")]),
                    "unsure" => Task.FromResult<IReadOnlyList<Track>>([Found($"{service}:1") with { Duration = 210 }]),
                    "none" => Task.FromResult<IReadOnlyList<Track>>([]),
                    _ => Task.FromException<IReadOnlyList<Track>>(ProviderException.Network("gone")),
                };
            };
        }
    }

    /// <summary>As <see cref="OwnLibrary.Shown"/> has them: without the hidden ones.</summary>
    private static List<OwnSong> Songs(JsonNode? list) => [.. list!.AsArray().Where(s => (bool?)s!["hidden"] != true).Select(s => new OwnSong
    {
        Id = (string)s!["id"]!, Print = "x", Title = (string)s["title"]!, Artists = Texts(s["artists"]), Album = (string?)s["album"], AlbumArtist = (string?)s["albumArtist"],
        State = Enum.Parse<OwnState>((string?)s["state"] ?? "ok", ignoreCase: true), Cover = (string?)s["cover"], Text = (string?)s["text"], TextLooked = (long?)s["textLooked"], Looked = (long?)s["looked"],
        Link = (bool?)s["none"] == true ? new OwnMatch(null, true, 1) : (string?)s["link"] is { } link ? new OwnMatch(Found(link), false, 1) : null,
        Places = [.. Enumerable.Range(0, (int?)s["places"] ?? 1).Select(i => new OwnPlace("R", $"{i}", 1, 1))],
    })];

    [Fact]
    public void WhomToAskForAsTheSharedCasesSay()
    {
        foreach (var c in Cases("next", 10))
            Assert.True((string?)c!["expect"] == OwnMatching.Next(Songs(c["songs"]), (long)c["now"]!)?.Id, (string)c["name"]!);
        foreach (var c in Cases("covers", 10))
        {
            var ids = OwnMatching.ForCovers(Songs(c!["songs"]), (long)c["now"]!).Select(s => s.Id).ToList();
            Assert.True(Texts(c["expect"]).SequenceEqual(ids), $"{c["name"]}: {string.Join(", ", ids)}");
        }
        foreach (var c in Cases("lyrics", 5))
        {
            var ids = OwnMatching.ForLyrics(Songs(c!["songs"]), (long)c["now"]!).Select(s => s.Id).ToList();
            Assert.True(Texts(c["expect"]).SequenceEqual(ids), $"{c["name"]}: {string.Join(", ", ids)}");
        }
    }

    [Fact]
    public void YouTubeIsAskedAsRarelyAsTheSharedCasesSay()
    {
        var start = new DateTimeOffset(2026, 12, 24, 20, 0, 0, TimeSpan.Zero);
        foreach (var c in Cases("requests", 6))
        {
            YouTubeBotCheck.Reset();
            YouTubeRequests.Reset();
            foreach (var step in c!["steps"]!.AsArray())
            {
                YouTubeBotCheck.Now = () => start.AddSeconds((double)step!["at"]!);
                var kind = Enum.Parse<YouTubeExtra>((string)step!["kind"]!, ignoreCase: true);
                var granted = Enumerable.Range(0, (int)step["asks"]!).Count(_ => YouTubeRequests.TryExtra(kind));
                Assert.True((int)step["granted"]! == granted, $"{c["name"]} at {step["at"]}: {granted}");
            }
        }
    }

    // MARK: Shared matches

    private static OwnMatch? Here(JsonNode? node) => node is null ? null : new OwnMatch(Song(node), (string?)node["by"] == "hand", (long)node["at"]!);

    private static Track? Song(JsonNode node) => node["song"] is { } song ? Link($$"""{"song": {{song.ToJsonString()}}}""").Song : null;
    private static OwnLink Link(string json) => System.Text.Json.JsonSerializer.Deserialize(json, OwnLinkJson.Default.OwnLink)!;

    [Fact]
    public void TheMatchThatCountsAsTheSharedCasesSay()
    {
        var cases = Fixture("shared-records")["own"]!.AsArray();
        Assert.True(cases.Count >= 19);
        foreach (var c in cases)
        {
            var shared = c!["shared"] is { } record ? Link(record["data"]!.ToJsonString()).Match((long)record["updatedAt"]!) : null;
            var (match, writes) = OwnLink.Settled(Here(c["local"]), shared, (long?)c["removedAt"]);
            var expect = c["expect"]!;
            var link = match is null ? null : match.Song?.Id ?? "none";
            Assert.True((string?)expect["link"] == link, $"{c["name"]}: {link}");
            Assert.True((string?)expect["by"] == (match is null ? null : match.ByHand ? "hand" : "auto"), $"{c["name"]}: by");
            Assert.True((bool)expect["writes"]! == writes, $"{c["name"]}: writes {writes}");
            Assert.True((bool)expect["mayLookUp"]! == (match is null), $"{c["name"]}: mayLookUp");
        }
    }

    private static readonly JsonNode OneSong = JsonNode.Parse("""
        {"version": 1, "songs": [{"id": "local:a", "print": "a", "title": "Testton 1", "artists": ["Testkünstler"], "seconds": 200,
        "places": [{"root": "R", "path": "Geheim/datei.mp3", "size": 1, "changed": 1}]}]}
        """)!;

    private (OwnLibrary Library, SharedRecordStore Store, OwnLinks Links) Device(string name, Func<long> now)
    {
        var file = Path.Combine(_folder, name + "-own-files.json");
        File.WriteAllText(file, OneSong.ToJsonString());
        var library = new OwnLibrary(file, TimeSpan.Zero);
        var store = new SharedRecordStore(Path.Combine(_folder, name + "-shared.json"), now: now);
        return (library, store, new OwnLinks(library, store));
    }

    [Fact]
    public void AChoiceIsKeptHereAndShared()
    {
        long now = 1_798_000_000_000;
        var (library, store, links) = Device("one", () => now);
        var own = library.Track("local:a")!;
        Assert.Null(links.Of(own));
        links.Found("local:a", Found("youtubeMusic:1"));
        Assert.Equal(("youtubeMusic:1", false), (links.Of(own)!.Song!.Id, links.Of(own)!.ByHand));
        // A second search changes nothing, a choice does.
        links.Found("local:a", Found("youtubeMusic:2"));
        Assert.Equal("youtubeMusic:1", library.Song("local:a")!.Link!.Song!.Id);
        now += 5000;
        links.Choose("local:a", Found("spotify:3"));
        Assert.Equal(("spotify:3", true), (library.Song("local:a")!.Link!.Song!.Id, links.Of(own)!.ByHand));
        Assert.Equal("spotify:3", library.Track("local:a")!.Extra[OwnShare.LinkKey]);
        now += 5000;
        links.Choose("local:a", null);
        Assert.Null(links.Of(own)!.Song);
        Assert.Null(OwnShare.StandIn(own, links.Of(own)));
        Assert.False(OwnMatching.MayAsk(library.Song("local:a")!, now / 1000));
        now += 5000;
        links.Forget("local:a");
        Assert.Null(links.Of(own));
        Assert.True(OwnMatching.MayAsk(library.Song("local:a")!, now / 1000));
        // Where the file is never gets among the shared records.
        store.Flush();
        Assert.All(Directory.GetFiles(_folder, "one-shared.json*"), f => Assert.DoesNotContain("Geheim", File.ReadAllText(f), StringComparison.Ordinal));
    }

    /// <summary>Remove Match takes along what was looked up, and leaves what the file has.</summary>
    [Fact]
    public void WithoutItsMatchASongHasWhatItsFileHas()
    {
        long now = 1_798_000_000_000;
        var (library, _, links) = Device("three", () => now += 1000);
        var own = library.Track("local:a")!;
        var changed = new List<string>();
        links.Changed += changed.Add;
        links.Found("local:a", Found("youtubeMusic:1"));
        Assert.Empty(changed);
        Assert.False(links.HasOnlyItsWords(own));
        library.SetNames("local:a", new OwnNamesTaken("Anderer Titel", ["Andere"]));
        library.SetText("local:a", "LRCLIB");
        links.Choose("local:a", null);
        Assert.Equal(["local:a"], changed);
        Assert.Equal((null, null, "Testton 1"), (library.Song("local:a")!.Text, library.Song("local:a")!.Names, library.Song("local:a")!.ShownTitle));
        Assert.True(links.HasOnlyItsWords(own));
        // Get Covers and Lyrics is another matter: the listener asked.
        library.SetText("local:a", "LRCLIB");
        Assert.False(links.HasOnlyItsWords(own));
        Assert.True(links.HasNone(own));
        foreach (var mine in new[] { OwnSong.Embedded, OwnSong.Beside })
        {
            library.SetText("local:a", mine);
            links.Choose("local:a", null);
            Assert.Equal(mine, library.Song("local:a")!.Text);
            Assert.True(links.HasOnlyItsWords(own));
        }
        links.Forget("local:a");
        Assert.False(links.HasOnlyItsWords(own));
        // One of a playlist whose file never was here can have its match taken away, too.
        var far = own with { ProviderID = "b" };
        links.Choose(far.Id, Found("youtubeMusic:1"));
        Assert.Equal("youtubeMusic:1", links.Of(far)!.Song!.Id);
        links.Choose(far.Id, null);
        Assert.True(links.HasOnlyItsWords(far));
    }

    /// <summary>A song nobody was sure of isn't looked for with every play.</summary>
    [Fact]
    public async Task ASongNobodyKnowsRests()
    {
        var (library, _, _) = Device("two", () => 1_798_000_000_000);
        var asked = 0;
        for (var play = 0; play < 2; play++)
        {
            if (!OwnMatching.MayAsk(library.Song("local:a")!, DateTimeOffset.UtcNow.ToUnixTimeSeconds())) continue;
            var answer = await OwnMatching.AskAsync(library.Track("local:a")!, null, [(ProviderId.YouTubeMusic, (_, _) =>
            {
                asked++;
                return Task.FromResult<IReadOnlyList<Track>>([Found("youtubeMusic:1") with { Duration = 215 }]);
            })]);
            Assert.True(answer.IsLooked);
            library.SetLooked("local:a", answer.Maybe, answer.IsLooked);
        }
        Assert.Equal(1, asked);
        Assert.Equal("youtubeMusic:1", Assert.Single(library.Song("local:a")!.Maybe).Song);
    }
}
