using System.Diagnostics;
using System.Text.Json;
using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>What playlists fill, tidy and sort themselves by: SameSongs, SmartPlaylist, PlaylistLink and FlowOrder. Swift
/// twins: SameSongsTests, SmartPlaylistTests, LinkedPlaylistTests, FlowOrderTests; all read the same fixtures.</summary>
public class PlaylistToolsTests
{
    private static JsonElement Read(string name) => JsonDocument.Parse(T.Fixture("swift/" + name)).RootElement;

    private static Track Song(string service, string id, string title = "T", string artists = "A", double? seconds = 200) => new()
    {
        ProviderID = id, Provider = ProviderIdExtensions.Parse(service)!.Value, Title = title, Duration = seconds,
        Artists = [.. artists.Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(a => new ArtistRef { Name = a })],
    };

    private static double? Number(JsonElement value) => value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    // MARK: The same song

    [Fact]
    public void TheSameSongMoreThanOnce()
    {
        foreach (var test in Read("same-songs").GetProperty("cases").EnumerateArray())
        {
            var songs = test.GetProperty("songs").EnumerateArray()
                .Select(s => Song(s[0].GetString()!, s[1].GetString()!, s[2].GetString()!, s[3].GetString()!, Number(s[4]))).ToList();
            var found = SameSongs.Find(songs);
            Assert.True(Groups(test, "duplicates") == Text(found.Duplicates), $"{test.GetProperty("name")}: duplicates {Text(found.Duplicates)}");
            Assert.True(Groups(test, "versions") == Text(found.Versions), $"{test.GetProperty("name")}: versions {Text(found.Versions)}");
        }
        static string Groups(JsonElement test, string key) =>
            Text(test.GetProperty(key).EnumerateArray().Select(g => (IReadOnlyList<int>)[.. g.EnumerateArray().Select(i => i.GetInt32())]));
        static string Text(IEnumerable<IReadOnlyList<int>> groups) => string.Join(" ", groups.Select(g => $"[{string.Join(",", g)}]"));
    }

    [Fact]
    public void SongsWhoseRecordingIsThereAreNotNew()
    {
        foreach (var test in Read("same-songs").GetProperty("more").EnumerateArray())
        {
            List<Track> Songs(string key) => [.. test.GetProperty(key).EnumerateArray()
                .Select(s => Song(s[0].GetString()!, s[1].GetString()!, s[2].GetString()!, s[3].GetString()!, Number(s[4])))];
            Assert.Equal(test.GetProperty("fresh").EnumerateArray().Select(i => i.GetString()!), SameSongs.NotAmong(Songs("have"), Songs("songs")).Select(t => t.ProviderID));
        }
        // A stand-in in the queue is the song it plays for.
        var standIn = StandIns.StandIn(Song("youtubeMusic", "9", "Some Upload", "A Channel", 230), Song("spotify", "1", "Song", "Band", 200));
        Assert.Empty(SameSongs.NotAmong([standIn], [Song("spotify", "1", "Song", "Band", 200)]));
    }

    [Fact]
    public void ASongIsKnownByWhatItIsCalledNow()
    {
        // Names are kept by id: another title or artist under the same id counts at once.
        List<Track> songs = [Song("spotify", "kept", "Hello", "Adele"), Song("youtubeMusic", "other", "Hello", "Adele")];
        Assert.Single(SameSongs.Recordings(songs));
        Assert.Equal(2, SameSongs.Recordings([songs[0] with { Title = "Goodbye" }, songs[1]]).Count);
        Assert.Equal(2, SameSongs.Recordings([songs[0] with { Artists = [new ArtistRef { Name = "Lionel Richie" }] }, songs[1]]).Count);
        Assert.Single(SameSongs.Recordings(songs));
    }

    [Fact]
    public void ACopyThatCantBePlayedIsWorthLess()
    {
        var gone = Song("spotify", "1") with { IsPlayable = false };
        var fine = Song("spotify", "2");
        int Worth(Track t, bool downloaded = false, bool failed = false, bool liked = false) => SameSongs.Worth(t, downloaded, failed, liked);
        // Its service still lists it, but the download said it can't be played.
        Assert.True(Worth(fine) > Worth(fine, failed: true, liked: true));
        Assert.True(Worth(fine) > Worth(gone, liked: true));
        // What is on this device plays, whatever became of it.
        Assert.True(Worth(gone, downloaded: true) > Worth(fine, liked: true));
        Assert.True(SameSongs.Plays(gone, isDownloaded: true, isFailed: true) && !SameSongs.Plays(fine, isDownloaded: false, isFailed: true));
    }

