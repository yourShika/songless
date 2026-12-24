#if DEBUG
namespace OpenMusic.App.Services;

public sealed partial class MediaPlaybackEngine
{
    /// <summary>What the self-test's <see cref="FlowProbe"/> notes of the engine. <c>Run</c>: 0 no transition, 1 its start
    /// is due, 2 the next song runs up silently, 3 both play; <c>Told</c> and <c>Own</c>: the tempo the player that sounds
    /// was told and the song's own.</summary>
    internal readonly record struct Probed(int Active, int Run, double T, double Length, string Fade, int Back, int Kept, double Told, double Own, double Level, string Track);

    internal Probed ProbeState
    {
        get
        {
            var (run, active, track, fade) = (_flowRun, _active, _track, _fade);
            return new Probed(active, run is null ? 0 : run.Begun ? 3 : run.Started ? 2 : 1,
                run is null ? 0 : Heard(run.SlotA) - run.Plan.OutStart, run?.Plan.Length ?? 0,
                fade is null ? "-" : fade.Outgoing is null ? "ramp" : "cross", _tempoReturn is null ? 0 : _tempoReturn.Swapping ? 2 : 1, _keptBend is null ? 0 : 1,
                _players[active].PlaybackSession.PlaybackRate, RateOf(track), Level(active), track?.Id ?? "-");
        }
    }

    /// <summary>The next song waits on the other player, and a transition into it is planned.</summary>
    internal bool ProbeReady => _standby is { Ready: true } && _flowPlan is not null;
    /// <summary>The next song's stream dies while it waits.</summary>
    internal void TestLoseNext() => Failed(_standby?.Item, "self-test", damaged: false);
    /// <summary>The way back to a song's own tempo finds no second player.</summary>
    internal bool TestNoWayBack { get; set; }
    /// <summary>The song playing as a transition left it: <paramref name="bend"/> times its own tempo, its sound
    /// <paramref name="held"/> s behind its player. Then its way back.</summary>
    internal async Task TestWayBack(double bend, double held)
    {
        if (_track is not { } track || !_opened) return;
        var (slot, player) = (_active, Active);
        player.PlaybackSession.PlaybackRate = bend * RateOf(track);
        await Task.Delay(700);
        FlowHost.Control(slot).HoldBack(held);
        await Task.Delay(2500);
        TempoReturnResult = "none";
        ReturnToOwnTempo(track);
    }
    /// <summary>Where the planned transition begins (s of the song).</summary>
    internal double? ProbePlanned => _flowPlan?.OutStart;
}
#endif
