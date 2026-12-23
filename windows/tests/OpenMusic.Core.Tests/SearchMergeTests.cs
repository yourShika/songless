using System.Text.Json;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube;

namespace OpenMusic.Core.Tests;

/// <summary>One search's songs from every service (audit 2026-12-20, BUG-09 and UX-04). The Swift twin is
/// SearchMergeTests in Tests/SonglessLogicTests/SearchMergeTests.swift; both read Fixtures/search-merge.json.</summary>
public class SearchMergeTests
{
    [Fact]
    public void ServicesTakeTurnsAndOneRecordingIsOneRow()
    {
        foreach (var test in JsonDocument.Parse(T.Fixture("swift/search-merge")).RootElement.GetProperty("cases").EnumerateArray())
        {
            var results = test.GetProperty("services").EnumerateArray().Select(service =>
            {
                var provider = ProviderIdExtensions.Parse(service[0].GetString()!)!.Value;
                return new SearchResults
                {
                    Tracks = [.. service[1].EnumerateArray().Select(s => new Track
                    {
                        ProviderID = s[0].GetString()!, Provider = provider, Title = s[1].GetString()!,
                        Artists = [new ArtistRef(null, s[2].GetString()!)], Duration = s[3].ValueKind == JsonValueKind.Number ? s[3].GetDouble() : null,
                        IsPlayable = s.GetArrayLength() < 5 || s[4].GetBoolean(),
                    })],
                };
            }).ToList();
            var rows = SearchMerge.Merge(results).Tracks.Select(t => t.Id + (t.Extra.TryGetValue("alsoOn", out var also) ? " +" + also : ""));
            var want = test.GetProperty("rows").EnumerateArray().Select(r => r.GetString()!);
            Assert.True(want.SequenceEqual(rows), $"{test.GetProperty("name")}: {string.Join(" | ", rows)}");
        }
    }
}