    [Fact]
    public void ASongOnSeveralServicesIsOneRow()
    {
        List<Track> list = [Song("spotify", "1", "Hello"), Song("youtubeMusic", "2", "Other", "B"), Song("youtubeMusic", "3", "Hello"), Song("soundcloud", "4", "Hello"),
            Song("spotify", "5", "Goodbye"), Song("spotify", "6", "Hello"), Song("youtubeMusic", "7", "Hello")];
        var rows = SameSongs.OneRow(list, t => t.Provider == ProviderId.YouTubeMusic ? 2 : 1);
        Assert.Equal(["youtubeMusic:3", "youtubeMusic:2", "spotify:5", "youtubeMusic:7"], rows.Select(r => r.Id));
        Assert.Equal([ProviderId.Spotify, ProviderId.SoundCloud], SameSongs.AlsoOn(rows[0]));
        Assert.Empty(SameSongs.AlsoOn(rows[1]));
        Assert.Equal(3, SameSongs.OneRow([.. list.Where(t => t.Provider == ProviderId.Spotify)], _ => 1).Count);
        // Downloads leave the same ones out, without noting copies for a row that isn't shown.
        Assert.Equal(["spotify:1", "spotify:6", "youtubeMusic:3", "youtubeMusic:7"], SameSongs.LeftOut(list, t => t.Provider == ProviderId.SoundCloud ? 2 : 1).Order());
        Assert.Empty(SameSongs.Copies(list[3]));
        Assert.Equal(list.Select(t => t.Id).Except(rows.Select(r => r.Id)).Order(), SameSongs.LeftOut(list, t => t.Provider == ProviderId.YouTubeMusic ? 2 : 1).Order());
    }

    [Fact]
    public void TheNextPagesOfAListHaveEachSongOnce()
    {
        List<Track> Songs(JsonElement list) => [.. list.EnumerateArray().Select(s =>
            Song(s[0].GetString()!, s[1].GetString()!, s[2].GetString()!, s[3].GetString()!, Number(s[4])) with { IsPlayable = s.GetArrayLength() == 5 })];
        foreach (var test in Read("same-songs").GetProperty("later").EnumerateArray())
        {
            var here = test.TryGetProperty("here", out var ids) ? ids.EnumerateArray().Select(i => i.GetString()!).ToHashSet() : null;
            Assert.Equal(test.GetProperty("follow").EnumerateArray().Select(f => f.GetString()!),
                SameSongs.WithoutCopies(Songs(test.GetProperty("songs")), Songs(test.GetProperty("have")), here is null ? null : t => here.Contains(t.ProviderID)).Select(t => t.ProviderID));
        }
        Assert.Empty(SameSongs.WithoutCopies([], [Song("spotify", "1", "Hello")]));
    }

    [Fact]
    public void TheBestCopyIsTheFirstOfTheWorthiest()
    {
        Assert.Equal(4, SameSongs.Best([1, 4, 6], i => i == 1 ? 0 : 5));
        Assert.Equal(1, SameSongs.Best([1, 4, 6], _ => 5));
    }

    // MARK: Smart playlists

    private static (SmartPool Pool, long Now, string Day, string Seed) Pool(JsonElement root)
    {
        var now = root.GetProperty("now").GetInt64();
        var songs = root.GetProperty("songs").EnumerateArray().Select(s =>
        {
            var id = s.GetProperty("id").GetString()!.Split(':');
            var track = Song(id[0], id[1], s.GetProperty("title").GetString()!, s.GetProperty("artist").GetString()!, Number(s.GetProperty("seconds")))
                with { IsPlayable = !s.TryGetProperty("playable", out _) };
            return new SmartSong(track, [.. s.GetProperty("plays").EnumerateArray().Select(d => now - d.GetInt64() * 86_400)], s.TryGetProperty("liked", out _),
                s.TryGetProperty("downloaded", out _), now - s.GetProperty("added").GetInt64() * 86_400, s.TryGetProperty("bpm", out var bpm) ? bpm.GetDouble() : null,
                s.TryGetProperty("key", out var key) ? SongTraits.KeyOfCamelot(key.GetString()) : null, s.TryGetProperty("energy", out var energy) ? energy.GetDouble() : null);
        });
        return (new SmartPool(songs), now, root.GetProperty("day").GetString()!, root.GetProperty("seed").GetString()!);
    }

