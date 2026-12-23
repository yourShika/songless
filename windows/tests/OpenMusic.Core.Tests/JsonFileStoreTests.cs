using System.Text;
using System.Text.Json;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>A damaged file of the app's own is set aside and kept, never silently written over; the .bak of the last good
/// version stands in for it; a playlist (or play, or download) that can't be read leaves the others alone.</summary>
public sealed class JsonFileStoreTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "songless-files-" + Guid.NewGuid().ToString("N"));

    public JsonFileStoreTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    private string FilePath(string name) => Path.Combine(_folder, name);

    private JsonFileStore<List<string>> Store(string name = "list.json") =>
        new(FilePath(name), bytes => JsonSerializer.Deserialize<List<string>>(bytes) ?? throw new JsonException("null"), () => Noon);

    private static byte[] Json(params string[] items) => JsonSerializer.SerializeToUtf8Bytes(items.ToList());

    private string[] Broken(string stem) => Directory.GetFiles(_folder, stem + ".broken-*");

    private static Track Song(string id) => MakeTracks(1)[0] with { ProviderID = id, Title = id };

    [Fact]
    public void MissingFileIsNoProblem()
    {
        var store = Store();
        Assert.Null(store.Load());
        Assert.Null(store.Problem);
    }

    /// <summary>A save that stopped between its steps can leave only the .bak: it is read and put back, not written over.</summary>
    [Fact]
    public void MissingFileIsPutBackFromTheBak()
    {
        var store = Store();
        File.WriteAllBytes(store.BackupPath, Json("old"));
        Assert.Equal(["old"], store.Load());
        var problem = Assert.IsType<JsonFileProblem>(store.Problem);
        Assert.True(problem.WasMissing);
        Assert.True(problem.FromBackup);
        Assert.Null(problem.BrokenCopy);
        Assert.False(store.SavesBlocked);
        var again = Store();
        Assert.Equal(["old"], again.Load());
        Assert.Null(again.Problem);
    }

    [Fact]
    public void MissingFileWithADamagedBakIsNothingSaved()
    {
        var store = Store();
        File.WriteAllText(store.BackupPath, "nope");
        Assert.Null(store.Load());
        Assert.Null(store.Problem);
    }

    /// <summary>After something was removed on purpose the .bak holds the same, so it can't bring it back.</summary>
    [Fact]
    public void SaveAlsoAsBackupWritesTheBakToo()
    {
        var store = Store();
        store.Save(Json("secret"));
        store.Save(Json("other"));
        store.Save(Json(), alsoAsBackup: true);
        Assert.Equal(Json(), File.ReadAllBytes(store.FilePath));
        Assert.Equal(Json(), File.ReadAllBytes(store.BackupPath));
        store.Save(Json("next"));
        Assert.Equal(Json(), File.ReadAllBytes(store.BackupPath));
        Assert.False(File.Exists(store.BackupPath + ".tmp"));
    }

    [Fact]
    public void SavesAtomicallyAndKeepsTheLastVersionAsBak()
    {
        var store = Store();
        Assert.True(store.Save(Json("one")));
        Assert.False(File.Exists(store.BackupPath)); // nothing to keep yet
        Assert.True(store.Save(Json("two")));
        Assert.Equal(["two"], Store().Load());
        Assert.Equal(Json("one"), File.ReadAllBytes(store.BackupPath));
        Assert.False(File.Exists(store.FilePath + ".tmp"));
    }

    /// <summary>A nearly full disk has room for the new version, but not for the .bak as well (here: something is in its
    /// place). It is saved all the same, as on the iPhone, and nothing is left that takes space.</summary>
    [Fact]
    public void SavesWithoutRoomForTheBak()
    {
        var store = Store();
        store.Save(Json("one"));
        Directory.CreateDirectory(store.BackupPath);
        Assert.True(store.Save(Json("two")));
        Assert.Equal(["two"], Store().Load());
        Assert.Equal([store.FilePath], Directory.GetFiles(_folder));
    }

    [Fact]
    public void ARefusedSaveLeavesNothingBehind()
    {
        var store = Store();
        Directory.CreateDirectory(store.FilePath);
        Assert.ThrowsAny<Exception>(() => store.Save(Json("one")));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void DamagedFileIsSetAsideAndNotOverwritten()
    {
        var path = FilePath("list.json");
        File.WriteAllText(path, "[\"half a fi");
        var store = Store();
        Assert.Null(store.Load());
        var problem = Assert.IsType<JsonFileProblem>(store.Problem);
        Assert.Equal("list.json", problem.FileName);
        Assert.False(problem.FromBackup);
        Assert.False(problem.SavesBlocked);
        Assert.Equal(FilePath("list.broken-20261211-120000.json"), problem.BrokenCopy);
        Assert.Equal("[\"half a fi", File.ReadAllText(problem.BrokenCopy!));
        Assert.False(File.Exists(path));

        // The next save writes a new file; the damaged one stays as it was.
        Assert.True(store.Save(Json("new")));
        Assert.Equal(["new"], Store().Load());
        Assert.Equal("[\"half a fi", File.ReadAllText(problem.BrokenCopy!));

        // Damaged again in the same second: a second copy, the first untouched.
        File.WriteAllText(path, "{");
        var again = Store();
        again.Load();
        Assert.Equal(FilePath("list.broken-20261211-120000-2.json"), again.Problem!.BrokenCopy);
        Assert.Equal(2, Broken("list").Length);
    }

    [Fact]
    public void AByteOrderMarkIsNotDamage()
    {
        File.WriteAllBytes(FilePath("list.json"), [0xEF, 0xBB, 0xBF, .. Json("edited in Notepad")]);
        var store = Store();
        Assert.Equal(["edited in Notepad"], store.Load());
        Assert.Null(store.Problem);
        File.WriteAllText(FilePath("mixes.json"), "[" + MixJson("6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162", "First") + "]", new UTF8Encoding(true));
        Assert.Equal("First", Assert.Single(new MixStore(FilePath("mixes.json")).All).Title);
    }

    [Fact]
    public void EmptyFileCountsAsDamaged()
    {
        File.WriteAllBytes(FilePath("list.json"), []);
        var store = Store();
        Assert.Null(store.Load());
        Assert.NotNull(store.Problem?.BrokenCopy);
    }

    [Fact]
    public void DamagedFileFallsBackToTheBak()
    {
        var store = Store();
        store.Save(Json("good"));
        store.Save(Json("newer"));
        File.WriteAllText(store.FilePath, "\0\0\0garbage");

        var reopened = Store();
        Assert.Equal(["good"], reopened.Load());
        Assert.True(reopened.Problem!.FromBackup);
        Assert.Single(Broken("list"));
        // Put back as the file, so the next start finds it even if nothing is saved before then.
        Assert.Equal(["good"], Store().Load());
        Assert.Null(Store().Problem);
    }

    [Fact]
    public void DamagedFileAndDamagedBakStartEmpty()
    {
        var store = Store();
        File.WriteAllText(store.FilePath, "nope");
        File.WriteAllText(store.BackupPath, "nope either");
        Assert.Null(store.Load());
        Assert.False(store.Problem!.FromBackup);
        Assert.NotNull(store.Problem.BrokenCopy);
        Assert.False(File.Exists(store.FilePath));
    }

    [Fact]
    public void FileThatCantBeOpenedIsLeftAloneAndNotWrittenOver()
    {
        if (!OperatingSystem.IsWindows()) return; // FileShare.None is only advisory elsewhere
        var store = Store();
        store.Save(Json("kept"));
        using (new FileStream(store.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var locked = Store();
            Assert.Null(locked.Load()); // no .bak yet
            Assert.True(locked.SavesBlocked);
            Assert.Null(locked.Problem!.BrokenCopy);
            Assert.False(locked.Save(Json("would lose it")));
        }
        Assert.Equal(["kept"], Store().Load());
        Assert.Empty(Broken("list"));
    }

    [Fact]
    public void LenientDecoderKeepsTheRestAndCopiesTheFileAside()
    {
        var path = FilePath("list.json");
        File.WriteAllText(path, """["a", 1, "b"]""");
        var store = JsonFileStore<List<string>>.Lenient(path, bytes =>
        {
            using var doc = JsonDocument.Parse(bytes);
            var items = doc.RootElement.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList();
            return (items, doc.RootElement.GetArrayLength() - items.Count);
        }, () => Noon);
        Assert.Equal(["a", "b"], store.Load());
        Assert.True(store.Problem!.PartlyRead);
        Assert.Equal("""["a", 1, "b"]""", File.ReadAllText(store.Problem.BrokenCopy!));
        Assert.True(File.Exists(path)); // a copy: the file itself is still there
    }

    // MARK: The stores

    private static string MixJson(string id, string title) => $$"""
        {"created":"2026-11-01T10:00:00Z","id":"{{id}}","title":"{{title}}","updated":"2026-11-02T10:00:00Z",
         "tracks":[{"artists":[{"name":"A"}],"isExplicit":false,"isPlayable":true,"provider":"youtubeMusic","providerID":"yt-{{title}}","title":"One"}]}
        """;

    [Fact]
    public void OneBadPlaylistDoesNotDropTheOthers()
    {
        var path = FilePath("mixes.json");
        var original = "[" + MixJson("6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162", "First") + ","
            + """{"id":"not a uuid","title":"Broken","created":"2026-11-01T10:00:00Z","tracks":[]}""" + ","
            + """{"id":"7B2F3C2E-0B7D-4E59-9C4A-1D2E3F405163","title":"Bad song","created":"2026-11-01T10:00:00Z","tracks":[{"provider":"spotify","providerID":"x","title":null}]}""" + ","
            + MixJson("8C3F3C2E-0B7D-4E59-9C4A-1D2E3F405164", "Last") + "]";
        File.WriteAllText(path, original);

        var store = new MixStore(path, () => Noon);
        // A song that can't be read costs only itself: its playlist stays (audit 2026-12-20, BUG-27).
        Assert.Equal(["First", "Bad song", "Last"], store.All.Select(m => m.Title));
        Assert.Empty(store.All[1].Tracks);
        Assert.True(store.Problem!.PartlyRead);
        var copy = store.Problem.BrokenCopy!;
        Assert.Equal(original, File.ReadAllText(copy));

        // What was read is written back at once: the next start reads a clean file and makes no second copy.
        var reopened = new MixStore(path, () => Noon);
        Assert.Null(reopened.Problem);
        Assert.Equal(["First", "Bad song", "Last"], reopened.All.Select(m => m.Title));
        Assert.Single(Broken("mixes"));

        // A change writes what was read; the copy keeps all four.
        store.Create("New");
        Assert.Equal(["First", "Bad song", "Last", "New"], new MixStore(path).All.Select(m => m.Title));
        Assert.Equal(original, File.ReadAllText(copy));
    }

    [Fact]
    public void DamagedMixesJsonIsSetAsideAndTheBakUsed()
    {
        var path = FilePath("mixes.json");
        var first = new MixStore(path, () => Noon);
        first.Create("Kept");
        first.Create("Newest"); // mixes.json.bak now holds the list with "Kept" only
        File.WriteAllText(path, "[{\"id\": ");

        var store = new MixStore(path, () => Noon);
        Assert.Equal(["Kept"], store.All.Select(m => m.Title));
        Assert.True(store.Problem!.FromBackup);
        Assert.Equal("[{\"id\": ", File.ReadAllText(store.Problem.BrokenCopy!));
        Assert.NotNull(store.LoadError);
    }

    [Fact]
    public void DamagedMixesJsonWithoutBakIsNotOverwritten()
    {
        var path = FilePath("mixes.json");
        File.WriteAllText(path, "not json at all");
        var store = new MixStore(path, () => Noon);
        Assert.Empty(store.All);
        Assert.False(store.Problem!.FromBackup);
        store.Create("After");
        Assert.Equal(["After"], new MixStore(path).All.Select(m => m.Title));
        Assert.Equal("not json at all", File.ReadAllText(store.Problem.BrokenCopy!));
    }

    [Fact]
    public void PlayLogLeavesOutABadPlay()
    {
        var path = FilePath("play-log.json");
        File.WriteAllText(path, """
        [{"track":{"artists":[{"name":"A"}],"isExplicit":false,"isPlayable":true,"provider":"youtubeMusic","providerID":"yt1","title":"One"},"at":786700000,"seconds":180},
         {"track":null,"at":786700100,"seconds":180},
         {"track":{"artists":[{"name":"B"}],"provider":"spotify","providerID":"sp1","title":"Two"},"at":"yesterday","seconds":200},
         {"track":{"artists":[{"name":"C"}],"isExplicit":false,"isPlayable":true,"provider":"spotify","providerID":"sp2","title":"Three"},"at":786600000,"seconds":200}]
        """);
        var log = new PlayLog(path, TimeSpan.FromMinutes(5)); // written back at once, not after the delay
        Assert.Equal(["spotify:sp2", "youtubeMusic:yt1"], log.Plays.Select(p => p.Track.Id));
        Assert.True(log.Problem!.PartlyRead);
        Assert.True(File.Exists(log.Problem.BrokenCopy));

        var reopened = new PlayLog(path);
        Assert.Null(reopened.Problem);
        Assert.Equal(["spotify:sp2", "youtubeMusic:yt1"], reopened.Plays.Select(p => p.Track.Id));
        Assert.Single(Broken("play-log"));
    }

    [Fact]
    public void ClearedPlaysDoNotStayInTheBak()
    {
        var path = FilePath("play-log.json");
        var log = new PlayLog(path, clock: () => Noon.AddMinutes(6)); // what played until then is cleared
        log.Record(new PlayedTrack(Song("a"), Noon));
        log.Record(new PlayedTrack(Song("b"), Noon.AddMinutes(5)));
        Assert.Contains("\"a\"", File.ReadAllText(path + ".bak"));
        log.ForgetAll();
        Assert.True(new PlayLog(path).IsEmpty);
        Assert.Empty(JsonSerializer.Deserialize<List<JsonElement>>(File.ReadAllText(path + ".bak"))!);

        log.Record(new PlayedTrack(Song("c"), Noon.AddMinutes(10)));
        log.Record(new PlayedTrack(Song("d"), Noon.AddMinutes(15)));
        log.Forget([new PlayedTrack(Song("d"), Noon.AddMinutes(15))]);
        Assert.DoesNotContain("\"d\"", File.ReadAllText(path + ".bak"));
        Assert.Equal(["youtubeMusic:c"], new PlayLog(path).Plays.Select(p => p.Track.Id));
    }

    [Fact]
    public void DamagedPlayLogIsSetAside()
    {
        var path = FilePath("play-log.json");
        File.WriteAllText(path, "{\"oops\":");
        var log = new PlayLog(path);
        Assert.True(log.IsEmpty);
        Assert.NotNull(log.Problem!.BrokenCopy);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void DamagedDownloadsIndexIsSetAsideAndBadEntriesLeftOut()
    {
        var folder = Path.Combine(_folder, "Downloads");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "a.m4a"), [1]);
        File.WriteAllBytes(Path.Combine(folder, "b.m4a"), [1]);
        var index = Path.Combine(folder, DownloadStore.IndexFileName);
        File.WriteAllText(index, """
        [{"track":{"artists":[{"name":"A"}],"provider":"youtubeMusic","providerID":"a","title":"A"},"file":"a.m4a","bytes":1,"date":"2026-12-01T10:00:00Z"},
         {"track":{"artists":[{"name":"B"}],"provider":"youtubeMusic","providerID":"b","title":"B"},"file":"b.m4a","bytes":"lots","date":"2026-12-01T10:00:00Z"}]
        """);
        var store = new DownloadStore(folder);
        Assert.Equal(["youtubeMusic:a"], store.All.Select(s => s.Id));
        Assert.True(store.Problem!.PartlyRead);
        Assert.Contains("\"lots\"", File.ReadAllText(store.Problem.BrokenCopy!));
        var reopened = new DownloadStore(folder);
        Assert.Null(reopened.Problem);
        Assert.Equal(["youtubeMusic:a"], reopened.All.Select(s => s.Id));
        Assert.Single(Directory.GetFiles(folder, "downloads.broken-*"));

        // The write-back kept the index as it was in downloads.json.bak: a damaged index now falls back to it.
        File.WriteAllText(index, "[");
        var damaged = new DownloadStore(folder);
        Assert.Equal(["youtubeMusic:a"], damaged.All.Select(s => s.Id));
        Assert.True(damaged.Problem!.FromBackup);
        Assert.False(damaged.Problem.PartlyRead);
        Assert.Equal("[", File.ReadAllText(damaged.Problem.BrokenCopy!));

        File.Delete(index + ".bak");
        File.WriteAllText(index, "[");
        var lost = new DownloadStore(folder);
        Assert.Equal(0, lost.Count);
        Assert.False(lost.Problem!.FromBackup);
    }

    [Fact]
    public void DamagedQueueIsSetAsideAndTheBakRestored() => OnMain(() =>
    {
        var path = FilePath("queue.json");
        var store = new QueueStore(path);
        var player = new PlayerController(new ManualScheduler());
        player.Load(MakeTracks(3).Select(t => new QueueEntry(t)).ToList(), 1, 0, false, RepeatMode.Off, autoplay: false);
        store.Save(player.Snapshot());
        store.Save(player.Snapshot());
        File.WriteAllText(path, "{\"version\":1,\"queue\":[nul");

        var reopened = new QueueStore(path);
        var snapshot = reopened.Load();
        Assert.NotNull(snapshot);
        Assert.Equal(3, snapshot.Queue.Count);
        Assert.True(reopened.Problem!.FromBackup);
        Assert.StartsWith("queue.broken-", Path.GetFileName(reopened.Problem.BrokenCopy));
        return Task.CompletedTask;
    });

    [Fact]
    public void ANewerVersionsQueueIsNotTreatedAsDamaged()
    {
        var path = FilePath("queue.json");
        File.WriteAllText(path, """{"version":99,"queue":[],"position":0,"shuffle":false,"repeatMode":"off","recentlyPlayed":[],"savedAt":0}""");
        var store = new QueueStore(path);
        Assert.Null(store.Load());
        Assert.Null(store.Problem);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void LibrarySyncStartsOverAfterADamagedFile()
    {
        var state = FilePath("library-hub.json");
        File.WriteAllText(state, """{"revision":42,"mixes":{"6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162":1800000000}}""");
        Assert.Equal(42, new LibrarySync(new MixStore(null), new PlayLog(null), state).Revision);
        var fresh = new LibrarySync(new MixStore(null), new PlayLog(null), state, startOver: true);
        Assert.Equal(0, fresh.Revision);
        Assert.Empty(fresh.Known);
        // Written at once: a start that doesn't reach the hub first still fetches everything the next time.
        var next = new LibrarySync(new MixStore(null), new PlayLog(null), state);
        Assert.Equal(0, next.Revision);
        Assert.Empty(next.Known);
    }

    [Fact]
    public void ClearedHistoryDoesNotStayInTheQueueBak() => OnMain(() =>
    {
        var path = FilePath("queue.json");
        var store = new QueueStore(path);
        var player = new PlayerController(new ManualScheduler());
        player.Load(MakeTracks(3).Select(t => new QueueEntry(t)).ToList(), 0, 0, false, RepeatMode.Off, autoplay: false);
        player.MergeHistory([new PlayedTrack(Song("heard"), Noon)]);
        store.Save(player.Snapshot(), 1);
        store.Save(player.Snapshot(), 2);
        Assert.Contains("heard", File.ReadAllText(path + ".bak"));

        player.ClearHistory();
        store.ReplaceBackupFrom(3);
        Assert.False(store.Save(player.Snapshot(), 2)); // an older snapshot is still dropped
        store.Save(player.Snapshot(), 3);
        Assert.DoesNotContain("heard", File.ReadAllText(path + ".bak"));
        store.Save(player.Snapshot(), 4);
        Assert.DoesNotContain("heard", File.ReadAllText(path + ".bak"));
        return Task.CompletedTask;
    });

    [Fact]
    public void WriteSurvivesAMissingTarget()
    {
        var path = FilePath(Path.Combine("sub", "x.json"));
        JsonFileStore<object>.Write(path, Encoding.UTF8.GetBytes("[]"));
        JsonFileStore<object>.Write(path, Encoding.UTF8.GetBytes("[1]"));
        Assert.Equal("[1]", File.ReadAllText(path));
        Assert.Equal("[]", File.ReadAllText(path + ".bak"));
    }
}
