using OpenMusic.Core.Support;
using Xunit;

namespace OpenMusic.Core.Tests;

public class PaneWidthTests
{
    [Theory]
    [InlineData(null, 360, 900, 360)] // never dragged: as always
    [InlineData(null, 300, 100, 300)] // also where there is little room
    [InlineData(500.0, 360, 900, 500)]
    [InlineData(500.0, 360, 430, 430)] // the page keeps its room
    [InlineData(500.0, 300, 200, 300)] // never less than without a choice
    [InlineData(290.0, 360, 900, 290)] // narrower on purpose
    [InlineData(290.0, 360, 200, 290)]
    [InlineData(9000.0, 360, 5000, 720)]
    [InlineData(1.0, 360, 900, 280)]
    [InlineData(double.NaN, 360, 900, 360)]
    public void Fits(double? chosen, double standard, double room, double width) =>
        Assert.Equal(width, PaneWidth.For(chosen, standard, room));

    [Theory]
    [InlineData(700.0, 430, 430, 700.0)] // a click on the edge in a window with no room for 700
    [InlineData(700.0, 430, 400, 400.0)] // made narrower there
    [InlineData(null, 360, 360, null)]
    [InlineData(null, 360, 411.6, 412.0)]
    public void RemembersOnlyAChange(double? chosen, double before, double after, double? kept) =>
        Assert.Equal(kept, PaneWidth.Chosen(chosen, before, after));

    [Fact]
    public void RemembersWholePixels() => Assert.Equal(412, PaneWidth.Keep(411.6));
}

public class FuzzyMatchTests
{
    private static readonly string[] Names =
    [
        "New Playlist", "Now Playing", "Playing Next", "Equalizer", "Crossfade", "Full-Screen Lyrics", "Lyrics", "Nächster Song",
        "Einstellungen", "Überspringen", "Don't Stop Me Now", "Głośność", "Straße", "Late Night Drive", "Next Song",
    ];

    private static string? Best(string typed) =>
        Names.Select(n => (n, s: FuzzyMatch.Score(typed, n))).Where(x => x.s is not null).OrderByDescending(x => x.s).Select(x => x.n).FirstOrDefault();

    [Theory]
    [InlineData("lyrics", "Lyrics")] // the whole name before one that only holds it
    [InlineData("new p", "New Playlist")]
    [InlineData("np", "Now Playing")] // the shorter of two
    [InlineData("lnd", "Late Night Drive")]
    [InlineData("equlizer", "Equalizer")] // a letter left out
    [InlineData("xfade", null)]
    [InlineData("fade", "Crossfade")]
    [InlineData("nachster", "Nächster Song")]
    [InlineData("uber", "Überspringen")]
    [InlineData("glosnosc", "Głośność")]
    [InlineData("strasse", "Straße")]
    [InlineData("dont stop", "Don't Stop Me Now")]
    [InlineData("drive late", "Late Night Drive")] // in any order
    [InlineData("SONG NEXT", "Next Song")]
    [InlineData("zzz", null)]
    public void Finds(string typed, string? name) => Assert.Equal(name, Best(typed));

    [Fact]
    public void DetailsCountLess()
    {
        Assert.True(FuzzyMatch.Score("golden", "Golden", "Various") > FuzzyMatch.Score("golden", "Other", "Golden"));
        Assert.NotNull(FuzzyMatch.Score("harry golden", "Golden", "Harry Styles"));
        Assert.Null(FuzzyMatch.Score("hrry", "Golden", "Harry Styles")); // not with letters left out
    }

    [Fact]
    public void NothingTypedFitsEverything() => Assert.Equal(0, FuzzyMatch.Score("  ", "Golden"));
}

public class ScreenRectTests
{
    private static readonly ScreenRect Own = new(100, 100, 500, 400);

    [Fact]
    public void NothingAboveHidesNothing() => Assert.False(ScreenRect.IsCovered(Own, []));

    [Fact]
    public void OneWindowOverAllOfIt() => Assert.True(ScreenRect.IsCovered(Own, [new(0, 0, 1920, 1080)]));