    private static SmartRules Rules(JsonElement json) => json.Deserialize(SmartRules.Shared.Type)!;

    [Fact]
    public void RulesFindTheirSongs()
    {
        var root = Read("smart-playlists");
        var (pool, now, day, seed) = Pool(root);
        var wrong = new List<string>();
        foreach (var test in root.GetProperty("cases").EnumerateArray())
        {
            var rules = Rules(test.GetProperty("rules"));
            var found = string.Join(" ", SmartPlaylist.Find(rules, pool, now, day, seed).Select(t => t.Id));
            if (string.Join(" ", test.GetProperty("found").EnumerateArray().Select(f => f.GetString())) != found) wrong.Add($"error in {test.GetProperty("name")}: {found}");
            Assert.Equal(!test.TryGetProperty("understood", out _), rules.IsUnderstood);
            // As the hub gets them they are read the same again.
            Assert.Equal(rules, Rules(JsonSerializer.SerializeToElement(rules, SmartRules.Shared.Type)));
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public void TheRandomOrderLastsADay()
    {
        var root = Read("smart-playlists");
        var (pool, now, _, _) = Pool(root);
        var rules = SmartRules.Of(SmartOrder.Random, null, SmartRule.Of(SmartKind.Played) with { Count = 1 });
        string Find(string day, string seed) => string.Join(" ", SmartPlaylist.Find(rules, pool, now, day, seed).Select(t => t.Id));
        Assert.Equal(Find("2027-01-15", "x"), Find("2027-01-15", "x"));
        Assert.True(Enumerable.Range(1, 9).Select(d => Find($"2027-01-0{d}", "x")).Distinct().Count() > 1);
        Assert.True(Enumerable.Range(1, 9).Select(d => Find("2027-01-15", $"{d}")).Distinct().Count() > 1);
        Assert.Equal("2026-03-04", SmartPlaylist.Day(new DateTimeOffset(2026, 3, 4, 23, 59, 0, TimeSpan.FromHours(2))));
    }

    [Fact]
    public void SongsTakenOutAreRememberedAndComeBack()
    {
        var rules = SmartRules.Of(SmartOrder.Newest, 100, SmartRule.Of(SmartKind.Liked));
        var less = rules.LeaveOut(["a", "b", "a"]);
        Assert.Equal(["a", "b"], less.Without!);
        Assert.False(less.AsksTheSame(rules));
        Assert.True((less with { Filled = 5 }).AsksTheSame(less));
        Assert.Equal(["b"], less.TakeBack(["a"]).Without!);
        Assert.Equal(rules, less.TakeBack(["a", "b"]));
        Assert.Equal(SmartRules.MostLeftOut, rules.LeaveOut(Enumerable.Range(0, 1200).Select(i => $"{i}")).Without!.Count);
        Assert.Equal("1199", rules.LeaveOut(Enumerable.Range(0, 1200).Select(i => $"{i}")).Without![^1]);
    }

    // MARK: Keep Linked

    [Fact]
    public void ALinkTakesWhatIsNewAndKnowsWhatIsGone()
    {
        static List<string>? Ids(JsonElement value) => value.ValueKind == JsonValueKind.String ? [.. value.GetString()!.Select(c => $"spotify:{c}")] : null;
        static string Text(IEnumerable<string>? ids) => ids is null ? "none" : string.Concat(ids.Select(id => id[^1..]));
        var root = Read("linked-playlists");
        foreach (var test in root.GetProperty("compare").EnumerateArray())
        {
            var name = test.GetProperty("name").GetString();
            var link = new PlaylistLink
            {
                Source = new LinkSource { Provider = "spotify", Id = "p", Title = "P" }, Removed = test.GetProperty("removed").GetString()!,
                Version = "v1", Songs = Ids(test.GetProperty("songs")), Own = test.TryGetProperty("own", out var own) ? Ids(own) : null, Gone = Ids(test.GetProperty("gone")),
            };
            var change = link.Compare(test.GetProperty("there").GetString()!.Select(c => Song("spotify", $"{c}")), test.GetProperty("whole").GetBoolean(),
                Ids(test.GetProperty("here"))!, "v2", 77);
            var after = test.GetProperty("after");
            Assert.True(test.GetProperty("add").GetString() == Text(change.Add.Select(t => t.Id)), $"{name}: add {Text(change.Add.Select(t => t.Id))}");
            Assert.True(test.GetProperty("remove").GetString() == Text(change.Remove), $"{name}: remove {Text(change.Remove)}");
            Assert.True(Text(Ids(after.GetProperty("songs"))) == Text(change.Link.Songs), $"{name}: songs {Text(change.Link.Songs)}");
            Assert.True(Text(after.TryGetProperty("own", out var kept) ? Ids(kept) : null) == Text(change.Link.Own), $"{name}: own {Text(change.Link.Own)}");
            Assert.True(Text(Ids(after.GetProperty("gone"))) == Text(change.Link.Gone), $"{name}: gone {Text(change.Link.Gone)}");
            Assert.Equal(after.GetProperty("version").GetString(), change.Link.Version);
            Assert.Equal(77, change.Link.Checked);
        }
        foreach (var test in root.GetProperty("due").EnumerateArray())
        {
            var link = new PlaylistLink
            {
                Source = new LinkSource { Provider = "spotify", Id = "p", Title = "P" }, Daily = test.GetProperty("daily").ValueKind == JsonValueKind.True ? true : null,
                Checked = (long?)Number(test.GetProperty("checked")),
            };
            Assert.True(test.GetProperty("due").GetBoolean() == link.IsDue(test.GetProperty("now").GetInt64(), test.GetProperty("opened").GetBoolean(),
                test.TryGetProperty("tried", out var tried) ? tried.GetInt64() : null), test.ToString());
        }
    }

    [Fact]
    public void ChosenSongsArentAskedAboutAgain()
    {
        var link = new PlaylistLink { Source = new LinkSource { Provider = "spotify", Id = "p", Title = "P" }, Gone = ["a", "b"] };
        Assert.Equal(["b"], link.Settle(["a", "x"]).Gone!);
        Assert.Null(link.Settle(["a", "b"]).Gone);
    }

    [Fact]
    public void AnotherChoiceIsMadeForWaitingSongsToo()
    {
        var link = new PlaylistLink { Source = new LinkSource { Provider = "spotify", Id = "p", Title = "P" }, Gone = ["a", "b"] };
        var (asked, none) = link.With(LinkRemoval.Ask);
        Assert.True(asked.Gone is ["a", "b"] && none.Count == 0);
        var (kept, stay) = link.With(LinkRemoval.Keep);
        Assert.True(kept is { Gone: null, Removed: "keep" } && stay.Count == 0);
        var (removed, go) = link.With(LinkRemoval.Remove);
        Assert.True(removed is { Gone: null, Removed: "remove" });
        Assert.Equal(["a", "b"], go);
    }

    // MARK: Records

    /// <summary>Both collections come through the hub's and the backup's form, and bad entries don't count.</summary>
    [Fact]
    public void RulesAndLinksAreSharedRecords()
    {
        var store = new SharedRecordStore(null, now: () => 1000);
        var rules = store.Get(SmartRules.Shared);
        var links = store.Get(PlaylistLink.Shared);
        Assert.True(rules.Set("M1", SmartRules.Of(SmartOrder.Random, 50, SmartRule.Of(SmartKind.Artist) with { Text = "X", Not = true }) with { Filled = 9 }).IsDone());
        Assert.True(links.Set("M2", new PlaylistLink { Source = new LinkSource { Provider = "spotify", Id = "p", Title = "P" }, Daily = true, Songs = ["spotify:1"] }).IsDone());
        var backup = store.Backup();
        Assert.Equal("""{"all":true,"filled":9,"limit":50,"order":"random","rules":[{"kind":"artist","not":true,"text":"X"}]}""", backup["rule"]["M1"]);
        Assert.Equal("""{"daily":true,"removed":"ask","songs":["spotify:1"],"source":{"id":"p","provider":"spotify","title":"P"}}""", backup["link"]["M2"]);
        var other = new SharedRecordStore(null, now: () => 2000);
        Assert.Equal(2, other.Restore(backup));
        Assert.Equal(rules.Get("M1"), other.Get(SmartRules.Shared).Get("M1"));
        Assert.Equal(["spotify:1"], other.Get(PlaylistLink.Shared).Get("M2")!.Songs!);
    }

    /// <summary>What another app or an edited backup wrote: a record that can't be used isn't one, a damaged list counts as
    /// none.</summary>
    [Fact]
    public void DamagedRulesAndLinks()
    {
        var store = new SharedRecordStore(null, now: () => 1000);
        var (rules, links) = (store.Get(SmartRules.Shared), store.Get(PlaylistLink.Shared));
        Assert.Equal(6, store.Restore(new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["rule"] = new Dictionary<string, string> { ["A"] = """{"rules":[null]}""", ["B"] = """{"rules":[{"kind":"liked"}],"without":["a",null]}""", ["C"] = """{"rules":[{"kind":"liked"}],"without":["a"],"order":"newest"}""" },
            ["link"] = new Dictionary<string, string>
            {
                ["A"] = """{"source":{"provider":"spotify","id":"p","title":"P"},"songs":[null],"gone":5,"own":["x"]}""", ["B"] = """{"source":null}""",
                ["C"] = """{"source":{"provider":"spotify","id":"p","title":"P"},"songs":["a"],"own":[1],"gone":["b"]}""",
            },
        }));
        Assert.Null(rules.Get("A"));
        Assert.True(rules.Get("B") is { Without: null, Rules.Count: 1 });
        Assert.Equal(["a"], rules.Get("C")!.Without!);
        Assert.Equal(2, rules.All.Count);
        Assert.True(links.Get("A") is { Songs: null, Gone: null, Own: ["x"] });
        Assert.Null(links.Get("B"));
        Assert.True(links.Get("C") is { Songs: ["a"], Own: null, Gone: ["b"] });
    }

    [Fact]
    public void RecordsOfDeletedPlaylistsMakeRoom()
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds(1_000_000_000_000);
        var store = new SharedRecordStore(null, now: () => now.ToUnixTimeMilliseconds());
        var links = store.Get(PlaylistLink.Shared);
        var mixes = new MixStore(null, clock: () => now);
        var link = new PlaylistLink { Source = new LinkSource { Provider = "spotify", Id = "p", Title = "P" } };
        void Link(Guid id) => links.Set(SharedRecords.MixId(id), link);
        var (here, recent, gone) = (mixes.Create("Here").Id, mixes.Create("Recent").Id, mixes.Create("Gone").Id);
        foreach (var id in new[] { here, recent, gone }) Link(id);
        while (links.Count < links.Cap - 1) Link(Guid.NewGuid()); // of playlists that didn't come from the other device yet
        mixes.Delete(recent);
        mixes.Delete(gone);
        mixes.DeleteForGood([.. mixes.RecentlyDeleted.Where(k => k.Mix.Id == gone)]);
        // Not full: nothing goes.
        Assert.True(mixes.MakeRoom(links) && links.Contains(SharedRecords.MixId(gone)));
        Link(Guid.NewGuid());
        Assert.Equal(SharedWrite.Full, links.Set(SharedRecords.MixId(Guid.NewGuid()), link));
        Assert.True(mixes.MakeRoom(links));
        Assert.Equal(links.Cap - 1, links.Count);
        Assert.False(links.Contains(SharedRecords.MixId(gone)));
        Link(Guid.NewGuid());
        Assert.False(mixes.MakeRoom(links));
        // After a month the others won't come anymore.
        now = now.AddDays(31);
        Link(here);
        Assert.True(mixes.MakeRoom(links));
        Assert.Equal([SharedRecords.MixId(here)], links.All.Keys);
    }

