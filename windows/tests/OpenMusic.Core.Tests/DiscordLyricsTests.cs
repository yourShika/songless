using OpenMusic.Core.Discord;

namespace OpenMusic.Core.Tests;

public class DiscordLyricsTests
{
    private static string Long(string word) => (word + " made-up words that keep going on and on for a long while here").PadRight(61, '.');

    [Fact]
    public void OneLineAndWhenTheNextStarts()
    {
        var lyrics = new Lyrics([new(10, "First made-up line"), new(20, "Second made-up line")]);
        Assert.Equal(new DiscordLyrics.View(null, 10), DiscordLyrics.At(lyrics, 5, 4));
        Assert.Equal(new DiscordLyrics.View("First made-up line", 20), DiscordLyrics.At(lyrics, 12, 4));
        // A quarter second early, as on screen.
        Assert.Equal("Second made-up line", DiscordLyrics.At(lyrics, 19.75, 4).Text);
        Assert.Equal(new DiscordLyrics.View("Second made-up line", null), DiscordLyrics.At(lyrics, 25, 4));
    }

    [Fact]
    public void LinesWithinReachGoTogether()
    {
        var lyrics = new Lyrics([new(10, "One"), new(11.5, "Two"), new(null, "untimed"), new(13, "Three"), new(20, "Four")]);
        Assert.Equal(new DiscordLyrics.View("One · Two · Three", 20), DiscordLyrics.At(lyrics, 10, 4));
        // Twice the tempo: an update covers twice as much of the song.
        Assert.Equal(new DiscordLyrics.View("One · Two", 13), DiscordLyrics.At(lyrics, 10, 2));
    }

    [Fact]
    public void OnlyWhatDiscordTakesIsJoined()
    {
        var (one, two, three) = (Long("One"), Long("Two"), Long("Three"));
        var lyrics = new Lyrics([new(10, one), new(11, two), new(12, three)]);
        var view = DiscordLyrics.At(lyrics, 10, 4);
        Assert.Equal(new DiscordLyrics.View(one, 11), view);
        var short1 = new string('a', 50);
        var short2 = new string('b', 50);
        var short3 = new string('c', 50);
        lyrics = new Lyrics([new(10, short1), new(11, short2), new(12, short3)]);
        view = DiscordLyrics.At(lyrics, 10, 4);
        Assert.Equal(short1 + " · " + short2, view.Text);
        Assert.Equal(12, view.Next);
        Assert.True(DiscordText.Size("♪ " + view.Text) <= DiscordText.MaxBytes);
        // " · c" is five bytes: 124 beside "♪ " (four) are Discord's 128.
        var fits = new string('b', 119);
        Assert.Equal(fits + " · c", DiscordLyrics.At(new Lyrics([new(10, fits), new(11, "c")]), 10, 4).Text);
        Assert.Equal(128, DiscordText.Size("♪ " + fits + " · c"));
        Assert.Equal(fits + "b", DiscordLyrics.At(new Lyrics([new(10, fits + "b"), new(11, "c")]), 10, 4).Text);
        // Bytes, not letters: 60 times "ł" are 120 of them.
        var polish = new string('ł', 60);
        Assert.Equal(polish, DiscordLyrics.At(new Lyrics([new(10, polish), new(11, "c")]), 10, 4).Text);
    }

    [Fact]
    public void ABreakShowsNoLineAndIsNotJoinedAcross()
    {
        var lyrics = new Lyrics([new(10, "First made-up line"), new(11, "  "), new(12, "Second made-up line")]);
        Assert.Equal(new DiscordLyrics.View("First made-up line", 11), DiscordLyrics.At(lyrics, 10, 4));
        Assert.Equal(new DiscordLyrics.View(null, 12), DiscordLyrics.At(lyrics, 11, 4));
        // A line without words ("♪") is a break too: Discord would say "♪ ♪".
        var notes = new Lyrics([new(10, "First made-up line"), new(11, "♪"), new(12, "Second made-up line")]);
        Assert.Equal(new DiscordLyrics.View("First made-up line", 11), DiscordLyrics.At(notes, 10, 4));
        Assert.Equal(new DiscordLyrics.View(null, 12), DiscordLyrics.At(notes, 11, 4));
    }

