using System.Globalization;
using System.Text.Json.Nodes;
using OpenMusic.Core.Library;
using OpenMusic.Core.Suggestions;

namespace OpenMusic.Core.Tests;

/// <summary>Your mix of the year, with the cases both apps read (<c>year-mix.json</c>, YearMixTests.swift).</summary>
public class YearMixTests
{
    private static readonly JsonObject[] Cases =
        [.. JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "year-mix.json")))!["cases"]!.AsArray().Select(c => c!.AsObject())];

    private static List<string> Texts(JsonNode? list) => [.. list!.AsArray().Select(n => n!.GetValue<string>())];

    private static Track Song(string id, string title, string artist)
    {
        var parts = id.Split(':');
        return new Track
        {
            ProviderID = parts[1], Title = title, Artists = [new ArtistRef(null, artist)], Duration = 180,
            Provider = parts[0] switch { "spotify" => ProviderId.Spotify, "soundcloud" => ProviderId.SoundCloud, "local" => ProviderId.Local, _ => ProviderId.YouTubeMusic },
        };
    }

    private static string Id(Track track) => track.Provider.RawValue() + ":" + track.ProviderID;

    /// <summary>[id, title, artist, plays, last play]; each play is an hour before the next one.</summary>
    private static List<PlayLog.Play> Log(JsonObject item) => [.. item["songs"]!.AsArray().SelectMany(s =>
    {
        var song = Song(s![0]!.GetValue<string>(), s[1]!.GetValue<string>(), s[2]!.GetValue<string>());
        var last = DateTimeOffset.Parse(s[4]!.GetValue<string>(), CultureInfo.InvariantCulture);
        return Enumerable.Range(0, s[3]!.GetValue<int>()).Select(i => new PlayLog.Play { Track = song, At = last.AddHours(-i), Seconds = 180 });
    }).OrderBy(p => p.At)];

    private static List<Track> Mix(JsonObject item, IEnumerable<PlayLog.Play>? plays = null)
    {
        var services = Texts(item["services"]).Select(s => Song(s + ":x", "", "").Provider).ToHashSet();
        var blocked = Texts(item["blocked"]);
        var blocks = new SuggestionBlocks(Log(item).Select(p => p.Track).Where(t => blocked.Contains(t.Title)).Select(t => (SuggestionBlocks.IdOf(t), (Track?)t)));
        return YearMix.Songs(plays ?? Log(item), item["year"]!.GetValue<int>(), services, blocks, TimeZoneInfo.FindSystemTimeZoneById(item["zone"]!.GetValue<string>()));
    }

    [Fact]
    public void TheSameMixOnEveryDevice()
    {
        Assert.NotEmpty(Cases);
        foreach (var item in Cases)
        {
            var mix = Mix(item).Select(Id).ToList();
            Assert.True(Texts(item["mix"]).SequenceEqual(mix), $"{item["name"]}: {string.Join(" ", mix)}");
            // However the log is sorted.
            Assert.Equal(mix, Mix(item, Log(item).AsEnumerable().Reverse()).Select(Id));
        }
    }

    [Fact]
    public void EveryServiceHasItsShareAndTakesTurns()
    {
        var mix = Mix(Cases[0]);
        Assert.Equal(YearMix.Size, mix.Count);
        // YouTube Music's fiftieth song was heard more than any of Spotify's.
        Assert.Equal(11, mix.Count(t => t.Provider == ProviderId.Spotify));
        Assert.Contains(mix.Take(10), t => t.Provider == ProviderId.Spotify);
        Assert.Contains(mix.TakeLast(10), t => t.Provider == ProviderId.Spotify);
        Assert.Equal(mix.Count, mix.Select(t => t.Id).Distinct().Count());
    }

    [Fact]
    public void NothingWithoutSomethingToPlay()
    {
        var services = new HashSet<ProviderId> { ProviderId.YouTubeMusic };
        List<PlayLog.Play> Plays(Func<Track, Track> made) => [.. Enumerable.Range(0, 12).Select(i =>
            new PlayLog.Play { Track = made(Song($"youtubeMusic:{i}", $"Song {i}", $"Artist {i}")), At = new DateTimeOffset(2026, 6, 1, i, 0, 0, TimeSpan.Zero), Seconds = 180 })];
        Assert.Equal(12, YearMix.Songs(Plays(t => t), 2026, services).Count);
        // An hour's set, a song that is gone, no service.
        Assert.Empty(YearMix.Songs(Plays(t => t with { Duration = 3600 }), 2026, services));
        Assert.Empty(YearMix.Songs(Plays(t => t with { IsPlayable = false }), 2026, services));
        Assert.Empty(YearMix.Songs(Plays(t => t), 2026, new HashSet<ProviderId>()));
        Assert.Empty(YearMix.Songs([], 2026, services));
    }

    [Fact]
    public void OnlyInDecember()
    {
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        DateTimeOffset Utc(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);
        Assert.Null(YearMix.Year(Utc("2026-11-30T22:59:59Z"), berlin));
        Assert.Equal(2026, YearMix.Year(Utc("2026-11-30T23:00:00Z"), berlin));
        Assert.Equal(2026, YearMix.Year(Utc("2026-12-31T22:59:59Z"), berlin));
        Assert.Null(YearMix.Year(Utc("2026-12-31T23:00:00Z"), berlin));
    }
}