    [Fact]
    public void AStripLeftIsSeen() => Assert.False(ScreenRect.IsCovered(Own, [new(0, 0, 1920, 399)]));

    [Fact]
    public void SeveralTogether()
    {
        ScreenRect left = new(0, 0, 300, 1080), right = new(300, 0, 700, 1080);
        Assert.False(ScreenRect.IsCovered(Own, [left]));
        Assert.True(ScreenRect.IsCovered(Own, [left, right]));
        // Overlapping ones, and a gap in the middle.
        Assert.True(ScreenRect.IsCovered(Own, [new(0, 0, 350, 1080), new(250, 0, 600, 300), new(250, 200, 600, 500)]));
        Assert.False(ScreenRect.IsCovered(Own, [new(0, 0, 290, 1080), right]));
    }

    [Fact]
    public void AWindowWithoutSizeIsntCovered() => Assert.False(ScreenRect.IsCovered(default, [new(0, 0, 10, 10)]));
}

public class SongOverlayTests
{
    [Theory]
    [InlineData("topleft", 24, 24)]
    [InlineData("top", 790, 24)]
    [InlineData("topright", 1556, 24)]
    [InlineData("bottomleft", 24, 972)]
    [InlineData("bottom", 790, 972)]
    [InlineData("bottomright", 1556, 972)]
    [InlineData("nonsense", 24, 24)]
    [InlineData(null, 24, 24)]
    public void Corners(string? position, int left, int top) =>
        Assert.Equal(new ScreenRect(left, top, left + 340, top + 84), SongOverlay.Place(new(0, 0, 1920, 1080), 340, 84, position, 24));

    [Fact]
    public void AScreenLeftOfTheMainOne() =>
        Assert.Equal(new ScreenRect(-364, 24, -24, 108), SongOverlay.Place(new(-1920, 0, 0, 1080), 340, 84, "topright", 24));

    [Fact]
    public void FitsASmallScreen() => Assert.Equal(252, SongOverlay.Place(new(0, 0, 300, 200), 340, 84, "top", 24).Width);

    private static readonly ScreenRect First = new(0, 0, 2560, 1440), Second = new(2560, 0, 4480, 1080);

    [Theory]
    [InlineData(true, false, false, true, true)] // over a borderless game
    [InlineData(false, true, false, true, false)] // off by default
    [InlineData(true, false, false, false, false)] // the desktop
    [InlineData(true, true, false, false, true)] // over every app
    [InlineData(true, true, true, true, false)] // Songless itself is in front
    public void Shows(bool on, bool everywhere, bool own, bool fills, bool shows)
    {
        var front = new FrontWindow(fills ? First : new(100, 100, 900, 700), First, Own: own, Program: "app");
        foreach (var screen in new[] { First, Second })
            Assert.Equal(shows, SongOverlay.ShowsAtSongChange(on, everywhere, front, exclusive: false, screen));
    }

    [Fact]
    public void AGameWithTheScreenForItself()
    {
        // Its window may say anything; Windows says it's exclusive.
        foreach (var window in new[] { First, new ScreenRect(0, 0, 10, 10) })
        {
            var game = new FrontWindow(window, First, Program: "game");
            Assert.False(SongOverlay.ShowsAtSongChange(true, false, game, exclusive: true, First)); // nothing could be seen
            Assert.False(SongOverlay.ShowsAtSongChange(true, true, game, exclusive: true, First));
            Assert.True(SongOverlay.ShowsAtSongChange(true, false, game, exclusive: true, Second)); // beside it
            Assert.False(SongOverlay.ShowsAtSongChange(false, false, game, exclusive: true, Second));
        }
        Assert.False(SongOverlay.ShowsAtSongChange(true, true, null, exclusive: true, Second)); // no telling where it is
        Assert.True(SongOverlay.ShowsAtSongChange(true, true, null, exclusive: false, Second));
    }

    [Fact]
    public void AnUnknownDurationIsTheStandard()
    {
        Assert.Equal(5, SongOverlay.Seconds(0));
        Assert.Equal(12, SongOverlay.Seconds(12));
    }
}

