using System.Text.Json;
using OpenMusic.Core.Library;
using OpenMusic.Core.Suggestions;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

/// <summary>The Main Service, and pages without repeats from several services. The Swift twin is
/// Tests/SonglessLogicTests/MainServiceTests.swift; both read Fixtures/main-service.json and shelf-merge.json.</summary>
public sealed class MainServiceTests
{
    private static JsonElement Read(string name) => JsonDocument.Parse(T.Fixture("swift/" + name)).RootElement;
    private static ProviderId Service(JsonElement raw) => ProviderIdExtensions.Parse(raw.GetString()!)!.Value;
    private static MainService Main(JsonElement test, bool only) => MainService.Of(test.GetProperty("main").GetString(), only, _ => true);

    private static Track Song(ProviderId service, string id, string title = "Song", string artist = "Band", double? seconds = 200) =>
        new() { ProviderID = id, Provider = service, Title = title, Artists = [new ArtistRef(null, artist)], Duration = seconds };

    [Fact]
    public void AServiceThatCantBeUsedLeavesAllOfThem()
    {
        foreach (var test in Read("main-service").GetProperty("of").EnumerateArray())
        {
            var usable = test.GetProperty("usable").EnumerateArray().Select(Service).ToHashSet();
            var main = MainService.Of(test.GetProperty("saved").GetString(), test.GetProperty("only").GetBoolean(), usable.Contains);
            Assert.Equal(test.GetProperty("main").GetString(), main.Main?.RawValue() ?? "");
            Assert.All(ProviderIdExtensions.Every, id => Assert.Equal(main.Main is null || main.Main == id, main.Shows(id)));
        }
        Assert.Equal(["", "spotify", "", ""], new[] { "", "spotify", "tidal", null }.Select(MainService.Valid));
        Assert.True(new MainService(ProviderId.Spotify, Only: false).Shows(ProviderId.SoundCloud));
    }

    [Fact]
    public void TheServicesAPageAsks()
    {
        foreach (var test in Read("main-service").GetProperty("shown").EnumerateArray())
            Assert.Equal(test.GetProperty("shown").EnumerateArray().Select(Service),
                Main(test, test.GetProperty("only").GetBoolean()).Shown(test.GetProperty("services").EnumerateArray().Select(Service), id => id));
    }

    [Fact]
    public void WhereASongPlaysFrom()
    {
        foreach (var test in Read("main-service").GetProperty("plays").EnumerateArray())
        {
            var main = Main(test, test.GetProperty("only").GetBoolean());
            var (song, listed) = (Service(test.GetProperty("song")), test.GetProperty("listed").GetBoolean());
            Assert.True(test.GetProperty("from").GetString() == main.PlaysFrom(song, listed)?.RawValue(), test.ToString());
            Assert.True(test.GetProperty("itself").GetBoolean() == main.PlaysItself(song, listed), test.ToString());
        }
    }

    [Fact]
    public void WhichCopyIsTheRow()
    {
        foreach (var test in Read("main-service").GetProperty("rows").EnumerateArray())
        {
            var elsewhere = test.GetProperty("copies").EnumerateArray().ToDictionary(c => Service(c[0]), c => c[2].GetBoolean());
            var songs = test.GetProperty("copies").EnumerateArray().Select(c => Song(Service(c[0]), "1") with { IsPlayable = c[1].GetBoolean() }).ToList();
            var row = Assert.Single(SameSongs.OneRow(songs, t => Main(test, only: false).Worth(t, elsewhere[t.Provider])));
            Assert.Equal(test.GetProperty("row").GetString(), row.Provider.RawValue());
        }
    }

    [Fact]
    public void WhichCopyIsSaved()
    {
        foreach (var test in Read("main-service").GetProperty("saved").EnumerateArray())
        {
            var copies = test.GetProperty("copies").EnumerateArray().ToDictionary(c => Service(c[0]), c => (Elsewhere: c[1].GetBoolean(), Saved: c[2].GetBoolean(), Declined: c[3].GetBoolean()));
            List<Track> songs = [.. copies.Keys.Select(service => Song(service, "1"))];
            var left = SameSongs.LeftOut(songs, t => Main(test, only: false).Worth(t, copies[t.Provider].Elsewhere, copies[t.Provider].Saved, copies[t.Provider].Declined));
            Assert.Equal(test.GetProperty("saves").GetString(), Assert.Single(songs, s => !left.Contains(s.Id)).Provider.RawValue());
        }
    }

