using System.Text.Json;
using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>History and Recently Played show a recording once. The Swift twin is Tests/SonglessLogicTests/HeardOnceTests.swift;
/// both read Fixtures/heard-once.json.</summary>
public sealed class HeardOnceTests
{
    private static JsonElement Cases(string key) => JsonDocument.Parse(T.Fixture("swift/heard-once")).RootElement.GetProperty(key);
    private static ProviderId Service(JsonElement raw) => ProviderIdExtensions.Parse(raw.GetString()!)!.Value;
    private static ProviderId? Main(JsonElement test) => ProviderIdExtensions.Parse(test.GetProperty("main").GetString()!);

    private static Track Song(JsonElement s) => new()
    {
        ProviderID = s[1].GetString()!, Provider = Service(s[0]), Title = s[2].GetString()!, Artists = [new ArtistRef(null, s[3].GetString()!)], Duration = s[4].GetDouble(),
        Extra = s.GetArrayLength() > 5 ? new Dictionary<string, string> { ["substituteFor"] = s[5].GetString()! } : new Dictionary<string, string>(),
    };

    [Fact]
    public void ADayOfHistoryShowsARecordingOnce()
    {
        foreach (var test in Cases("rows").EnumerateArray())
        {
            var rows = HeardOnce.Rows([.. test.GetProperty("songs").EnumerateArray().Select(Song)], Main(test));
            var want = test.GetProperty("rows").EnumerateArray().Select(r => $"{r[0].GetInt32()}: {string.Join(",", r[1].EnumerateArray().Select(p => p.GetInt32()))}");
            Assert.True(want.SequenceEqual(rows.Select(r => $"{r.Shown}: {string.Join(",", r.Places)}")), $"{test.GetProperty("name")}: {string.Join(" | ", rows.Select(r => $"{r.Shown}: {string.Join(",", r.Places)}"))}");
        }
    }

    [Fact]
    public void RecentlyPlayedShowsASongOnce()
    {
        foreach (var test in Cases("shelf").EnumerateArray())
        {
            var heard = test.GetProperty("heard").EnumerateArray().Select(h => (Song: Song(h.GetProperty("song")), From: h.GetProperty("from"), Remembered: h.GetProperty("remembered").GetBoolean()))
                .Select(h => new HeardOnce.Heard(h.Song, Tile(h.From, h.Song), h.Remembered)).ToList();
            var tiles = HeardOnce.Shelf(heard, Main(test), test.GetProperty("limit").GetInt32()).Select(t => t.Id);
            Assert.True(test.GetProperty("tiles").EnumerateArray().Select(t => t.GetString()!).SequenceEqual(tiles), $"{test.GetProperty("name")}: {string.Join(" | ", tiles)}");
        }
        static MediaItem Tile(JsonElement from, Track song) => from.ValueKind == JsonValueKind.Null ? MediaItem.Of(song)
            : from[0].GetString() == "album" ? MediaItem.Of(new Album { ProviderID = from[2].GetString()!, Provider = Service(from[1]), Title = from[3].GetString()!, Artists = song.Artists })
            : MediaItem.Of(new Playlist { ProviderID = from[2].GetString()!, Provider = Service(from[1]), Title = from[3].GetString()! });
    }
}
