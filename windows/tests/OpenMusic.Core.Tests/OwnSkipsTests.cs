using OpenMusic.Core.Library;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>A next song that is one of the listener's files and can't play: its match goes into its entry, or it is passed over
/// until its file is there again or it has a match.</summary>
public class OwnSkipsTests
{
    private sealed class Setup
    {
        public PlayerController Player { get; } = new(new ManualScheduler()) { Autoplay = false };
        public FakeProvider YouTube { get; } = new();
        public FakeEngine Engine => YouTube.Engine;
        public List<PlayerController.LoadFailure> Ahead { get; } = [];
        public HashSet<string> Here { get; } = [];
        public Dictionary<string, Track> Matches { get; } = [];
        public OwnSkips Skips { get; }
        public List<Track> Songs { get; } = MakeTracks(3, provider: ProviderId.Local);

        public Setup()
        {
            Player.Register(YouTube);
            Player.Register(new FakeProvider(ProviderId.Local, Engine));
            Player.PlaysElsewhere = song => OwnShare.PlaysElsewhere(Here.Contains(song.Id), MatchOf(song));
            Player.PlaysItself = song => Here.Contains(song.Id);
            Player.Substitute = (song, _) => Task.FromResult(OwnShare.StandIn(song, MatchOf(song)));
            Player.StandInAhead = (next, _) => Player.PlaysElsewhere(next) ? Player.Substitute(next, new PlaysElsewhereException("")) : Task.FromResult<Track?>(null);
            Skips = new OwnSkips(Player, song => Here.Contains(song.Id), song => Matches.GetValueOrDefault(song.Id));
            Player.OnPassedOver = Ahead.Add;
            Here.UnionWith([Songs[0].Id, Songs[2].Id]);
        }

        private OwnMatch? MatchOf(Track song) => Matches.TryGetValue(song.Id, out var match) ? new OwnMatch(match, false, 0) : null;

        public void Lose(Track song)
        {
            Here.Remove(song.Id);
            Engine.UnpreparableIds.Add(song.Id);
            Engine.FailingIds.Add(song.Id);
        }

        public async Task PlayAsync(int startAt = 0)
        {
            Player.Play(Songs, startAt);
            Assert.True(await WaitUntil(() => Player.State == PlaybackState.Playing));
        }

        public async Task Prepared(string id) => Assert.True(await WaitUntil(() => Engine.LastPrepared.Id == id), $"{Engine.LastPrepared.Id} instead of {id}");
        public bool IsSkipped => Player.IsPassedOver(Player.Queue.Single(e => (e.PlaysFor ?? e.Track).Id == Songs[1].Id).Uid);
    }

    [Fact]
    public void AFileThatIsGoneIsPassedOverAndTriedAgainOnceItIsThere() => OnMain(async () =>
    {
        var s = new Setup();
        s.Lose(s.Songs[1]);
        await s.PlayAsync();
        await s.Prepared(s.Songs[2].Id);
        Assert.True(s.IsSkipped);
        // Something else changed: it is neither tried nor told again.
        s.Skips.LookAgain();
        Assert.True(s.IsSkipped);
        Assert.Single(s.Ahead);
        s.Here.Add(s.Songs[1].Id);
        s.Engine.UnpreparableIds.Clear();
        s.Engine.FailingIds.Clear();
        s.Skips.LookAgain();
        await s.Prepared(s.Songs[1].Id);
        Assert.False(s.IsSkipped);
        Assert.Single(s.Ahead);
    });

    /// <summary>Told at its turn once, so nothing is said when it is found to be next again; but its file is looked for.</summary>
    [Fact]
    public void AFileThatFailedAtItsTurnIsTriedAgainOnceItIsThere() => OnMain(async () =>
    {
        var s = new Setup();
        s.Player.RepeatMode = RepeatMode.All;
        s.Lose(s.Songs[1]);
        await s.PlayAsync(1);
        Assert.True(await WaitUntil(() => s.Player.Current?.Id == s.Songs[2].Id && s.Player.State == PlaybackState.Playing));
        s.Player.Next();
        Assert.True(await WaitUntil(() => s.Player.Current?.Id == s.Songs[0].Id && s.Player.State == PlaybackState.Playing && s.IsSkipped));
        s.Here.Add(s.Songs[1].Id);
        s.Engine.UnpreparableIds.Clear();
        s.Engine.FailingIds.Clear();
        s.Skips.LookAgain();
        Assert.False(s.IsSkipped);
        await s.Prepared(s.Songs[1].Id);
        Assert.Empty(s.Ahead);
    });

    [Fact]
    public void AMatchFoundMeanwhilePlaysInItsPlace() => OnMain(async () =>
    {
        var s = new Setup();
        s.Lose(s.Songs[1]);
        await s.PlayAsync();
        await s.Prepared(s.Songs[2].Id);
        s.Matches[s.Songs[1].Id] = MakeTracks(1, "match")[0];
        s.Skips.LookAgain();
        await s.Prepared("youtubeMusic:match0");
        Assert.False(s.IsSkipped);
        Assert.Equal((s.Songs[1].Id, s.Songs[1].Title), (s.Player.Queue[1].PlaysFor?.Id, s.Player.Queue[1].Track.Title));
    });

    [Fact]
    public void ABrokenFileThatIsNotedAsBrokenIsToldOnce() => OnMain(async () =>
    {
        var s = new Setup();
        s.Lose(s.Songs[1]);
        s.Here.Add(s.Songs[1].Id);
        await s.PlayAsync();
        await s.Prepared(s.Songs[2].Id);
        s.Here.Remove(s.Songs[1].Id);
        s.Skips.LookAgain();
        s.Skips.LookAgain();
        await Task.Delay(100);
        Assert.True(s.IsSkipped);
        Assert.Single(s.Ahead);
    });

    [Fact]
    public void ABrokenFileWithAMatchPlaysFromItWithoutBeingPassedOver() => OnMain(async () =>
    {
        var s = new Setup();
        s.Lose(s.Songs[1]);
        s.Here.Add(s.Songs[1].Id);
        s.Matches[s.Songs[1].Id] = MakeTracks(1, "match")[0];
        await s.PlayAsync();
        await s.Prepared("youtubeMusic:match0");
        Assert.Empty(s.Ahead);
    });
}
