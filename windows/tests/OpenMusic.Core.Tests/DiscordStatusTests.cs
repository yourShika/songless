using OpenMusic.Core.Discord;

namespace OpenMusic.Core.Tests;

public class DiscordStatusTests
{
    private sealed class Music : INowPlayingSource
    {
        public NowPlayingSnapshot? Current { get; set; }
        public event Action? Changed;
        public void Change() => Changed?.Invoke();
    }

    private sealed class Profile : IDiscordStatus
    {
        public List<string> Said { get; } = [];
        public DiscordSong? Last { get; private set; }
        public string? Why { get; set; }
        private Action? _answer;

        public void Pump()
        {
            var answer = _answer;
            _answer = null;
            answer?.Invoke();
        }

        public void Show(DiscordSong song, Action<string?> done)
        {
            Said.Add(song.Title);
            Last = song;
            _answer = () => done(Why);
        }

        public void Clear() => Said.Add("-");
        public void Dispose() => Said.Add("x");
    }

    private readonly Music _music = new();
    private readonly Profile _profile = new();
    private readonly DiscordStatus _status;
    private DateTime _now = new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);

    public DiscordStatusTests()
    {
        _status = new DiscordStatus(_music, _ => { }) { Clock = () => _now };
        _music.Changed += () => _status.Soon();
    }

    private void Play(string title, double position = 0, bool plays = true, double rate = 1)
    {
        _music.Current = new NowPlayingSnapshot
        {
            Track = new Track { Provider = ProviderId.YouTubeMusic, ProviderID = title, Title = title, Artists = [] },
            Position = position, Duration = 200, IsPlaying = plays, Rate = rate,
        };
        _music.Change();
    }

    private void Wait(double seconds)
    {
        for (var t = 0.0; t < seconds; t += 0.25)
        {
            _now += TimeSpan.FromSeconds(0.25);
            if (_music.Current is { IsPlaying: true } now) _music.Current = now with { Position = now.Position + 0.25 * now.Rate };
            _status.Tick();
        }
    }

    [Fact]
    public void SkippingThroughSongsSendsOnlyTheLastOne()
    {
        _status.Start(() => _profile);
        Play("One");
        Play("Two");
        Play("Three");
        Wait(3);
        Assert.Equal(["Three"], _profile.Said);
        Assert.True(_status.Reached);
        Play("Four");
        Wait(0.5);
        Assert.Equal(["Three"], _profile.Said); // not yet: at most one every 4 s
        Wait(3);
        Assert.Equal(["Three", "Four"], _profile.Said);
    }

    [Fact]
    public void PauseAndPrivateSessionClearIt()
    {
        var isPrivate = false;
        _status.IsPrivate = () => isPrivate;
        _status.Start(() => _profile);
        Play("One");
        Wait(5);
        Play("One", 5, plays: false);
        Wait(5);
        Play("One", 5);
        Wait(5);
        isPrivate = true;
        _status.Soon(now: true);
        Wait(5);
        Assert.Equal(["One", "-", "One", "-"], _profile.Said);
        Wait(15);
        Assert.False(_status.IsBusy);
    }

    [Fact]
    public void ASeekMovesTheTimesAndTheTempoCounts()
    {
        _status.Start(() => _profile);
        Play("One", rate: 2);
        Wait(6);
        var first = _profile.Last!;
        Assert.Equal(100, first.End!.Value - first.Start, 3);
        Play("One", 100, rate: 2);
        Wait(6);
        Assert.Equal(2, _profile.Said.Count);
        Assert.InRange(first.Start - _profile.Last!.Start, 40, 60);
    }

    [Fact]
    public void WithoutDiscordItTriesAgain()
    {
        _profile.Why = "no Discord";
        _status.Start(() => _profile);
        Play("One");
        Wait(5);
        Assert.False(_status.Reached);
        _profile.Why = null;
        Wait(12);
        Assert.True(_status.Reached);
        Assert.Equal(["One", "One"], _profile.Said);
        _status.Stop();
        Assert.Equal(["One", "One", "-", "x"], _profile.Said);
        Assert.False(_status.IsRunning);
    }
}