    // MARK: Sort for Flow

    [Fact]
    public void SortedForFlow()
    {
        var root = Read("flow-order");
        var wrong = new List<string>();
        foreach (var test in root.GetProperty("cases").EnumerateArray())
        {
            var songs = test.GetProperty("songs").EnumerateArray().Select(s => s.ValueKind == JsonValueKind.Null
                ? new FlowOrder.Song("", IsMeasured: false)
                : new FlowOrder.Song(s[0].GetString()!, Number(s[1]), Number(s[2]), s[3].GetDouble(), s[4].GetDouble(), (int?)Number(s[5]))).ToList();
            var result = FlowOrder.Arrange(songs, test.GetProperty("keepsStart").GetBoolean());
            var name = test.GetProperty("name").GetString();
            if (!test.GetProperty("order").EnumerateArray().Select(i => i.GetInt32()).SequenceEqual(result.Order)
                || (test.GetProperty("before").GetInt32(), test.GetProperty("after").GetInt32()) != (result.Before, result.After))
                wrong.Add($"error in {name}: {string.Join(", ", result.Order)}; {result.Before} -> {result.After}");
            Assert.Equal(test.TryGetProperty("unmeasured", out var some) ? some.EnumerateArray().Select(i => i.GetInt32()) : [], result.Unmeasured);
        }
        var long_ = root.GetProperty("long");
        var many = FlowOrder.Arrange(Many(long_.GetProperty("count").GetInt32()), keepsStart: true);
        if (!long_.GetProperty("order").EnumerateArray().Select(i => i.GetInt32()).SequenceEqual(many.Order)) wrong.Add($"error in long: {string.Join(", ", many.Order)}");
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Assert.True(many.After > many.Before, $"{many.Before} -> {many.After}");
    }

