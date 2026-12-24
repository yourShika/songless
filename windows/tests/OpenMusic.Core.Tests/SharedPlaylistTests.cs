using System.Text;
using System.Text.Json.Nodes;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>The <c>.songless</c> file, what goes out and what is taken from somebody else's. The Swift twin is
/// Tests/SonglessLogicTests/SharedPlaylistTests.swift; both read Fixtures/swift/songless-file.json.</summary>
public sealed class SharedPlaylistTests
{
    private static readonly JsonObject Root = (JsonObject)JsonNode.Parse(Fixture("swift/songless-file"))!;

    private static byte[] Bytes(JsonNode? node) => Encoding.UTF8.GetBytes(node!.ToJsonString());

    [Fact]
    public void Received()
    {
        foreach (var c in Root["cases"]!.AsArray())
        {
            var name = (string)c!["name"]!;
            var data = c["raw"] is { } raw ? Encoding.UTF8.GetBytes((string)raw!) : Bytes(c["file"]);
            if (c["error"] is { } error)
            {
                var thrown = Assert.Throws<SharedPlaylistException>(() => SharedPlaylist.Read(data));
                Assert.True(string.Equals(thrown.Reason.ToString(), (string)error!, StringComparison.OrdinalIgnoreCase), name);
                continue;
            }
            var expect = c["expect"]!;
            var file = SharedPlaylist.Read(data);
            Assert.True(file.Title == (string)expect["title"]!, name);
            Assert.True(file.About == (string?)expect["about"], name);
            Assert.True(file.Tracks.Select(t => t.Id).SequenceEqual(expect["tracks"]!.AsArray().Select(t => (string)t!)), name);
            Assert.True(file.Skipped == (int)expect["skipped"]!, name);
            Assert.True(file.Flow == (bool)expect["flow"]!, name);
            Assert.True(file.Transitions.Keys.Order(StringComparer.Ordinal).SequenceEqual(expect["transitions"]!.AsArray().Select(t => (string)t!)), name);
            Assert.True(file.Cover is not null == (bool)expect["cover"]!, name);
        }
    }

    /// <summary>What is written is what the other app writes for the same playlist.</summary>
    [Fact]
    public void WrittenAgainIsTheSame()
    {
        var golden = Root["golden"]!;
        var again = JsonNode.Parse(SharedPlaylist.Read(Bytes(golden)).Encode(DateTimeOffset.Parse("2026-12-12T18:00:00Z")));
        Assert.True(JsonNode.DeepEquals(golden, again), again!.ToJsonString());
    }

    [Fact]
    public void SongsAreCleaned()
    {
        foreach (var c in Root["clean"]!.AsArray())
        {
            Track Read(string key) => OpenMusicJson.Deserialize(c![key]!.ToJsonString(), OpenMusicJsonContext.Default.Track)!;
            Assert.Equal(Read("expect"), SharedPlaylist.Clean(Read("track")));
        }
    }

    [Fact]
    public void TransitionsBetweenItsSongs()
    {
        var make = Root["make"]!;
        Dictionary<string, TransitionChoice> Choices(string key) => make[key]!.AsObject().ToDictionary(p => p.Key,
            p => new TransitionChoice { Style = Enum.Parse<TransitionStyle>((string)p.Value!, ignoreCase: true), Beats = 4 });
        var mix = new Mix
        {
            Id = Guid.NewGuid(), Title = "T",
            Tracks = [.. make["songs"]!.AsArray().Select(s => new Track { ProviderID = (string)s!, Provider = ProviderId.YouTubeMusic, Title = (string)s! })],
        };
        var flow = new FlowSettings { Transitions = Choices("own"), PairTransitions = Choices("pairs") };
        flow.SetFlow(true, mix.Context);
        var file = SharedPlaylist.Of(mix, flow);
        Assert.Equal(Choices("expect").OrderBy(p => p.Key), file.Transitions.OrderBy(p => p.Key));
        Assert.True(file.Flow);
        Assert.Equal(mix.Id, file.Id);
    }