    [Fact]
    public void YourMixTakesTheMainServicesCopy()
    {
        var now = new DateTimeOffset(2026, 3, 14, 18, 0, 0, TimeSpan.Zero);
        foreach (var test in Read("main-service").GetProperty("mix").EnumerateArray())
        {
            var heard = test.GetProperty("heard").EnumerateArray().Select(h => new DailyMix.Heard(Song(Service(h[0]), "1"), now.AddDays(-h[1].GetDouble()))).ToList();
            var liked = test.GetProperty("liked").EnumerateArray().Select(l => Song(Service(l), "1")).ToList();
            var mix = DailyMix.Familiar(new DailyMix.Source(heard, liked, []), "2026-03-14", now, ProviderIdExtensions.Every.ToHashSet(), main: Main(test, false).Main);
            Assert.True(test.GetProperty("takes").GetString() == Assert.Single(mix).Provider.RawValue(), test.ToString());
        }
    }

    [Fact]
    public void HomeShowsASongOnce()
    {
        foreach (var test in Read("shelf-merge").GetProperty("cases").EnumerateArray())
        {
            var services = test.GetProperty("services").EnumerateArray().Select(s =>
            {
                var service = Service(s[0]);
                return (IReadOnlyList<Shelf>)[.. s[1].EnumerateArray().Select(shelf => new Shelf(shelf[0].GetString()!, shelf[0].GetString()!, ShelfStyle.Carousel,
                    [.. shelf[1].EnumerateArray().Select(i => Item(service, i))]))];
            }).ToList();
            var shown = ShelfMerge.Merge(services).Select(s => $"{s.Service} {s.Shelf.Title}: {string.Join(",", s.Shelf.Items.Select(i => i.Id.Split(':')[^1]))}");
            var want = test.GetProperty("shelves").EnumerateArray().Select(s => $"{s[0].GetInt32()} {s[1].GetString()}: {string.Join(",", s[2].EnumerateArray().Select(i => i.GetString()))}");
            Assert.True(want.SequenceEqual(shown), $"{test.GetProperty("name")}: {string.Join(" | ", shown)}");
        }
        static MediaItem Item(ProviderId service, JsonElement i) => i[0].GetString() switch
        {
            "song" => MediaItem.Of(Song(service, i[1].GetString()!, i[2].GetString()!, i[3].GetString()!, i[4].ValueKind == JsonValueKind.Number ? i[4].GetDouble() : null)),
            "playlist" => MediaItem.Of(new Playlist { ProviderID = i[1].GetString()!, Provider = service, Title = i[2].GetString()! }),
            var kind => MediaItem.Of(Album(service, i[1].GetString()!, kind!, i[2].GetString()!, i[3].GetString()!)),
        };
    }

    [Fact]
    public void ASearchShowsAReleaseOnce()
    {
        foreach (var test in Read("shelf-merge").GetProperty("releases").EnumerateArray())
        {
            var albums = test.GetProperty("albums").EnumerateArray().Select(a => Album(Service(a[0]), a[1].GetString()!, a[2].GetString()!, a[3].GetString()!, a[4].GetString()!)).ToList();
            Assert.Equal(test.GetProperty("shown").EnumerateArray().Select(i => i.GetString()!), ShelfMerge.OnceAcrossServices(albums).Select(a => a.ProviderID));
        }
    }

    [Fact]
    public void ABackupCarriesTheChoice()
    {
        var written = BackupSettings.Write(new BackupState { MainService = "soundcloud", OnlyMainService = true });
        var state = new BackupState();
        Assert.Empty(BackupSettings.Read(written, state));
        Assert.Equal(("soundcloud", true), (state.MainService, state.OnlyMainService));
        // A service this version doesn't know: all of them.
        BackupSettings.Read(new Dictionary<string, object> { ["services.main"] = "tidal" }, state);
        Assert.Equal(("", true), (state.MainService, state.OnlyMainService));
    }

    private static Album Album(ProviderId service, string id, string kind, string title, string artist) => new()
    {
        ProviderID = id, Provider = service, Title = title, Kind = Enum.Parse<AlbumKind>(kind, ignoreCase: true),
        Artists = artist.Length == 0 ? [] : [new ArtistRef(null, artist)],
    };
}
