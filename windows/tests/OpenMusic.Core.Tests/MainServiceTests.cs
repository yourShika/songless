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

    /// <summary>The listener's own files are a source of songs, no service: no setting may name them.</summary>
    [Fact]
    public void SavedNames()
    {
        foreach (var test in Read("main-service").GetProperty("names").EnumerateArray())
        {
            var saved = test.GetProperty("saved").GetString();
            Assert.True(test.GetProperty("service").GetString() == ProviderIdExtensions.ParseService(saved)?.RawValue(), test.ToString());
            Assert.True(test.GetProperty("song").GetString() == ProviderIdExtensions.Parse(saved!)?.RawValue(), test.ToString());
        }
        foreach (var id in Enum.GetValues<ProviderId>()) Assert.Equal(id, ProviderIdExtensions.Parse(id.RawValue()));
        Assert.Equal(Enum.GetValues<ProviderId>().Length, Enum.GetValues<ProviderId>().Select(id => id.DisplayName()).Distinct().Count());
        Assert.Equal(Enum.GetValues<ProviderId>().Order(), ProviderIdExtensions.EverySource.Order());
        Assert.Equal(ProviderIdExtensions.EverySource.Where(id => id != ProviderId.Local), ProviderIdExtensions.Every);
    }

    [Fact]
    public void AnOwnFilePlaysElsewhereOnlyWhenItIsGone()
    {
        var match = new OwnMatch(Song(ProviderId.YouTubeMusic, "1"), ByHand: false, At: 1);
        foreach (var test in Read("main-service").GetProperty("ownElsewhere").EnumerateArray())
            Assert.Equal(test.GetProperty("elsewhere").GetBoolean(), OwnShare.PlaysElsewhere(test.GetProperty("here").GetBoolean(), test.GetProperty("match").GetBoolean() ? match : null));
        Assert.False(OwnShare.PlaysElsewhere(isHere: false, new OwnMatch(null, ByHand: true, At: 1)));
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
            var copies = test.GetProperty("copies").EnumerateArray().ToDictionary(c => Service(c[0]), c => (Elsewhere: c[2].GetBoolean(), Here: c.GetArrayLength() > 3 && c[3].GetBoolean()));
            var offline = test.TryGetProperty("offline", out var o) && o.GetBoolean();
            var songs = test.GetProperty("copies").EnumerateArray().Select(c => Song(Service(c[0]), "1") with { IsPlayable = c[1].GetBoolean() }).ToList();
            var row = Assert.Single(SameSongs.OneRow(songs, t => Main(test, only: false).RowWorth(t, copies[t.Provider].Elsewhere, copies[t.Provider].Here, offline)));
            Assert.True(test.GetProperty("row").GetString() == row.Provider.RawValue(), test.ToString());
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
    public void AMixTheShownServiceKnowsTooLittleForIsFilledFromTheOthers()
    {
        var now = new DateTimeOffset(2026, 3, 14, 18, 0, 0, TimeSpan.Zero);
        const string day = "2026-03-14";
        DailyMix.Source Library(int main) => new([], [.. Songs(ProviderId.YouTubeMusic, "Main", main), .. Songs(ProviderId.Spotify, "Other", 40)], []);
        static IEnumerable<Track> Songs(ProviderId service, string name, int count) => Enumerable.Range(0, count).Select(i => Song(service, name + i, $"{name} {i}", $"{name} Band {i}"));
        HashSet<ProviderId> only = [ProviderId.YouTubeMusic], playing = [.. ProviderIdExtensions.Every];
        (List<Track> Songs, IReadOnlySet<ProviderId> NewFrom) Known(int main, IReadOnlySet<ProviderId> shown) => DailyMix.Familiar(Library(main), day, now, shown, playing, main: ProviderId.YouTubeMusic);

        var (songs, newFrom) = Known(5, only);
        Assert.Equal(DailyMix.Size, songs.Count);
        Assert.All(songs.Take(5), t => Assert.Equal(ProviderId.YouTubeMusic, t.Provider));
        Assert.Equal(only, newFrom);
        // A whole mix of it, with all the main service knows, and only its own songs are new.
        var radio = new[] { ProviderId.YouTubeMusic, ProviderId.Spotify }.Select(s => (IReadOnlyList<Track>)[.. Songs(s, "New", 20)]);
        var mix = DailyMix.Arrange(songs, radio, new HashSet<string>(), day, newFrom)!;
        Assert.Equal((DailyMix.Size, DailyMix.NewSongs), (mix.Tracks.Count, mix.Fresh.Count));
        Assert.Equal(5, mix.Tracks.Count(t => t.Title.StartsWith("Main", StringComparison.Ordinal)));
        Assert.All(mix.Fresh, id => Assert.StartsWith("youtubeMusic:", id));

        // Enough of its own: nothing else comes in. Nothing at all: everything is the others'.
        Assert.All(Known(27, only).Songs, t => Assert.Equal(ProviderId.YouTubeMusic, t.Provider));
        Assert.Equal(27, Known(27, only).Songs.Count);
        Assert.Equal((40, playing.Count), (Known(0, only).Songs.Count, Known(0, only).NewFrom.Count));
        // Without Only This Service there is nothing to fill.
        Assert.Equal(DailyMix.Familiar(Library(5), day, now, playing, main: ProviderId.YouTubeMusic), Known(5, playing).Songs);
    }

    [Fact]
    public void AMixIsMadeAgainOnceForAChange()
    {
        const string day = "2026-03-14";
        MainService all = default, you = new(ProviderId.YouTubeMusic, true), cloud = new(ProviderId.SoundCloud, true);
        Track[] mixed = [Song(ProviderId.YouTubeMusic, "1"), Song(ProviderId.Spotify, "2")];
        var again = new DailyMixAgain();
        Assert.False(again.IsWanted(day, 10));
        again.Changed(you, day, 10, mixed);
        Assert.True(again.IsWanted(day, 10));
        // Not a new day's, and not one another device made since.
        Assert.False(again.IsWanted("2026-03-15", 10));
        Assert.False(again.IsWanted(day, 11));
        Assert.False(again.IsWanted(day, null));
        // Made: it stays, also when it couldn't do without the others' songs and the switch goes off and on.
        again.Made(you, day, 20);
        Assert.False(again.IsWanted(day, 10) || again.IsWanted(day, 20));
        again.Changed(all, day, 20, mixed);
        again.Changed(you, day, 20, mixed);
        Assert.False(again.IsWanted(day, 20));
        // Another choice, or another device's mix: once more.
        again.Changed(cloud, day, 20, mixed);
        Assert.True(again.IsWanted(day, 20));
        again.Changed(you, day, 30, mixed);
        Assert.True(again.IsWanted(day, 30));
        // Taken back before it was made, only shown songs in it, or none there yet.
        again.Changed(all, day, 30, mixed);
        Assert.False(again.IsWanted(day, 30));
        again.Changed(you, day, 30, mixed[..1]);
        Assert.False(again.IsWanted(day, 30));
        again.Changed(you, day, null, []);
        Assert.False(again.IsWanted(day, null));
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