    /// <summary>The listener's own files: their match goes into the file, and one without a match is counted.</summary>
    [Fact]
    public void OwnFilesAsTheSharedCasesSay()
    {
        var cases = Root["ownSongs"]!.AsArray();
        Assert.True(cases.Count >= 10);
        foreach (var c in cases)
        {
            Dictionary<string, TransitionChoice> Choices(JsonNode? list) => list!.AsObject().ToDictionary(p => p.Key,
                p => new TransitionChoice { Style = Enum.Parse<TransitionStyle>((string)p.Value!, ignoreCase: true), Beats = 4 });
            var mix = new Mix { Id = Guid.NewGuid(), Title = "T", Tracks = [.. c!["songs"]!.AsArray().Select(s => Made((string)s!))] };
            var flow = new FlowSettings { Transitions = Choices(c["own"]), PairTransitions = Choices(c["pairs"]) };
            var file = SharedPlaylist.Of(mix, flow, song => (string?)c["links"]![song.Id] is { } link ? Made(link) : null);
            var expect = c["expect"]!;
            var name = (string)c["name"]!;
            Assert.True(expect["tracks"]!.AsArray().Select(s => (string)s!).SequenceEqual(file.Tracks.Select(s => s.Id)), $"{name}: {string.Join(", ", file.Tracks.Select(s => s.Id))}");
            Assert.True((int)expect["notIncluded"]! == file.NotIncluded, $"{name}: {file.NotIncluded}");
            Assert.True(Choices(expect["transitions"]).OrderBy(p => p.Key).SequenceEqual(file.Transitions.OrderBy(p => p.Key)), $"{name}: {string.Join(", ", file.Transitions.Keys)}");
            Assert.True((bool)expect["transitionsLeftOut"]! == file.TransitionsLeftOut, $"{name}: {file.TransitionsLeftOut}");
            Assert.DoesNotContain("local", System.Text.Encoding.UTF8.GetString(file.Encode(DateTimeOffset.UnixEpoch)), StringComparison.Ordinal);
        }
        static Track Made(string id) => new() { ProviderID = id[(id.IndexOf(':') + 1)..], Provider = ProviderIdExtensions.Parse(id[..id.IndexOf(':')])!.Value, Title = id[^2..] };
    }

