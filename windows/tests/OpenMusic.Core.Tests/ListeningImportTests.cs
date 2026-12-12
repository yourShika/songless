using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Xunit;

namespace OpenMusic.Core.Tests;

/// <summary>Listening histories from Spotify and Google, with made-up songs. The Swift twin is
/// Tests/SonglessLogicTests/ListeningImportTests.swift; both read Fixtures/swift/listening-import.json,
/// imported-history.json and zip-files.json.</summary>
public sealed class ListeningImportTests
{
    private static JsonObject Json(string name) => (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", name + ".json")))!;

    private static IEnumerable<string> Text(ImportedHistory history) => history.Plays.Select(p =>
        history.Songs[p.Song] is var s ? $"{p.Start}|{p.Seconds}|{s.Provider.RawValue()}|{s.TrackId}|{s.Artist}|{s.Title}|{s.Album}" : "");

    private static IEnumerable<string> Strings(JsonNode? list) => list!.AsArray().Select(n => (string)n!);

    [Fact]
    public void Reads_every_kind()
    {
        foreach (var c in Json("listening-import")["cases"]!.AsArray())
        {
            var name = (string)c!["name"]!;
            var reading = new ListeningImport(c["privateTimes"]?.AsArray()
                .Select(t => (DateTimeOffset.FromUnixTimeSeconds((long)t![0]!), DateTimeOffset.FromUnixTimeSeconds((long)t[1]!))).ToList());
            var files = Strings(c["files"]).ToList();
            var found = files.Count(file => reading.Add(Encoding.UTF8.GetBytes(file), TimeZoneInfo.Utc));
            Assert.True(found == ((int?)c["files_found"] ?? files.Count), name);
            Assert.Equal(found, reading.Files);
            Assert.Equal((name, (int)c["short"]!, (int)c["notSongs"]!, (int)c["hidden"]!, (int)c["unreadable"]!, (int?)c["skippedSoon"] ?? 0),
                (name, reading.Short, reading.NotSongs, reading.Hidden, reading.Unreadable, reading.SkippedSoon));
            Assert.Equal(Strings(c["plays"]), reading.History("x") is { } history ? Text(history) : []);
        }
    }

    [Fact]
    public void Times()
    {
        foreach (var c in Json("listening-import")["times"]!.AsArray()) Assert.Equal((long?)c![1], ListeningImport.Seconds((string)c[0]!));
        foreach (var c in Json("listening-import")["words"]!.AsArray()) Assert.Equal((long?)c![1], ListeningImport.SecondsInWords((string)c[0]!, TimeZoneInfo.Utc));
    }

    [Fact]
    public void Joins_with_the_log()
    {
        var json = Json("imported-history");
        static Track Song(string id, string title, string artist) => new()
        {
            ProviderID = id[(id.IndexOf(':') + 1)..], Provider = ProviderIdExtensions.Parse(id[..id.IndexOf(':')])!.Value, Title = title, Artists = [new ArtistRef(null, artist)],
        };
        var songs = json["songs"]!.AsArray().Select(s => new ImportedSong(ProviderIdExtensions.Parse((string)s![0]!)!.Value, (string)s[1]! is { Length: > 0 } id ? id : null,
            (string)s[2]!, (string)s[3]!, (string)s[4]!)).ToList();
        foreach (var c in json["cases"]!.AsArray())
        {
            var log = c!["log"]!.AsArray().Select(r => new PlayLog.Play
            {
                Track = Song((string)r!["id"]!, (string)r["title"]!, (string)r["artist"]!), At = DateTimeOffset.FromUnixTimeSeconds((long)r["at"]!), Seconds = (double)r["seconds"]!,
            }).ToList();
            var imports = c["imports"]!.AsArray().Select((plays, i) => new ImportedHistory
            {
                Id = Guid.NewGuid(), Added = 1_800_000_000 + i, Songs = songs,
                Plays = plays!.AsArray().Select(p => new ImportedPlay((int)p![0]!, (long)p[1]!, (int)p[2]!)).ToList(),
            }).ToList();
            var removals = new PlayRemovals();
            foreach (var r in c["removed"]?.AsArray() ?? [])
            {
                var at = (long)r![1]!;
                removals.Remove([new PlayLog.Play { Track = Song((string)r[0]!, "x", "x"), At = DateTimeOffset.FromUnixTimeSeconds(at), Seconds = 1 }], DateTimeOffset.FromUnixTimeSeconds(at + 60));
            }
            if ((bool?)c["cleared"] == true) removals.Clear([], DateTimeOffset.FromUnixTimeSeconds(1_800_000_010));
            var joined = ImportedHistory.Join(log, imports, removals);
            Assert.Equal(Strings(c["plays"]), joined.Plays.Select(p => $"{p.Second}|{p.Track.Id}|{(int)p.Seconds}"));
            Assert.Equal(c["added"]!.AsArray().Select(n => (int)n!), imports.Select(i => joined.Added[i.Id]));
        }
    }

    [Fact]
    public void Songs_only_known_by_name_arent_playable()
    {
        var named = new ImportedSong(ProviderId.Spotify, null, "Paper Moon", "Blue Foxes", null).ToTrack();
        Assert.True(ImportedSong.IsNameOnly(named) && !named.IsPlayable);
        var video = new ImportedSong(ProviderId.YouTubeMusic, "aaaaaaaaaa1", "Regen", "Anna Ö", null).ToTrack();
        Assert.True(!ImportedSong.IsNameOnly(video) && video.IsPlayable && video.Artwork?.Images.Count == 2);
    }

    private static ImportedHistory Sample(long added = 1_800_000_000) => new()
    {
        Id = Guid.NewGuid(), Added = added, Name = "my \"data\".zip",
        Songs = [new ImportedSong(ProviderId.Spotify, null, "Café/Nacht", "Anna Ö", "Wetter"), new ImportedSong(ProviderId.YouTubeMusic, "aaaaaaaaaa1", "Regen", "B", null)],
        Plays = [new ImportedPlay(1, 1_700_000_000, 30), new ImportedPlay(0, 1_700_000_100, 600)],
    };

    private static void Same(ImportedHistory a, ImportedHistory b)
    {
        Assert.Equal((a.Id, a.Added, a.Name), (b.Id, b.Added, b.Name));
        Assert.Equal(a.Songs, b.Songs);
        Assert.Equal(a.Plays, b.Plays);
    }

    [Fact]
    public void Saved_and_read_again()
    {
        var history = Sample();
        var (imports, skipped) = ImportedHistories.Decode(ImportedHistories.Encode([history]));
        Assert.Equal(0, skipped);
        Same(history, Assert.Single(imports));
    }

    [Fact]
    public void One_bad_import_doesnt_cost_the_rest()
    {
        const string text = """
            {"imports":[{"id":"nope"},{"id":"8B3E3C2A-0000-4000-8000-000000000001","added":5,"songs":[["spotify","","A","B",""]],"plays":[0,1700000000,40,7,1700000000,40,0,1600000000,99999,0,1600000000,50,0]},
            {"id":"8B3E3C2A-0000-4000-8000-000000000002","added":5,"songs":[["tidal","","A","B",""]],"plays":[]}]}
            """;
        var (imports, skipped) = ImportedHistories.Decode(Encoding.UTF8.GetBytes(text));
        Assert.Equal(2, skipped);
        Assert.Equal([new ImportedPlay(0, 1_600_000_000, 50), new ImportedPlay(0, 1_700_000_000, 40)], Assert.Single(imports).Plays);
    }

    /// <summary>A damaged or made-up file: what can't be a time is left out.</summary>
    [Fact]
    public void Times_out_of_range()
    {
        foreach (var c in Json("imported-history")["read"]!.AsArray())
        {
            var name = (string)c!["name"]!;
            var (imports, skipped) = ImportedHistories.Decode(Encoding.UTF8.GetBytes((string)c["json"]!));
            if (c["plays"] is not { } plays)
            {
                Assert.Equal((name, 0, 1), (name, imports.Count, skipped));
                continue;
            }
            var history = Assert.Single(imports);
            Assert.Equal(plays.AsArray().Select(n => (long)n!), history.Plays.Select(p => p.Start));
            Assert.Equal((name, (long)c["added"]!, (int)c["joined"]!), (name, history.Added, ImportedHistory.Join([], imports, new PlayRemovals()).Plays.Count));
        }
    }

    [Fact]
    public void One_damaged_file_in_a_zip_doesnt_cost_the_others()
    {
        var folder = Directory.CreateTempSubdirectory("songless-zip").FullName;
        try
        {
            var c = Json("zip-files")["damaged"]!;
            var zip = Path.Combine(folder, "data.zip");
            File.WriteAllBytes(zip, Convert.FromBase64String((string)c["zip"]!));
            var reading = ListeningFiles.Read([zip], null, default);
            Assert.Equal(Strings(c["unread"]), reading.Unread);
            Assert.Empty(reading.Failed);
            var history = reading.Import.History("x")!;
            Assert.Equal(Strings(c["plays"]), history.Plays.Select(p => history.Songs[p.Song].Title));

            // Sizes and places near the largest number there is.
            foreach (var huge in Json("zip-files")["huge"]!.AsArray())
            {
                File.WriteAllBytes(zip, Convert.FromBase64String((string)huge!));
                Assert.Equal(["data.zip"], ListeningFiles.Read([zip], null, default).Failed);
            }
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    /// <summary>A file that can't be read (in full) is told, the damaged one is kept, and the next start doesn't tell again.</summary>
    [Fact]
    public async Task A_damaged_file_is_told_once()
    {
        var folder = Directory.CreateTempSubdirectory("songless-imports").FullName;
        try
        {
            var log = new PlayLog(null);
            var file = Path.Combine(folder, "play-imports.json");
            async Task<List<JsonFileProblem>> Problems(int plays)
            {
                var found = new List<JsonFileProblem>();
                var store = new PlayImports(file, log);
                store.ProblemFound += found.Add;
                Assert.Equal(plays, (await store.JoinedAsync()).Plays.Count);
                return found;
            }
            var good = Encoding.UTF8.GetString(ImportedHistories.Encode([Sample()]));
            File.WriteAllText(file, good.Replace("[{", "[{\"id\":\"nope\"},{", StringComparison.Ordinal));
            var problem = Assert.Single(await Problems(2));
            Assert.True(problem.PartlyRead && File.Exists(problem.BrokenCopy));
            Assert.Empty(await Problems(2));

            File.Delete(file + ".bak");
            File.WriteAllText(file, "{\"imports\":");
            problem = Assert.Single(await Problems(0));
            Assert.True(!problem.PartlyRead && File.Exists(problem.BrokenCopy) && !File.Exists(file));
            Assert.Empty(await Problems(0));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Histories_in_a_zip_by_name()
    {
        foreach (var c in Json("zip-files")["names"]!.AsArray())
        {
            var files = c!["files"]!.AsArray().Select(f => ((string)f![0]!, (long)f[1]!));
            Assert.Equal(Strings(c["expect"]), ListeningImport.Histories(files, f => f.Item1, f => f.Item2).Select(f => f.Item1));
        }
    }

    [Fact]
    public void Reads_files_and_zips_from_disk()
    {
        var folder = Directory.CreateTempSubdirectory("songless-history").FullName;
        try
        {
            var files = Strings(Json("listening-import")["cases"]![0]!["files"]).First();
            var zip = Path.Combine(folder, "my_spotify_data.zip");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                using (var entry = new StreamWriter(archive.CreateEntry("Spotify/Streaming_History_Audio_2021_0.json").Open())) entry.Write(files);
                using (var entry = new StreamWriter(archive.CreateEntry("Spotify/Playlist1.json").Open())) entry.Write("{}");
            }
            var json = Path.Combine(folder, "watch-history.json");
            File.WriteAllText(json, Strings(Json("listening-import")["cases"]![3]!["files"]).First());
            var reading = ListeningFiles.Read([zip, json, Path.Combine(folder, "gone.json")], null, default);
            Assert.Equal((2, "my_spotify_data.zip, watch-history.json"), (reading.Import.Files, reading.Name));
            Assert.Equal(["gone.json"], reading.Failed);
            Assert.Equal(6, reading.Import.History("x")!.Plays.Count);

            File.WriteAllText(Path.Combine(folder, "broken.zip"), "PK, not really");
            Assert.Equal(["broken.zip"], ListeningFiles.Read([Path.Combine(folder, "broken.zip")], null, default).Failed);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task Kept_taken_out_and_brought_back()
    {
        var folder = Directory.CreateTempSubdirectory("songless-imports").FullName;
        try
        {
            var log = new PlayLog(Path.Combine(folder, "play-log.json"));
            var file = Path.Combine(folder, "play-imports.json");
            var store = new PlayImports(file, log);
            Assert.True(store.IsEmpty);
            var history = Sample(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            await store.AddAsync(history);
            Assert.Equal(2, (await store.JoinedAsync()).Plays.Count);
            Assert.Empty(log.Plays);

            var again = new PlayImports(file, log);
            Assert.False(again.IsEmpty);
            Same(history, Assert.Single(await again.AllAsync()));

            // A backup carries them; the same import doesn't come twice.
            var backup = SonglessBackup.Decode((new SonglessBackup { PlayImports = await again.BackupTextAsync() }).Encode());
            Assert.Equal(0, await again.RestoreAsync(backup.PlayImports));
            await again.RemoveAsync(history.Id);
            Assert.True(again.IsEmpty && !File.Exists(file) && !File.Exists(file + ".bak"));
            Assert.Null(await again.BackupTextAsync());
            Assert.Equal(1, await again.RestoreAsync(backup.PlayImports));
            Same(history, Assert.Single(await again.AllAsync()));
            Assert.Equal(0, await again.RestoreAsync(null));
            Assert.Null(await again.RestoreAsync("[1]"));
            Assert.Null(await again.RestoreAsync("not JSON"));

            // A damaged file: the backup carries what its .bak still has, never the damaged text.
            var text = await File.ReadAllTextAsync(file);
            await File.WriteAllTextAsync(file, text[..(text.Length / 2)]);
            await File.WriteAllTextAsync(file + ".bak", text);
            Same(history, Assert.Single(ImportedHistories.Decode(System.Text.Encoding.UTF8.GetBytes((await new PlayImports(file, log).BackupTextAsync())!)).Imports));
            await File.WriteAllTextAsync(file, text[..(text.Length / 2)]);
            await File.WriteAllTextAsync(file + ".bak", "");
            Assert.Null(await new PlayImports(file, log).BackupTextAsync());
            await File.WriteAllTextAsync(file, text);

            // Clear statistics takes them along, Undo brings them back.
            var cleared = await again.AllAsync();
            log.ForgetAll();
            await again.ClearAsync();
            Assert.Empty((await again.JoinedAsync()).Plays);
            await again.PutBackAsync(cleared);
            Assert.Equal(2, (await again.JoinedAsync()).Plays.Count);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    /// <summary>200,000 plays of 5,000 songs in years of listening, through every step; and the same into the log. The limit
    /// is far above what it takes: it catches something that gets slower with every play.</summary>
    [Fact]
    public void Two_hundred_thousand_plays()
    {
        var text = new StringBuilder("[");
        for (var i = 0; i < 200_000; i++)
        {
            var at = DateTimeOffset.FromUnixTimeSeconds(1_450_000_000).Date.AddDays(i / 143).AddSeconds(i % 143 * 600);
            var song = i * 7919L % 5000;
            if (i > 0) text.Append(",\n");
            text.Append(CultureInfo.InvariantCulture, $$"""{"ts":"{{at:yyyy-MM-ddTHH:mm:ss}}Z","ms_played":{{180_000 + i % 1000}},"master_metadata_track_name":"Song {{song}}","master_metadata_album_artist_name":"Artist {{song % 300}}","master_metadata_album_album_name":"Album {{song % 900}}","spotify_track_uri":"spotify:track:{{song:D22}}","episode_name":null,"offline":false}""");
        }
        var data = Encoding.UTF8.GetBytes(text.Append(']').ToString());
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var reading = new ListeningImport();
        Assert.True(reading.Add(data));
        var history = reading.History("x")!;
        Assert.Equal((200_000, 5000), (history.Plays.Count, history.Songs.Count));
        Same(history, Assert.Single(ImportedHistories.Decode(ImportedHistories.Encode([history])).Imports));
        var all = ImportedHistory.Join([], [history]).Plays;
        var half = all.Where((_, i) => i % 2 == 0).ToList();
        var joined = ImportedHistory.Join(half, [history]);
        Assert.Equal((200_000, 100_000), (joined.Plays.Count, joined.Added[history.Id]));
        // Newest first, the worst case for inserting one by one.
        var log = new PlayLog(null);
        Assert.Equal(100_000, log.Restore(half));
        Assert.Equal(100_000, log.Restore(all.Reverse()));
        Assert.Equal(all.Select(p => p.At), log.Plays.Select(p => p.At));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), watch.Elapsed.ToString());
    }
}