    private static List<FlowOrder.Song> Many(int count) => [.. Enumerable.Range(0, count).Select(i =>
    {
        double? bpm = i % 9 == 8 ? null : 80 + i * 37 % 97;
        return new FlowOrder.Song($"{i % 7}", bpm, bpm, i * 13 % 10 / 10.0, i * 7 % 10 / 10.0);
    })];

    // MARK: Long lists

    /// <summary>Five thousand songs are no reason to wait.</summary>
    [Fact]
    public void FiveThousandSongs()
    {
        var songs = Enumerable.Range(0, 5000).Select(i => Song(i % 2 == 0 ? "spotify" : "youtubeMusic", $"{i}", $"Song {i / 2}", $"Artist {i / 2 % 300}", 180 + i / 2 % 90)).ToList();
        var watch = Stopwatch.StartNew();
        var found = SameSongs.Find(songs);
        Assert.Equal(2500, found.Duplicates.Count);
        var pool = new SmartPool(songs.Select((s, i) => new SmartSong(s, [i, i + 5000], i % 3 == 0)));
        for (var i = 0; i < 10; i++) Assert.Equal(1000, SmartPlaylist.Find(SmartRules.Of(SmartOrder.Random, null, SmartRule.Of(SmartKind.Played)), pool, 1_000_000, $"{i}", "x").Count);
        Assert.Equal(5000, FlowOrder.Arrange(Many(5000), keepsStart: false).Order.Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"{watch.Elapsed}");
    }