    /// <summary>Never more than the app keeps, and never one of the listener's own to make room for them.</summary>
    [Fact]
    public void TransitionsTakenBesideOnesOwn()
    {
        var take = Root["take"]!;
        static Dictionary<string, TransitionChoice> Choices(JsonNode? list) => list!.AsObject().ToDictionary(p => string.Join('>', p.Key.Split('>').Select(id => "youtubeMusic:" + id)),
            p => new TransitionChoice { Style = Enum.Parse<TransitionStyle>((string)p.Value!, ignoreCase: true), Beats = 4 });
        var file = new SharedPlaylist
        {
            Id = Guid.NewGuid(), Title = "T", Transitions = Choices(take["file"]),
            Tracks = [.. take["songs"]!.AsArray().Select(s => new Track { ProviderID = (string)s!, Provider = ProviderId.YouTubeMusic, Title = (string)s! })],
        };
        foreach (var c in take["cases"]!.AsArray())
        {
            var taken = file.TransitionsBeside(Choices(c!["own"]), (bool)c["replaced"]!, (int)c["limit"]!);
            Assert.Equal(c["expect"]!.AsArray().Select(k => (string)k!), taken.Keys.Select(k => k.Replace("youtubeMusic:", "", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
            Assert.All(taken.Values, t => Assert.Equal(TransitionStyle.Echo, t.Style));
        }
    }

    /// <summary>Every pair of 80 songs has one: the ones between neighbours and as many others as the app keeps come in.</summary>
    [Fact]
    public void TooManyTransitions()
    {
        var ids = Enumerable.Range(0, 80).Select(i => $"s{i}").ToList();
        var tracks = ids.Select(id => $$"""{"providerID":"{{id}}","provider":"youtubeMusic","title":"{{id}}","artists":[],"isExplicit":false,"isPlayable":true,"extra":{ } }""");
        var pairs = ids.SelectMany(a => ids.Where(b => b != a).Select(b => $$"""  "youtubeMusic:{{a}}>youtubeMusic:{{b}}":{"style":"echo","beats":4}""")).ToList();
        var file = SharedPlaylist.Read(Encoding.UTF8.GetBytes("{\"songless\":\"playlist\",\"title\":\"T\",\"tracks\":[" + string.Join(',', tracks) + "],\"transitions\":{" + string.Join(',', pairs) + "}}"));
        Assert.Equal((6320, SharedPlaylist.MaxTransitions), (pairs.Count, file.Transitions.Count));
        Assert.All(ids.Zip(ids.Skip(1)), p => Assert.True(file.Transitions.ContainsKey($"youtubeMusic:{p.First}>youtubeMusic:{p.Second}")));
    }

    /// <summary>Bytes that aren't UTF-8 only show when a text is read: never anything but a SharedPlaylistException.</summary>
    [Theory]
    [InlineData("\"title\":\"?\",\"tracks\":[]", SharedPlaylistError.NoSongs)]
    [InlineData("\"?\":1,\"tracks\":[]", SharedPlaylistError.NotAPlaylist)]
    [InlineData("\"tracks\":[{\"providerID\":\"a\",\"provider\":\"?\",\"title\":\"?\",\"artists\":[],\"isExplicit\":false,\"isPlayable\":true,\"extra\":{}}]", SharedPlaylistError.NoSongs)]
    public void BytesThatArentTextAreRefused(string text, SharedPlaylistError reason)
    {
        var bytes = Encoding.ASCII.GetBytes("{\"songless\":\"playlist\"," + text + "}").Select(b => b == (byte)'?' ? (byte)0xFF : b).ToArray();
        Assert.Equal(reason, Assert.Throws<SharedPlaylistException>(() => SharedPlaylist.Read(bytes)).Reason);
    }

    [Fact]
    public void TooLarge() =>
        Assert.Equal(SharedPlaylistError.TooLarge, Assert.Throws<SharedPlaylistException>(() => SharedPlaylist.Read(new byte[SharedPlaylist.MaxBytes + 1])).Reason);

    /// <summary>A key given twice (JsonNode finds out late) and deep nesting are refused, not a crash.</summary>
    [Theory]
    [InlineData("{\"songless\":\"playlist\",\"songless\":\"playlist\"}")]
    [InlineData("{\"songless\":")]
    public void BrokenFilesAreRefused(string text) =>
        Assert.Equal(SharedPlaylistError.NotAPlaylist, Assert.Throws<SharedPlaylistException>(() => SharedPlaylist.Read(Encoding.UTF8.GetBytes(text))).Reason);

    [Fact]
    public void DeepNestingIsRefused() =>
        Assert.Equal(SharedPlaylistError.NotAPlaylist, Assert.Throws<SharedPlaylistException>(() =>
            SharedPlaylist.Read(Encoding.UTF8.GetBytes("{\"songless\":\"playlist\",\"x\":" + new string('[', 5000) + new string(']', 5000) + "}"))).Reason);

    [Fact]
    public void ASongWithAKeyTwiceIsLeftOut()
    {
        var good = Root["golden"]!["tracks"]![0]!.ToJsonString();
        var bad = "{\"providerID\":\"x\",\"providerID\":\"y\",\"provider\":\"spotify\",\"title\":\"X\",\"artists\":[],\"isExplicit\":false,\"isPlayable\":true,\"extra\":{}}";
        var file = SharedPlaylist.Read(Encoding.UTF8.GetBytes("{\"songless\":\"playlist\",\"transitions\":{\"a>b\":1,\"a>b\":1},\"tracks\":[" + bad + "," + good + "]}"));
        Assert.Equal("youtubeMusic:yt1", Assert.Single(file.Tracks).Id);
        Assert.Equal(1, file.Skipped);
    }

    /// <summary>A file opened in Explorer arrives as a path on the command line, quoted or not.</summary>
    [Fact]
    public void AFileOnTheCommandLineIsFound()
    {
        var folder = Directory.CreateTempSubdirectory("songless files");
        try
        {
            var path = Path.Combine(folder.FullName, "Road trip 100%.songless");
            File.WriteAllText(path, "{}");
            var line = $"\"C:\\Program Files\\Songless\\Songless.exe\" \"{path}\"";
            Assert.Equal(path, OpenMusic.Core.Support.SonglessCommand.FindFile(line)?.LocalPath);
            Assert.Null(OpenMusic.Core.Support.SonglessCommand.FindLink(line));
            // Not a full path, not there, or another kind of file.
            Assert.Null(OpenMusic.Core.Support.SonglessCommand.FindFile("\"Road trip.songless\""));
            Assert.Null(OpenMusic.Core.Support.SonglessCommand.FindFile($"\"{path}x.songless\""));
            Assert.Null(OpenMusic.Core.Support.SonglessCommand.FindFile("songless://play"));
            Assert.Equal("songless://play", OpenMusic.Core.Support.SonglessCommand.FindLink("\"Songless.exe\" songless://play")?.OriginalString);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