public class FullscreenAppsTests
{
    private static readonly ScreenRect Screen = new(0, 0, 2560, 1440);
    private static FrontWindow Window(string program, ScreenRect? rect = null, bool maximized = false, bool title = false, bool own = false, bool desktop = false) =>
        new(rect ?? Screen, Screen, maximized, title, own, desktop, program);

    [Fact]
    public void ABorderlessGame() => Assert.True(FullscreenApps.IsGame(2, Window("eldenring")));

    [Fact]
    public void AnExclusiveGameWhateverItsWindowSays() => Assert.True(FullscreenApps.IsGame(3, Window("", new(0, 0, 10, 10))));

    [Theory]
    [InlineData("chrome")]
    [InlineData("VLC")]
    [InlineData("POWERPNT")]
    [InlineData("")] // Windows doesn't tell what it is
    public void NotAGame(string program) => Assert.False(FullscreenApps.IsGame(2, Window(program)));

    [Fact]
    public void AMaximizedWindowIsNoFullScreen()
    {
        // On a screen without a taskbar it even reaches past the edges.
        Assert.False(FullscreenApps.IsGame(5, Window("notepad", new(-8, -8, 2568, 1448), maximized: true, title: true)));
        Assert.False(Window("notepad", new(0, 0, 2560, 1392)).FillsScreen);
    }

    [Fact]
    public void TheDesktopAndSonglessItself()
    {
        Assert.False(FullscreenApps.IsGame(2, Window("explorer", desktop: true)));
        Assert.False(FullscreenApps.IsGame(3, Window("songless", own: true)));
        Assert.False(FullscreenApps.IsGame(3, null));
    }
}

public class NotificationActionTests
{
    [Fact]
    public void TheButtons()
    {
        Assert.Equal((NotificationAction.Like, "spotify:1"), NotificationActions.Read(new Dictionary<string, string> { ["action"] = "like", ["song"] = "spotify:1" }));
        foreach (var action in new[] { NotificationAction.Like, NotificationAction.Next })
            Assert.Equal(action, NotificationActions.Read(new Dictionary<string, string> { [NotificationActions.Key] = NotificationActions.Name(action) }).Action);
    }

    [Fact]
    public void TheNotificationItselfOpensTheWindow()
    {
        Assert.Equal(NotificationAction.Open, NotificationActions.Read(null).Action);
        Assert.Equal(NotificationAction.Open, NotificationActions.Read(new Dictionary<string, string> { [""] = "" }).Action);
        Assert.Equal(NotificationAction.Open, NotificationActions.Read(new Dictionary<string, string> { ["action"] = "dance" }).Action);
    }
}

/// <summary>The same cases as the iPhone's StreamTextTests.</summary>
public class StreamTextTests
{
    [Theory]
    [InlineData("audio/webm; codecs=\"opus\"", null, "Opus")]
    [InlineData("audio/mp4; codecs=\"mp4a.40.2\"", null, "AAC")]
    [InlineData("audio/mp4; codecs=\"mp4a.40.5\"", null, "HE-AAC")]
    [InlineData("audio/mpeg", null, "MP3")]
    [InlineData("audio/mp4", null, "AAC")]
    [InlineData("AUDIO/WAV", null, "PCM")]
    [InlineData(null, "mp4a", "AAC")]
    [InlineData(null, "aac ", "AAC")]
    [InlineData(null, ".mp3", "MP3")]
    [InlineData("application/vnd.apple.mpegurl", "aac ", "AAC")] // a playlist of pieces: only the decoder knows
    [InlineData("application/vnd.apple.mpegurl", null, null)]
    [InlineData(null, null, null)]
    public void Codecs(string? mime, string? four, string? name) => Assert.Equal(name, StreamText.Codec(mime, four));

    [Fact]
    public void Bitrates()
    {
        Assert.Equal(129, StreamText.Kbps(129_478));
        Assert.Equal(128, StreamText.Kbps(null, 3_200_000, 200));
        Assert.Equal(160, StreamText.Kbps(160_000, 1, 1)); // what the service says comes first
        Assert.Null(StreamText.Kbps(null));
        Assert.Null(StreamText.Kbps(0, 0, 0));
        Assert.Null(StreamText.Kbps(null, 5000, null));
    }

