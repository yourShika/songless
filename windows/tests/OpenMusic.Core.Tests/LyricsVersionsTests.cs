using System.Text;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

/// <summary>The versions Choose Lyrics… offers, and the tracklists kept from descriptions. The Swift twin is
/// Tests/SpotifyKitTests/LyricsVersionsTests.swift.</summary>
public sealed class LyricsVersionsTests
{
    private static LrcLibClient.Record Synced(int id, double? length) => new() { Id = id, Duration = length, SyncedLyrics = "[00:01.00]first test line" };
    private static LrcLibClient.Record Plain(int id, double? length) => new() { Id = id, Duration = length, PlainLyrics = "first test line" };

    [Fact]
    public void ChoicesPutTheSameLengthFirst()
    {
        LrcLibClient.Record[] records = [Plain(1, 200), Synced(2, 240), Synced(3, 208), Synced(4, 202), new() { Id = 5, Duration = 200 }, Synced(4, 202), Plain(6, 207)];
        Assert.Equal([4, 1, 3, 6, 2], LrcLibClient.Choices(records, 200).Select(r => r.Id));
        // Without a length: synced before plain, otherwise as LRCLIB sorted them.
        Assert.Equal([2, 3, 4, 1, 6], LrcLibClient.Choices(records, null).Select(r => r.Id));
    }

    [Fact]
    public async Task AsksForOneVersionAndForWords()
    {
        var asked = new List<string>();
        var client = new LrcLibClient(fetch: (request, _) =>
        {
            asked.Add(request.RequestUri!.PathAndQuery);
            return Task.FromResult(request.RequestUri.AbsolutePath switch
            {
                "/api/get/7" => (200, """{"id":7,"syncedLyrics":"[00:01.00]first test line"}"""u8.ToArray()),
                "/api/search" => (200, """[{"id":8,"plainLyrics":"first test line"}]"""u8.ToArray()),
                _ => (404, "{}"u8.ToArray()),
            });
        });
        Assert.Equal(7, (await client.GetAsync(7))?.Id);
        Assert.Null(await client.GetAsync(9));
        Assert.Equal(8, Assert.Single(await client.SearchAsync("sample words")).Id);
        Assert.Equal("/api/get/7", asked[0]);
        Assert.StartsWith("/api/search?q=sample", asked[2], StringComparison.Ordinal);
    }

    private static Tracklist List(params string[] titles) => new([.. titles.Select((t, i) => new TracklistEntry(i * 300, t))]);

    [Fact]
    public void TracklistsAreKeptButNotPrivateOnes()
    {
        var file = Path.Combine(Path.GetTempPath(), "openmusic-tests", $"sets-{Guid.NewGuid():N}", "tracklists.json");
        var store = new TracklistStore(file);
        var told = new List<string>();
        store.Changed += told.Add;
        store.Put(List("First", "Second"), "youtubeMusic:a");
        store.IsPrivate = () => true;
        store.Put(List("Secret"), "youtubeMusic:b");
        // A set from before, heard again: its list is kept as it was.
        store.Put(List("First", "Second", "Third"), "youtubeMusic:a");
        Assert.Equal(["youtubeMusic:a", "youtubeMusic:b"], told);
        Assert.Equal("Secret", store.For("youtubeMusic:b")?.Entries[0].Title);

        var again = new TracklistStore(file);
        Assert.Equal(List("First", "Second"), again.For("youtubeMusic:a"));
        Assert.Null(again.For("youtubeMusic:b"));
        store.DropPrivate();
        Assert.Null(store.For("youtubeMusic:b"));
        Assert.Equal(List("First", "Second"), store.For("youtubeMusic:a"));
        store.IsPrivate = () => false;
        store.Put(List("Another"), "youtubeMusic:c");
        Assert.NotNull(new TracklistStore(file).For("youtubeMusic:a"));
    }

    [Fact]
    public void OldestTracklistGoesFirst()
    {
        var store = new TracklistStore(null);
        for (var i = 0; i <= TracklistStore.Cap; i++) store.Put(List("Song"), $"youtubeMusic:{i}", DateTimeOffset.UnixEpoch.AddMinutes(i));
        Assert.Null(store.For("youtubeMusic:0"));
        Assert.NotNull(store.For("youtubeMusic:1"));
    }

    [Fact]
    public void DamagedTracklistFileIsEmpty()
    {
        var file = Path.Combine(Path.GetTempPath(), "openmusic-tests", $"sets-{Guid.NewGuid():N}.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "{\"youtubeMusic:a\":", Encoding.UTF8);
        Assert.Null(new TracklistStore(file).For("youtubeMusic:a"));
    }
}
