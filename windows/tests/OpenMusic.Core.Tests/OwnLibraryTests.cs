using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using static OpenMusic.Core.Tests.MixMergeTests;
using static OpenMusic.Core.Tests.OwnFactsTests;

namespace OpenMusic.Core.Tests;

/// <summary>What is known about the listener's own files, checking folders, and finding songs (docs/own-files.md). The
/// iPhone's twins read the same Fixtures/own-files.json, own-scan.json and own-search.json.</summary>
public sealed class OwnLibraryTests : IDisposable
{
    private readonly string _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"own-library-{Guid.NewGuid():N}")).FullName;
    private string Saved => Path.Combine(_folder, "own-files.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private OwnLibrary Open(JsonNode? file, string? raw = null)
    {
        foreach (var old in Directory.GetFiles(_folder)) File.Delete(old);
        File.WriteAllText(Saved, raw ?? file!.ToJsonString());
        return new OwnLibrary(Saved, TimeSpan.Zero);
    }

    private static JsonArray Cases(string fixture, string group, int least)
    {
        var cases = Fixture(fixture)[group]!.AsArray();
        Assert.True(cases.Count >= least, $"{fixture} {group}");
        return cases;
    }

    private static List<string> Texts(JsonNode? list) => [.. (list?.AsArray() ?? []).Select(s => (string)s!)];

    // MARK: own-files.json

    [Fact]
    public void TheFileIsWrittenAsTheSharedOne()
    {
        var golden = Fixture("own-files")["golden"]!;
        var library = Open(golden);
        Assert.Null(library.Problem);
        // Also the order of the keys, and whole numbers without a fraction.
        Assert.Equal(golden.ToJsonString(), JsonNode.Parse(library.Encoded)!.ToJsonString());
        library.Flush();
        Assert.Equal(library.Encoded, new OwnLibrary(Saved, TimeSpan.Zero).Encoded);
    }

    [Fact]
    public void WhatCannotBeReadCostsOnlyItself()
    {
        foreach (var c in Cases("own-files", "reads", 10))
        {
            var library = Open(c!["file"], (string?)c["raw"]);
            var expect = c["expect"]!;
            var name = (string)c["name"]!;
            Assert.True(Texts(expect["roots"]).SequenceEqual(library.Roots.Select(r => r.Id)), name);
            Assert.True(Texts(expect["songs"]).SequenceEqual(library.All.Select(s => s.Id)), name);
            var states = library.All.Where(s => s.State != OwnState.Ok).OrderBy(s => s.Id, StringComparer.Ordinal).Select(s => $"{s.Id}: {s.State.ToString().ToLowerInvariant()}");
            Assert.True(((JsonObject)expect["states"]!).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}: {p.Value}").SequenceEqual(states), name);
            Assert.True(Texts(expect["hidden"]).SequenceEqual(library.Hidden.Select(s => s.Id)), name);
            Assert.True(expect["refused"]!.AsArray().Select(r => $"{r![0]} {r[1]}").SequenceEqual(library.Refused.Select(r => $"{r.Place.Path} {OwnLibrary.Name(r.Why)}")), name);
            Assert.True((int)expect["skipped"]! == library.Skipped, $"{name}: {library.Skipped}");
        }
    }

    [Fact]
    public void ADamagedFileIsSetAsideAndTheLastGoodOneCounts()
    {
        var library = Open(Fixture("own-files")["golden"]);
        library.SetLoudness(library.All[0].Id, -7);
        library.SetLoudness(library.All[0].Id, -8);
        File.WriteAllText(Saved, "hello");
        var again = new OwnLibrary(Saved, TimeSpan.Zero);
        Assert.NotNull(again.Problem);
        Assert.Equal(library.All.Select(s => s.Id), again.All.Select(s => s.Id));
    }

    [Fact]
    public void SongsAreMadeAsTheSharedCasesSay()
    {
        var library = Open(Fixture("own-files")["golden"]);
        foreach (var c in Cases("own-files", "tracks", 3))
            Assert.Equal(Sorted(c!["expect"]), Sorted(JsonNode.Parse(OpenMusicJson.Serialize(library.Track((string)c["song"]!)!, OpenMusicJsonContext.Default.Track))));
    }

    [Fact]
    public void PicturesAsTheSharedCasesSay()
    {
        foreach (var c in Cases("own-files", "received", 5))
        {
            var images = Texts(c!["images"]);
            var id = (string)c["id"]!;
            var song = new Track
            {
                ProviderID = id[(id.IndexOf(':') + 1)..], Provider = ProviderIdExtensions.Parse(id[..id.IndexOf(':')])!.Value, Title = "Testton", Artists = [],
                Artwork = images.Count > 0 ? new Artwork([.. images.Select(i => new ArtworkImage(new Uri(i)))]) : null,
            };
            Assert.True(Texts(c["expect"]).SequenceEqual((OwnCover.Received(song).Artwork?.Images ?? []).Select(i => i.Url.OriginalString)), (string)c["name"]!);
        }
        foreach (var c in Cases("own-files", "web", 5))
        {
            var artwork = new Artwork([.. c!["images"]!.AsArray().Select(i => new ArtworkImage(new Uri((string)i![0]!), (int?)i[1]))]);
            Assert.True((string?)c["expect"] == artwork.WebUrl((int)c["minPixels"]!)?.OriginalString, (string)c["name"]!);
        }
    }

    [Fact]
    public void TheFilesOwnCoverGoesBeforeTheMatchs()
    {
        var own = OwnCover.Of("a").Images[0];
        var artwork = new Artwork([own, new ArtworkImage(new Uri("https://i.ytimg.com/vi/x/hqdefault.jpg"), 1000, 1000)]);
        Assert.Equal(own.Url, artwork.Url(600));
        Assert.Equal("https://i.ytimg.com/vi/x/hqdefault.jpg", artwork.WebUrl(600)?.AbsoluteUri);
    }

    [Fact]
    public void WhatPlaysInItsPlaceAndWhatOthersAreTold()
    {
        var library = Open(Fixture("own-files")["golden"]);
        foreach (var c in Cases("own-files", "standIns", 3))
        {
            var song = library.Song((string)c!["song"]!)!;
            var copy = OwnShare.StandIn(song.Track, song.Link);
            Assert.Equal(Sorted(c["standIn"]), Sorted(copy is null ? null : JsonNode.Parse(OpenMusicJson.Serialize(copy, OpenMusicJsonContext.Default.Track))));
            var shared = OwnShare.Shared(song.Link);
            Assert.Equal(Sorted(c["shared"]), Sorted(shared is null ? null : new JsonObject
            {
                ["id"] = shared.Id, ["title"] = shared.Title, ["artwork"] = shared.Artwork?.WebUrl(600)?.OriginalString,
            }));
            if (copy is null) continue;
            Assert.True(OwnShare.IsOwnOrFor(copy));
            // It has a match, not versions: Now Playing doesn't offer to look for some.
            Assert.False(StandIns.HasVersions(copy));
        }
    }

    [Fact]
    public void ACanvasIsLookedForOnlyWhenTheListenerAllowsIt()
    {
        foreach (var c in Cases("own-files", "canvases", 13))
        {
            bool Is(string name) => (bool)c![name]!;
            Assert.True((string)c!["expect"]! == OwnShare.Canvas(Is("isChosen"), Is("hasArtist"), Is("isRemoved"), Is("looksUp"), Is("isPrivate")).ToString().ToLowerInvariant(), (string)c["name"]!);
        }
    }

    // MARK: own-scan.json

    private static OwnPlace Place(JsonNode node) => new((string)node["root"]!, (string)node["path"]!, (long?)node["size"] ?? 0, (long?)node["changed"] ?? 0);

    private static OwnSongs Songs(JsonNode? list, JsonNode? refused = null)
    {
        var songs = new OwnSongs();
        foreach (var s in list!.AsArray())
        {
            songs.Put(new OwnSong
            {
                Id = (string)s!["id"]!, Print = (string)s["print"]!, State = Enum.Parse<OwnState>((string)s["state"]!, ignoreCase: true),
                Title = (string?)s["title"] ?? "", Format = (string?)s["format"] ?? "mp3", Seconds = (double?)s["seconds"] ?? 0, IsGuessed = (bool?)s["guessed"] ?? false,
                Places = [.. s["places"]!.AsArray().Select(p => Place(p!))],
            });
            if ((bool?)s["hidden"] == true) songs.Hide((string)s["id"]!);
        }
        foreach (var r in refused?.AsArray() ?? []) songs.Refuse(new OwnRefused(Place(r!), Enum.Parse<OwnRefusal>((string)r!["why"]!, ignoreCase: true)));
        return songs;
    }

    private static string Said(OwnSongs songs) => string.Join("\n", songs.All.Select(s =>
        $"{s.Id} {s.Print} {s.State.ToString().ToLowerInvariant()}{(songs.IsHidden(s.Id) ? " hidden" : "")} {string.Join(", ", s.Places)}"));

    private static string Paths(IEnumerable<OwnPlace> places) => string.Join(", ", places.Select(p => $"{p.Root}/{p.Path}"));
    private static string Paths(JsonNode? places) => Paths(places!.AsArray().Select(p => Place(p!)));

    [Fact]
    public void AFolderIsCheckedAsTheSharedCasesSay()
    {
        foreach (var c in Cases("own-scan", "plans", 20))
        {
            var found = c!["found"]!.AsArray().Select(f => new OwnFound((string)f!["root"]!, (bool?)f["reachable"] ?? true,
                [.. (f["files"]?.AsArray() ?? []).Select(g => new OwnListed((string)g!["path"]!, (long)g["size"]!, (long)g["changed"]!, (bool?)g["cloud"] ?? false))]));
            var plan = OwnScan.Plan(Songs(c["known"], c["refused"]), found, (bool?)c["again"] ?? false);
            var expect = c["expect"]!;
            var name = (string)c["name"]!;
            Assert.True(Paths(expect["read"]) == Paths(plan.Read), $"{name}: read {Paths(plan.Read)}");
            Assert.True(Paths(expect["gone"]) == Paths(plan.Gone), $"{name}: gone {Paths(plan.Gone)}");
            Assert.True(Texts(expect["missing"]).SequenceEqual(plan.Missing), $"{name}: missing {string.Join(", ", plan.Missing)}");
            Assert.True(Texts(expect["back"]).SequenceEqual(plan.Back), $"{name}: back {string.Join(", ", plan.Back)}");
            Assert.True(Texts(expect["unreachable"]).SequenceEqual(plan.Unreachable), $"{name}: unreachable");
        }
    }

    [Fact]
    public void AReadFileIsTakenInAsTheSharedCasesSay()
    {
        foreach (var c in Cases("own-scan", "joins", 21))
        {
            var songs = Songs(c!["songs"]);
            var file = c["file"]!;
            var (outcome, id) = OwnScan.Join(songs, Place(file), (string)file["print"]!, (string)file["format"]!, (double)file["seconds"]!, (string?)file["title"], (bool?)c["byHand"] ?? false);
            var expect = c["expect"]!;
            Assert.True((string)expect["outcome"]! == outcome.ToString().ToLowerInvariant() && (string)expect["id"]! == id, $"{c["name"]}: {outcome} {id}");
            Assert.True(Said(Songs(expect["songs"])) == Said(songs), $"{c["name"]}:\n{Said(songs)}");
        }
    }

    [Fact]
    public void WhatIsGoneAsTheSharedCasesSay()
    {
        foreach (var c in Cases("own-scan", "settled", 4))
        {
            var songs = Songs(c!["songs"]);
            OwnScan.Settle(songs, c["gone"]!.AsArray().Select(p => Place(p!)));
            Assert.True(Said(Songs(c["expect"])) == Said(songs), $"{c["name"]}:\n{Said(songs)}");
        }
        foreach (var c in Cases("own-scan", "removed", 3))
        {
            var songs = Songs(c!["songs"], c["refused"]);
            OwnScan.Remove(songs, (string)c["root"]!);
            Assert.True(Said(Songs(c["expect"]!["songs"])) == Said(songs), $"{c["name"]}:\n{Said(songs)}");
            Assert.True(Paths(c["expect"]!["refused"]) == Paths(songs.Refused.Select(r => r.Place)), (string)c["name"]!);
        }
    }

    // MARK: Search

    [Fact]
    public void SongsAreFoundAsTheSharedCasesSay()
    {
        var fixture = Fixture("own-search");
        var library = new OwnLibrary(null);
        var songs = new JsonArray();
        foreach (var s in fixture["library"]!.AsArray())
        {
            var file = (string?)s!["file"];
            songs.Add(new JsonObject
            {
                ["id"] = (string)s["id"]!, ["print"] = ((string)s["id"]!)[6..], ["title"] = (string)s["title"]!, ["artists"] = s["artists"]?.DeepClone(), ["album"] = (string?)s["album"],
                ["albumArtist"] = (string?)s["albumArtist"], ["added"] = (long)s["added"]!, ["guessed"] = (bool?)s["guessed"] ?? false, ["state"] = (string?)s["state"] ?? "ok",
                ["places"] = (int?)s["places"] == 0 ? new JsonArray() : new JsonArray(new JsonObject { ["root"] = "R", ["path"] = $"{songs.Count}/{file ?? "x.mp3"}", ["size"] = 1, ["changed"] = 1 }),
            });
        }
        var hidden = new JsonArray([.. fixture["library"]!.AsArray().Where(s => (bool?)s!["hidden"] == true).Select(s => (JsonNode)(string)s!["id"]!)]);
        library = Open(new JsonObject { ["version"] = 1, ["songs"] = songs, ["hidden"] = hidden });
        foreach (var c in Cases("own-search", "search", 13))
        {
            var hits = library.Search((string)c!["query"]!).Select(s => s.Id).ToList();
            Assert.True(Texts(c["expect"]).SequenceEqual(hits), $"{c["query"]}: {string.Join(", ", hits)}");
        }
    }

    [Fact]
    public void TheServicesCopiesGoAsTheSharedCasesSay()
    {
        foreach (var c in Cases("own-search", "join", 16))
        {
            var own = c!["own"]!.AsArray().Select(o => new OwnHit(new OwnSong
            {
                Id = (string)o!["id"]!, Print = "x", Title = (string)o["title"]!, Artists = Texts(o["artists"]), Seconds = (double?)o["seconds"] ?? 0, Format = (string?)o["format"] ?? "mp3",
                Kbps = (int?)o["kbps"], IsGuessed = (bool?)o["guessed"] ?? false,
            }, (bool?)o["here"] ?? true)).ToList();
            var joined = OwnSearch.Join(own, [.. c["services"]!.AsArray().Select(s => OwnMatchingTests.Found(s!))]);
            var expect = c["expect"]!;
            var rows = string.Join(" ", joined.Own.Select(t => $"{t.Id}[{t.Extra.GetValueOrDefault("alsoOn")}]"));
            Assert.True(string.Join(" ", expect["own"]!.AsArray().Select(o => $"{o!["id"]}[{string.Join(",", Texts(o["alsoOn"]))}]")) == rows, $"{c["name"]}: {rows}");
            Assert.True(Texts(expect["services"]).SequenceEqual(joined.Services.Select(s => s.Id)), $"{c["name"]}: {string.Join(", ", joined.Services.Select(s => s.Id))}");
            Assert.True((bool)expect["more"]! == joined.HasMore, (string)c["name"]!);
        }
    }

    // MARK: Real files

    private static OwnFile ReadFile(string path, string root, string inRoot)
    {
        var info = new FileInfo(path);
        using var bytes = OwnBytes.Open(path);
        return OwnFile.Read(bytes, new OwnPlace(root, inRoot, info.Length, new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeSeconds()), info.Name, []);
    }

    private static OwnFound List(string folder, string root) => new(root, true, [.. Directory.GetFiles(folder).Order(StringComparer.Ordinal).Select(f => new FileInfo(f))
        .Select(f => new OwnListed(f.Name, f.Length, new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeSeconds()))]);

    /// <summary>Adds, checks, removes and shows songs of a folder: no byte and no date of a file changes, and where the files are
    /// is in nothing that leaves the device.</summary>
    [Fact]
    public void FilesStayAsTheyAreAndTheirPlaceStaysHere()
    {
        var music = Directory.CreateDirectory(Path.Combine(_folder, "Geheimer Ordner")).FullName;
        foreach (var file in Directory.GetFiles(Audio("")).Where(f => OwnScan.IsMusic(f)).Take(40)) File.Copy(file, Path.Combine(music, "geheim-" + Path.GetFileName(file)));
        var before = Prints();
        var library = new OwnLibrary(Saved, TimeSpan.Zero);
        library.AddRoot(new OwnRoot("R", OwnRoot.Folder, "Geheimer Ordner", music));
        var plan = library.Check([List(music, "R")]);
        Assert.Equal(before.Count, plan.Read.Count);
        foreach (var place in plan.Read) library.Add(ReadFile(Path.Combine(music, place.Path), "R", place.Path));
        library.Settle(plan);
        // (many of them are one sound with other tags)
        Assert.True(library.Shown.Count() > 5, $"{library.Shown.Count()}");
        Assert.Empty(library.Check([List(music, "R")]).Read);

        var songs = library.Shown.Select(s => s.Track).ToList();
        foreach (var song in songs)
        {
            var written = OpenMusicJson.Serialize(song, OpenMusicJsonContext.Default.Track);
            // (a guessed title is made of the file's name: that is what the listener sees)
            Assert.DoesNotContain("Geheimer Ordner", written, StringComparison.Ordinal);
            if (!library.Song(song.Id)!.IsGuessed) Assert.DoesNotContain("geheim-", written, StringComparison.Ordinal);
            Assert.DoesNotContain(Path.GetTempPath().TrimEnd('\\'), written, StringComparison.OrdinalIgnoreCase);
        }
        library.Hide([songs[0].Id]);
        library.Show([songs[0].Id]);
        library.RemoveRoot("R");
        Assert.Empty(library.Shown);
        Assert.Equal(before, Prints());

        List<string> Prints() => [.. Directory.GetFiles(music).Order(StringComparer.Ordinal).Select(f =>
            $"{Path.GetFileName(f)} {Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(f)))} {new FileInfo(f).Length} {File.GetLastWriteTimeUtc(f):O}")];
    }

    [Fact]
    public void AMovedFileIsTheSameSongAndAMissingOneComesBack()
    {
        var music = Directory.CreateDirectory(Path.Combine(_folder, "music")).FullName;
        var file = Directory.GetFiles(Audio("")).First(f => f.EndsWith(".mp3", StringComparison.Ordinal) && ReadFile(f, "R", "x").Print is not null);
        File.Copy(file, Path.Combine(music, "1.mp3"));
        var library = new OwnLibrary(null, now: () => 7);
        Check();
        var id = Assert.Single(library.Shown).Id;
        library.SetNames(id, new OwnNamesTaken("Testton 9", ["Testkünstler"]));

        File.Move(Path.Combine(music, "1.mp3"), Path.Combine(music, "2.mp3"));
        Check();
        Assert.Equal((id, "2.mp3", OwnState.Ok, "Testton 9"), Assert.Single(library.Shown) is var moved ? (moved.Id, Assert.Single(moved.Places).Path, moved.State, moved.ShownTitle) : default);

        File.Move(Path.Combine(music, "2.mp3"), Path.Combine(_folder, "2.mp3"));
        Check();
        Assert.Equal(OwnState.Missing, library.Song(id)!.State);
        // A drive that isn't there says nothing.
        library.Settle(library.Check([new OwnFound("R", false, [])]));
        File.Move(Path.Combine(_folder, "2.mp3"), Path.Combine(music, "2.mp3"));
        Assert.Empty(library.Check([List(music, "R")]).Read);
        Assert.Equal((OwnState.Ok, 7L), (library.Song(id)!.State, library.Song(id)!.Added));

        void Check()
        {
            var plan = library.Check([List(music, "R")]);
            foreach (var place in plan.Read) library.Add(ReadFile(Path.Combine(music, place.Path), "R", place.Path));
            library.Settle(plan);
        }
    }

    [Fact]
    public void AFileReadWhileItsFolderWasTakenOutLeavesNoSongBehind()
    {
        var library = new OwnLibrary(null);
        var file = Directory.GetFiles(Audio("")).First(f => f.EndsWith(".mp3", StringComparison.Ordinal) && ReadFile(f, "R", "x").Print is not null);
        library.AddRoot(new OwnRoot("R", OwnRoot.Folder, "Testordner", null));
        library.RemoveRoot("R");
        var (_, id) = library.Add(ReadFile(file, "R", "1.mp3"))!.Value;
        library.Refuse(new OwnPlace("R", "2.mp3", 1, 1), OwnRefusal.Damaged);
        Assert.Single(library.Shown);
        library.DropLost();
        Assert.Empty(library.Shown);
        Assert.Empty(library.Refused);
        Assert.NotNull(library.Song(id));
        library.AddRoot(new OwnRoot("R", OwnRoot.Folder, "Testordner", null));
        library.Add(ReadFile(file, "R", "1.mp3"));
        library.DropLost();
        Assert.Equal(id, Assert.Single(library.Shown).Id);
    }

    [Fact]
    public void FilesThatCannotBeSongsAreOnTheirList()
    {
        var library = new OwnLibrary(null);
        var place = new OwnPlace("R", "x.mp3", 1, 1);
        var broken = new OwnFile(place, new OwnFacts { Problem = OwnProblem.Protected }, null, new OwnNames.Guess("x", null, null));
        Assert.Null(library.Add(broken));
        Assert.Equal((place, OwnRefusal.Protected), Assert.Single(library.Refused) is var one ? (one.Place, one.Why) : default);
        // Gone: it leaves the list.
        library.Check([new OwnFound("R", true, [])]);
        Assert.Empty(library.Refused);
        // Only in the cloud: told, never read.
        var plan = library.Check([new OwnFound("R", true, [new OwnListed("y.mp3", 5, 5, IsCloud: true)])]);
        Assert.Empty(plan.Read);
        Assert.Equal(OwnRefusal.Cloud, Assert.Single(library.Refused).Why);
        Assert.Single(library.Check([new OwnFound("R", true, [new OwnListed("y.mp3", 5, 5)])], again: true).Read);
    }

    [Fact]
    public void AFolderWithoutAlbumsIsOne()
    {
        var library = Open(JsonNode.Parse("""
            {"version": 1, "songs": [{"id": "local:a", "print": "a", "title": "Testton 1"}, {"id": "local:b", "print": "b", "title": "Testton 2"},
            {"id": "local:c", "print": "c", "title": "Testton 3", "album": "Zweites Album"}]}
            """));
        library.NameAlbum("Testalbum", isRoot: true, ["local:a", "local:b"]);
        Assert.Null(library.Song("local:a")!.Album);
        library.NameAlbum("Testalbum", isRoot: false, ["local:a", "local:b", "local:c"]);
        Assert.Null(library.Song("local:a")!.Album);
        library.NameAlbum("Testalbum", isRoot: false, ["local:a"]);
        Assert.Equal("Testalbum", library.Song("local:a")!.Album);
        // One more in the same folder, later.
        library.NameAlbum("Testalbum", isRoot: false, ["local:a", "local:b"]);
        Assert.Equal("Testalbum", library.Song("local:b")!.Album);
    }

    [Fact]
    public void ASongTakesTheAlbumsPicture()
    {
        var library = Open(JsonNode.Parse("""
            {"version": 1, "songs": [{"id": "local:a", "print": "a", "title": "1", "artists": ["Testduo"], "album": "Testalbum"},
            {"id": "local:b", "print": "b", "title": "2", "artists": ["Testduo"], "album": "testalbum", "cover": "b.jpg"},
            {"id": "local:c", "print": "c", "title": "3", "artists": ["Testduo"]}]}
            """));
        Assert.Equal(new OwnPictureSource("b.jpg", null), library.Picture("local:a"));
        Assert.Null(library.Picture("local:c"));
        library.SetLink("local:a", new OwnMatch(OwnMatchingTests.Found("youtubeMusic:1") with { Artwork = new Artwork([new ArtworkImage(new Uri("https://i.ytimg.com/a.jpg"))]) }, false, 1));
        Assert.Equal("https://i.ytimg.com/a.jpg", library.Picture("local:a")?.Web?.AbsoluteUri);
        library.SetCover("local:b", null);
        Assert.Equal("https://i.ytimg.com/a.jpg", library.Picture("local:b")?.Web?.AbsoluteUri);
    }

    /// <summary>Windows allows half a character in a file's name, and a tag may have one: neither stops searching or saving.</summary>
    [Fact]
    public void HalfACharacterStopsNothing()
    {
        var library = new OwnLibrary(Saved, TimeSpan.Zero);
        library.AddRoot(new OwnRoot("R", "folder", "Music", "/x"));
        var tags = new OwnTags();
        tags.SetArtists(["Test\uD83D\uFFFE"]);
        const string file = "Ton \uD83D 1.mp3";
        library.Add(new OwnFile(new OwnPlace("R", file, 1, 1), new OwnFacts { Format = "mp3", Seconds = 10, Tags = tags }, $"{1:x40}", OwnNames.Of(file, [])));
        Assert.Equal("Ton \uFFFD 1", library.All[0].ShownTitle);
        foreach (var query in new[] { "ton", "test\uD83D", "\uDE00 ton", "\uFFFE" }) Assert.Single(library.Search(query));
        library.Flush();
        Assert.Null(library.Problem);
        Assert.Equal("Ton \uFFFD 1", new OwnLibrary(Saved).All.Single().ShownTitle);
    }

    /// <summary>A thousand songs: written together, and searched at once.</summary>
    [Fact]
    public void ManySongs()
    {
        var library = new OwnLibrary(Saved, TimeSpan.FromHours(1));
        for (var i = 0; i < 5000; i++)
        {
            var tags = new OwnTags();
            tags.SetTitle($"Testton {i}");
            tags.SetArtists(["Testkünstler"]);
            tags.SetAlbum($"Album {i / 10}");
            var facts = new OwnFacts { Format = "mp3", Seconds = 100 + i, Tags = tags };
            library.Add(new OwnFile(new OwnPlace("R", $"{i}.mp3", i, 1), facts, $"{i:x40}", new OwnNames.Guess("x", null, null)));
        }
        Assert.False(File.Exists(Saved));
        Assert.Equal("local:" + $"{4999:x40}", library.Search("testton 4999")[0].Id);
        library.Flush();
        Assert.Equal(5000, new OwnLibrary(Saved).Shown.Count());
    }

    [Fact]
    public void BeyondTheCapNothingIsPushedOut()
    {
        var songs = new OwnSongs();
        for (var i = 0; i < OwnLibrary.MaxSongs; i++) songs.Put(new OwnSong { Id = $"local:{i}", Print = $"{i}", Places = [new OwnPlace("R", $"{i}", 1, 1)] });
        Assert.Equal(OwnOutcome.Full, OwnScan.Join(songs, new OwnPlace("R", "x", 1, 1), "x", "mp3", 1, "Testton").Outcome);
        Assert.Equal(OwnLibrary.MaxSongs, songs.Count);
        Assert.Equal(OwnOutcome.Known, OwnScan.Join(songs, new OwnPlace("R", "x", 1, 1), "5", "mp3", 1, "Testton").Outcome);
    }
}