    [Fact]
    public void Adjustments()
    {
        Assert.Equal(-3.2, StreamText.AdjustmentDb(3.24));
        Assert.Equal(2.5, StreamText.AdjustmentDb(-2.5));
        Assert.Equal(6, StreamText.AdjustmentDb(-20));
        Assert.Equal(-12, StreamText.AdjustmentDb(30));
        Assert.Equal(0, StreamText.AdjustmentDb(0.01));
        Assert.Null(StreamText.AdjustmentDb(null));
        Assert.Null(StreamText.AdjustmentDb(double.NaN));
    }

    /// <summary>A quiet song at full volume stays as it is; a lower volume leaves room.</summary>
    [Fact]
    public void NoLouderThanFull()
    {
        Assert.Equal(0, StreamText.RoomDb(1));
        Assert.Equal(0, StreamText.AdjustmentDb(-4, StreamText.RoomDb(1)));
        Assert.Equal(1.9, StreamText.AdjustmentDb(-4, StreamText.RoomDb(0.8)));
        Assert.Equal(4, StreamText.AdjustmentDb(-4, StreamText.RoomDb(0.5)));
        Assert.Equal(4, StreamText.AdjustmentDb(-4, StreamText.RoomDb(0)));
        Assert.Equal(-4, StreamText.AdjustmentDb(4, StreamText.RoomDb(1)));
        Assert.Null(StreamText.AdjustmentDb(null, 0));
        // The same as what is heard: the player's volume against the listener's.
        Assert.Equal(1.9, Math.Round(20 * Math.Log10(Loudness.PlayerVolume(0.8, -4, true) / 0.8), 1));
    }
}

public class GameWatchTests
{
    private static readonly ScreenRect Screen = new(0, 0, 2560, 1440);
    private static readonly FrontWindow Game = new(Screen, Screen, Program: "eldenring");
    private static readonly FrontWindow Songless = new(new(2600, 100, 3600, 900), new(2560, 0, 4480, 1080), Own: true, Program: "Songless");

    [Fact]
    public void AGameCountsUntilItIsGone()
    {
        var watch = new GameWatch();
        Assert.False(watch.Step(5, (2, Songless), _ => true));
        Assert.False(watch.Active);
        Assert.True(watch.Step(2, (1, Game), _ => true));
        Assert.Equal("eldenring", watch.Program);
        Assert.Equal((IntPtr)1, watch.Window);
        // Songless on the other screen is clicked: the game still fills its own.
        Assert.False(watch.Step(5, (2, Songless), hwnd => hwnd == 1));
        Assert.True(watch.Active);
        // The game was closed or minimized.
        Assert.True(watch.Step(5, (2, Songless), _ => false));
        Assert.False(watch.Active);
        Assert.Equal("", watch.Program);
    }

    /// <summary>The Canvas may go on only where the game surely isn't.</summary>
    [Theory]
    [InlineData("DISPLAY1", "DISPLAY2", true)]
    [InlineData("DISPLAY1", "DISPLAY1", false)]
    [InlineData("", "DISPLAY2", false)]
    [InlineData("DISPLAY1", "", false)]
    public void AGameOnAnotherScreenIsElsewhere(string game, string own, bool elsewhere) =>
        Assert.Equal(elsewhere, GameWatch.IsElsewhere(game, own));

    [Fact]
    public void AFilmInABrowserIsNoGame()
    {
        var watch = new GameWatch();
        Assert.False(watch.Step(2, (1, Game with { Program = "chrome" }), _ => true));
        Assert.False(watch.Active);
        Assert.False(watch.Step(2, null, _ => true));
    }

    [Fact]
    public void StoppingEndsIt()
    {
        var watch = new GameWatch();
        Assert.False(watch.Stop());
        watch.Step(3, (1, Game), _ => true);
        Assert.True(watch.Stop());
        Assert.False(watch.Active);
    }
}