    [Fact]
    public void ALineStandsAtMostTwelveSeconds()
    {
        var lyrics = new Lyrics([new(10, "First made-up line"), new(40, "Second made-up line")]);
        Assert.Equal("First made-up line", DiscordLyrics.At(lyrics, 21.5, 4).Text);
        Assert.Equal(new DiscordLyrics.View(null, 40), DiscordLyrics.At(lyrics, 22, 4));
        Assert.Null(DiscordLyrics.At(new Lyrics([new(10, "Last made-up line")]), 30, 4).Text);
    }

    [Fact]
    public void UnsyncedLyricsShowNothing()
    {
        var lyrics = new Lyrics([new(null, "First made-up line"), new(null, "Second made-up line")]);
        Assert.Equal(new DiscordLyrics.View(null, null), DiscordLyrics.At(lyrics, 30, 4));
    }
}

/// <summary><see cref="DiscordStatus"/> with lyrics: what goes to Discord when, with a clock of its own.</summary>
public class DiscordStatusLyricsTests
{
    private sealed class Music : INowPlayingSource
    {
        public NowPlayingSnapshot? Current { get; set; }
        public event Action? Changed;
        public void Change() => Changed?.Invoke();
    }

    private sealed class Profile(Func<DateTime> clock) : IDiscordStatus
    {
        public List<(DateTime At, DiscordSong? Song)> Sent { get; } = [];
        private Action? _answer;

        public void Pump()
        {
            var answer = _answer;
            _answer = null;
            answer?.Invoke();
        }

        public void Show(DiscordSong song, Action<string?> done)
        {
            Sent.Add((clock(), song));
            _answer = () => done(null);
        }

        public void Clear() => Sent.Add((clock(), null));
        public void Dispose() { }
    }

    private static readonly DateTime Begin = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
    private readonly Music _music = new();
    private readonly Profile _profile;
    private readonly DiscordStatus _status;
    private DateTime _now = Begin;
    private Lyrics? _lyrics;
    private bool _on = true;

    public DiscordStatusLyricsTests()
    {
        _profile = new Profile(() => _now);
        _status = new DiscordStatus(_music, _ => { })
        {
            Clock = () => _now,
            LyricsOf = _ => _lyrics is { } lyrics ? (lyrics, 0) : null,
            ShowsLyrics = () => _on,
        };
        _music.Changed += () => _status.Soon();
    }

    private void Play(double position = 0, bool plays = true)
    {
        _music.Current = new NowPlayingSnapshot
        {
            Track = new Track { Provider = ProviderId.YouTubeMusic, ProviderID = "one", Title = "One", Artists = [] },
            Position = position, Duration = 200, IsPlaying = plays,
        };
        _music.Change();
    }

    private void Wait(double seconds)
    {
        for (var t = 0.0; t < seconds; t += 0.25)
        {
            _now += TimeSpan.FromSeconds(0.25);
            if (_music.Current is { IsPlaying: true } now) _music.Current = now with { Position = now.Position + 0.25 };
            _status.Tick();
        }
    }

    private static string Long(string word) => (word + " made-up words that keep going on and on for a long while here").PadRight(61, '.');

    private List<double> Times => [.. _profile.Sent.Select(s => (s.At - Begin).TotalSeconds)];
    private List<string?> Lines => [.. _profile.Sent.Select(s => s.Song?.Line)];

    [Fact]
    public void LinesFollowTheSongAtMostEveryFourSeconds()
    {
        _lyrics = new Lyrics([new(2, "First made-up line"), new(3.5, "Second made-up line"), new(10, "Third made-up line"), new(18, "Fourth made-up line"), new(26, ""), new(36, "Fifth made-up line")]);
        _status.Start(() => _profile);
        Play();
        Wait(40);
        // The first line is due at 1.75 s (with the second one, which follows within 4 s), but Discord takes the next update
        // at 4.25 s: by then only the second one is sung. A line that comes within 4 s joins the one sung, and once it's
        // sung, it stands alone; the break shows the artist.
        var (second, third, fourth) = ("Second made-up line", "Third made-up line", "Fourth made-up line");
        Assert.Equal([null, second, $"{second} · {third}", third, $"{third} · {fourth}", fourth, null, "Fifth made-up line"], Lines);
        Assert.Equal([0.25, 4.25, 8.25, 12.25, 16.25, 20.25, 25.75, 35.75], Times);
        // Each with the text of the moment it went: the song played on (the song started at the beginning).
        foreach (var (at, song) in _profile.Sent) Assert.Equal(DiscordLyrics.At(_lyrics, (at - Begin).TotalSeconds, 4).Text, song!.Line);
        Assert.All(Times.Zip(Times.Skip(1)), pair => Assert.True(pair.Second - pair.First >= 4));
    }

