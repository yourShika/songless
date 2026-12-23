using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

public sealed class PlayedSongsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "songless-played-" + Guid.NewGuid().ToString("N"));
    private DateTimeOffset _now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    private PlayedSongs Open(long limit = 1000, long? free = null) => new(_folder, limit, () => _now, _ => free ?? long.MaxValue);

    private static Track Song(string id, ProviderId provider = ProviderId.YouTubeMusic, double? length = 180) =>
        new() { ProviderID = id, Provider = provider, Title = id, Duration = length };

    private Task<bool> Keep(PlayedSongs songs, string id, int bytes = 300) => songs.KeepAsync(Song(id), async ct =>
    {
        await File.WriteAllBytesAsync(Path.Combine(_folder, id + ".m4a"), new byte[bytes], ct);
        return new(id + ".m4a", bytes, 181.5, -3.5);
    });

    [Fact]
    public async Task AKeptSongPlaysFromItsFileAlsoAfterARestart()
    {
        Assert.True(await Keep(Open(), "a"));
        var stream = Open().StreamOf(Song("a"));
        Assert.NotNull(stream);
        Assert.True(stream.Url.IsFile);
        Assert.Equal((181.5, -3.5, "audio/mp4"), (stream.Duration, stream.LoudnessDb, stream.MimeType));
        Assert.Null(Open().StreamOf(Song("b")));
    }

    [Fact]
    public async Task KeptFilesAreMadePlayableOrGo()
    {
        var songs = Open();
        foreach (var id in new[] { "flat", "pieces", "broken", "busy" }) Assert.True(await Keep(songs, id, 200));
        await songs.Settle(path => Path.GetFileNameWithoutExtension(path) switch
        {
            "pieces" => Shorten(path),
            "broken" => false,
            "busy" => throw new IOException("in use"),
            _ => true,
        });
        Assert.Equal((3, 550L), (songs.Count, songs.TotalBytes));
        Assert.False(File.Exists(Path.Combine(_folder, "broken.m4a")));
        // Not a failure to rest from: it is fetched again when it is played.
        Assert.True(songs.Wants(Song("broken")));
        Assert.Equal((3, 550L), (Open().Count, Open().TotalBytes));

        static bool Shorten(string path)
        {
            File.WriteAllBytes(path, new byte[150]);
            return true;
        }
    }

    /// <summary>The song of the last session opens while the others are still looked at.</summary>
    [Fact]
    public async Task ASongAskedForBeforeItsTurnIsMadePlayableFirst()
    {
        var songs = Open();
        foreach (var id in new[] { "a", "b", "c" }) Assert.True(await Keep(songs, id, 200));
        using var others = new ManualResetEventSlim();
        var seen = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var first = new ManualResetEventSlim();
        var settled = songs.Settle(path =>
        {
            var id = Path.GetFileNameWithoutExtension(path);
            seen.Enqueue(id);
            if (seen.Count == 1)
            {
                first.Set();
                others.Wait(TimeSpan.FromSeconds(10));
            }
            return id != "c";
        });
        Assert.True(first.Wait(TimeSpan.FromSeconds(10)));
        var asked = Task.Run(() => (songs.StreamOf(Song("b")), songs.StreamOf(Song("c"))));
        others.Set();
        var (b, c) = await asked;
        Assert.NotNull(b);
        // Refused: it isn't handed out, and its service is asked.
        Assert.Null(c);
        await settled;
        Assert.Equal(["a", "b", "c"], seen.Order());
        Assert.Equal(2, songs.Count);
        Assert.NotNull(songs.StreamOf(Song("b")));
        Assert.Equal(3, seen.Count);
    }

    /// <summary>Also the last one, when nothing else is left to look at.</summary>
    [Fact]
    public async Task ASongThatIsBeingLookedAtIsWaitedFor()
    {
        var songs = Open();
        Assert.True(await Keep(songs, "a", 200));
        using var looking = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        var settled = songs.Settle(_ =>
        {
            looking.Set();
            go.Wait(TimeSpan.FromSeconds(10));
            return false;
        });
        Assert.True(looking.Wait(TimeSpan.FromSeconds(10)));
        var asked = Task.Run(() => songs.StreamOf(Song("a")));
        Assert.NotSame(asked, await Task.WhenAny(asked, Task.Delay(300)));
        go.Set();
        Assert.Null(await asked);
        await settled;
    }

    [Fact]
    public async Task TheLongestUnheardMakesRoom()
    {
        var songs = Open();
        foreach (var id in new[] { "a", "b", "c" })
        {
            await Keep(songs, id);
            _now += TimeSpan.FromMinutes(5);
        }
        Assert.NotNull(songs.StreamOf(Song("a"))); // heard again: "b" is the oldest now
        _now += TimeSpan.FromMinutes(5);
        await Keep(songs, "d");
        Assert.Equal([true, false, true, true], new[] { "a", "b", "c", "d" }.Select(id => songs.Has(Song(id))));
        Assert.False(File.Exists(Path.Combine(_folder, "b.m4a")));
        Assert.True(songs.TotalBytes <= songs.Limit);
    }

    [Fact]
    public async Task OnlyWhatHelpsIsKept()
    {
        var songs = Open();
        Assert.True(songs.Wants(Song("a")));
        Assert.True(songs.Wants(Song("a", length: null)));
        Assert.False(songs.Wants(Song("a", ProviderId.SoundCloud)));
        Assert.False(songs.Wants(Song("a", length: 3600)));
        await Keep(songs, "a");
        Assert.False(songs.Wants(Song("a")));
        Assert.False(Open(limit: 0).Wants(Song("b")));
        // Larger than the limit, or hardly any space left.
        Assert.False(await Keep(songs, "big", 5000));
        Assert.False(File.Exists(Path.Combine(_folder, "big.m4a")));
        Assert.False(await Keep(Open(free: 1), "b"));
    }

    [Fact]
    public async Task AFailedSongRests()
    {
        var songs = Open();
        Assert.False(await songs.KeepAsync(Song("a"), _ => throw new HttpRequestException("403")));
        Assert.False(songs.Wants(Song("a")));
        _now += PlayedSongs.Rest;
        Assert.True(await Keep(songs, "a"));
    }

    [Fact]
    public async Task ADamagedFileGoesAndOthersStay()
    {
        var songs = Open();
        await Keep(songs, "a");
        await Keep(songs, "b");
        Assert.False(songs.Drop(Song("a"), new Uri(Path.Combine(_folder, "b.m4a"))));
        Assert.False(songs.Drop(Song("a"), new Uri("https://example.com/a.m4a")));
        Assert.True(songs.Drop(Song("a"), songs.StreamOf(Song("a"))!.Url));
        Assert.Null(songs.StreamOf(Song("a")));
        Assert.NotNull(songs.StreamOf(Song("b")));
        Assert.False(songs.Wants(Song("a"))); // not fetched again at once
    }

    /// <summary>A song plays on from a file that made room for others meanwhile: when it breaks then, the song still streams.</summary>
    [Fact]
    public async Task AFileThatWentWhileItWasOpenIsStillOneOfTheirs()
    {
        var songs = Open();
        await Keep(songs, "a");
        await Keep(songs, "b");
        var open = songs.StreamOf(Song("a"))!.Url;
        songs.Clear();
        await Keep(songs, "b");
        Assert.True(songs.Drop(Song("a"), open));
        Assert.False(songs.Drop(Song("a"), songs.StreamOf(Song("b"))!.Url));
        Assert.False(songs.Drop(Song("a"), new Uri(Path.Combine(Path.GetTempPath(), "a.m4a"))));
        Assert.Equal(1, songs.Count);
    }

    [Fact]
    public async Task TurnedOffItIsEmptyAndStrayFilesGo()
    {
        var songs = Open();
        await Keep(songs, "a");
        await File.WriteAllTextAsync(Path.Combine(_folder, "half.m4a.part"), "x");
        songs = Open();
        Assert.False(File.Exists(Path.Combine(_folder, "half.m4a.part")));
        Assert.Equal(1, songs.Count);
        songs.Limit = 0;
        Assert.Equal((0, 0L), (songs.Count, songs.TotalBytes));
        Assert.Equal(["played.json"], Directory.GetFiles(_folder).Select(Path.GetFileName));
    }

    [Fact]
    public async Task ADamagedListOnlyStartsOver()
    {
        await Keep(Open(), "a");
        await File.WriteAllTextAsync(Path.Combine(_folder, "played.json"), "{ not json");
        Assert.Equal(0, Open().Count);
    }
}