    // MARK: The playlist itself

    [Fact]
    public void AllSongsOfAPlaylistAtOnce()
    {
        var store = new MixStore(null);
        var id = store.Create("M", [Song("spotify", "1"), Song("spotify", "2")]).Id;
        var changes = 0;
        store.LocalChanged += () => changes++;
        Assert.False(store.SetTracks(id, [Song("spotify", "1"), Song("spotify", "2"), Song("spotify", "1")]));
        Assert.Equal(0, changes);
        Assert.True(store.SetTracks(id, [Song("spotify", "2"), Song("spotify", "3")]));
        Assert.Equal(1, changes);
        Assert.Empty(store.Versions(id));
        Assert.True(store.SetTracks(id, [Song("spotify", "3")], keep: true));
        Assert.Equal(["spotify:2", "spotify:3"], Assert.Single(store.Versions(id)).Mix.Tracks.Select(t => t.Id));
        Assert.False(store.SetTracks(Guid.NewGuid(), []));
    }

    [Fact]
    public void PinnedPlaylistsTakeANewOrder()
    {
        var store = new MixStore(null);
        var (a, b, c) = (store.Create("A").Id, store.Create("B").Id, store.Create("C").Id);
        store.SetPinned(a, true);
        store.SetPinned(b, true);
        store.SetPinTimes(new Dictionary<Guid, DateTimeOffset> { [b] = DateTimeOffset.FromUnixTimeMilliseconds(5999), [c] = DateTimeOffset.UtcNow });
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(5), store.Get(b)!.Pinned);
        Assert.Null(store.Get(c)!.Pinned);
    }
}