    [Fact]
    public void ALineThatStartsRightAfterIsWaitedForOnce()
    {
        // B starts 1.25 s after Discord takes the next update: that update waits for B. C would start 1.5 s after it too,
        // but an update waits only once.
        _lyrics = new Lyrics([new(2, Long("A")), new(5.75, Long("B")), new(6, Long("C")), new(30, Long("D"))]);
        _status.Start(() => _profile);
        Play();
        Wait(12);
        Assert.Equal([0.25, 5.5, 9.5], Times);
        Assert.Equal([null, Long("B"), Long("C")], Lines);
    }

    [Fact]
    public void TheLineWaitedForGoesOutWhileThePositionLagsBehind()
    {
        // The engine says where the song is only every half second (at 0.25, 0.75, … here), so between its ticks the position
        // stands still behind the clock. The update waits for B from a fresh position (4.25 s), and when B is due (5.5 s) the
        // position still says 5.25: B is what goes out all the same.
        _lyrics = new Lyrics([new(2, Long("A")), new(5.75, Long("B")), new(30, Long("C"))]);
        _status.Start(() => _profile);
        Play();
        for (var tick = 1; tick <= 32; tick++)
        {
            _now += TimeSpan.FromSeconds(0.25);
            if (tick % 2 == 1) _music.Current = _music.Current! with { Position = (_now - Begin).TotalSeconds };
            _status.Tick();
        }
        Assert.Equal([0.25, 5.5], Times);
        Assert.Equal([null, Long("B")], Lines);
    }

    [Fact]
    public void WithoutALineTheArtistShows()
    {
        _status.Start(() => _profile);
        Play();
        Wait(10);
        Assert.Equal([null], Lines);
        // The lyrics arrive (fetched meanwhile): the line follows.
        _lyrics = new Lyrics([new(15, "First made-up line"), new(40, "Second made-up line")]);
        Wait(10);
        Assert.Equal([null, "First made-up line"], Lines);
        Assert.Equal(14.75, Times[^1]);
        // Held for 12 s, then the artist again.
        Wait(15);
        Assert.Equal([null, "First made-up line", null], Lines);
        Assert.Equal(27, Times[^1]);
    }

    [Fact]
    public void TurnedOffTheArtistShows()
    {
        _on = false;
        _lyrics = new Lyrics([new(2, "First made-up line"), new(8, "Second made-up line")]);
        _status.Start(() => _profile);
        Play();
        Wait(10);
        Assert.Equal([null], Lines);
        _on = true;
        _status.Soon();
        Wait(2);
        Assert.Equal([null, "Second made-up line"], Lines);
        _on = false;
        Wait(5);
        Assert.Equal([null, "Second made-up line", null], Lines);
    }

    [Fact]
    public void AfterAStallTheLinesStillFollow()
    {
        _lyrics = new Lyrics([new(2, "First made-up line"), new(12, "Second made-up line")]);
        _status.Start(() => _profile);
        Play();
        Wait(5);
        // The music stood 3 s while it said it played: the song's place moved, but no seek was reported.
        _music.Current = _music.Current! with { Position = _music.Current.Position - 3 };
        Wait(12);
        Assert.Equal([null, "First made-up line", "First made-up line · Second made-up line", "Second made-up line"], Lines);
        Assert.Equal([0.25, 4.25, 11, 15], Times);
    }

    [Fact]
    public void PausedItIsClearedAndStaysQuiet()
    {
        _lyrics = new Lyrics([new(2, "First made-up line"), new(10, "Second made-up line"), new(20, "Third made-up line")]);
        _status.Start(() => _profile);
        Play();
        Wait(5);
        Play(5, plays: false);
        Wait(15);
        Assert.Equal([null, "First made-up line"], Lines[..2]);
        Assert.Equal(3, _profile.Sent.Count);
        Assert.Null(_profile.Sent[2].Song);
        Assert.False(_status.IsBusy);
    }
}
