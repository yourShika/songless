#if DEMO
using System.Diagnostics;
using Avalonia.Threading;
using OpenMusic.Core;
using Songless.Mobile.App;
using Songless.Mobile.Audio;
using PlaybackState = OpenMusic.Core.PlaybackState;

namespace Songless.Droid.Playback;

/// <summary>Demo builds: watches playback ten times a second and logs what a listener would hear or see go wrong (a song
/// that stands, jumps, stays quiet, two songs together for too long, a transition shown that isn't there), and says after a
/// scenario whether the song that plays is itself again.</summary>
public sealed partial class ExoEngine
{
    /// <summary>A transition runs, or its start does.</summary>
    internal bool Joins => _flowRun is not null;
    internal bool RunsUp => _flowRun is { Started: true, Begun: false };
    /// <summary>Nothing goes on between two songs any more.</summary>
    internal bool IsSettled => _flowRun is null && _tempoReturn is null && _tempoAgain is null && _fade is null;
    /// <summary>The song's own tempo on the player that sounds, at once.</summary>
    internal void TestStep() => ApplyTempo(Active, _track);

    /// <summary>The editor's preview of the transition that is planned, to its end.</summary>
    internal async Task TestPreviewAsync(double around)
    {
        if (_flowPlan is not { } plan || _track is not { } from || _next is not { } to) return;
        using var preview = MakePreview(plan, around);
        await preview.StartAsync(from, to, CancellationToken.None);
        while (!preview.IsOver) await Task.Delay(50);
        Log.Info(FormattableString.Invariant($"flow: preview over at {preview.Position:F2} s of {plan.Length:F2}"));
    }

    private DispatcherTimer? _watch;
    private readonly Stopwatch _watchClock = new();
    private double _expectUntil, _lastWatch, _lastPlace, _stoodSince = -1, _bothSince = -1, _quietSince = -1, _wrongSince = -1;
    private string? _lastSong, _wrong;
    private bool _begunBefore;
    private bool _toldStood, _toldQuiet, _toldWrong;
    private int _troubles, _slides;
    private ((string, string) Key, double Start) _counted;
    private double _longestBoth;
    private (string? Song, float Volume, float Level) _lastLevel;

    /// <summary>The listener does something now: a jump in the next moment is wanted.</summary>
    internal void Expect(double seconds = 1.2) => _expectUntil = _watchClock.Elapsed.TotalSeconds + seconds;

    internal void Watch(bool on)
    {
        _watch ??= Timer(100, WatchStep);
        if (!on) { _watch.Stop(); return; }
        _watchClock.Restart();
        (_stoodSince, _bothSince, _quietSince, _wrongSince, _troubles, _longestBoth) = (-1, -1, -1, -1, 0, 0);
        (_lastSong, _lastWatch, _lastPlace, _lastLevel) = (null, 0, 0, default);
        _watch.Start();
    }

    private void Trouble(string what)
    {
        _troubles++;
        Log.Info(FormattableString.Invariant($"watch: {_watchClock.Elapsed.TotalSeconds:F1} s: TROUBLE {what}"));
    }

    // Running up, the next song is still behind its silence.
    private double Heard(Deck deck) => deck.IsPlaying && deck.Seconds > 0 && !(RunsUp && deck == Other) ? deck.Player.Volume * (deck.Sound.Mix?.Invoke(deck.Seconds).Gain ?? 1) : 0;

    private void WatchStep()
    {
        var player = AppModel.Current.Player;
        var now = _watchClock.Elapsed.TotalSeconds;
        var plays = _opened && _wants && player.State == PlaybackState.Playing;
        var place = Active.Seconds;
        var (song, passed) = (_track?.Id, now - _lastWatch);
        // A song that goes into itself is at its start then.
        var begun = _flowRun is { Begun: true };
        var goesIn = begun && !_begunBefore;
        _begunBefore = begun;
        // Standing, or jumping, within one song.
        if (plays && song == _lastSong && _lastSong is not null && !goesIn)
        {
            var moved = place - _lastPlace;
            if (Math.Abs(moved) < 0.005)
            {
                if (_stoodSince < 0) (_stoodSince, _toldStood) = (_lastWatch, false);
                if (!_toldStood && now - _stoodSince > 0.6 && now > _expectUntil) { _toldStood = true; Trouble($"stands at {place:F1} s"); }
            }
            else
            {
                if (_toldStood) Log.Info(FormattableString.Invariant($"watch: went on after {now - _stoodSince:F1} s"));
                (_stoodSince, _toldStood) = (-1, false);
                var off = moved - passed * Active.Rate;
                if (now > _expectUntil && passed < 0.5 && Math.Abs(off) > 0.2) Trouble(FormattableString.Invariant($"jumps by {off:+0.00;-0.00} s to {place:F1} s"));
            }
        }
        else (_stoodSince, _toldStood) = (-1, false);
        (_lastSong, _lastWatch, _lastPlace) = (plays ? song : null, now, place);

        // Two songs at once: only as long as the transition is meant to be.
        var (a, b) = (Heard(Active), Heard(Other));
        if (a > 0.03 && b > 0.03)
        {
            if (_bothSince < 0) _bothSince = now;
            _longestBoth = Math.Max(_longestBoth, now - _bothSince);
            var most = (_flowRun?.Plan.Length ?? _fade?.Seconds ?? 0) + 1;
            if (now - _bothSince > most && now - _bothSince - passed <= most) Trouble(FormattableString.Invariant($"both songs for {now - _bothSince:F1} s"));
        }
        else _bothSince = -1;

        // The song's level steps though nobody turned anything and no other song is there.
        if (plays && _fade is null && !Joins)
        {
            var level = (Song: song, Volume: _volume, Level: Active.Player.Volume);
            if (level.Song == _lastLevel.Song && level.Volume == _lastLevel.Volume && Math.Abs(level.Level - _lastLevel.Level) > 0.01)
                Trouble(FormattableString.Invariant($"its volume steps from {_lastLevel.Level:F2} to {level.Level:F2}"));
            _lastLevel = level;
        }

        // Quiet though it plays.
        if (plays && a < 0.5 * _volume && b < 0.5 * _volume && !Joins && _fade is null)
        {
            if (_quietSince < 0) (_quietSince, _toldQuiet) = (now, false);
            if (!_toldQuiet && now - _quietSince > 0.8) { _toldQuiet = true; Trouble(FormattableString.Invariant($"quiet: {a:F2} and {b:F2}")); }
        }
        else _quietSince = -1;

        // The countdown falls: a start that moves back again and again never comes.
        if (plays && FlowMarker.Mark is { Begun: false } shown)
        {
            var key = (shown.TrackId, shown.NextId);
            if (_counted.Key == key && shown.Start - _counted.Start > 0.15 && now > _expectUntil && ++_slides == 3) Trouble(FormattableString.Invariant($"the transition's start slides, now to {shown.Start:F1} s"));
            if (_counted.Key != key) _slides = 0;
            _counted = (key, shown.Start);
        }
        else (_counted, _slides) = (default, 0);

        // The mark, told only when it stays wrong: the engine and the controller hear of a new song a moment apart.
        var wrong = MarkTrouble(player, plays);
        if (wrong is null) (_wrongSince, _toldWrong) = (-1, false);
        else
        {
            if (_wrongSince < 0 || wrong != _wrong) (_wrongSince, _toldWrong) = (now, false);
            if (!_toldWrong && now - _wrongSince > 0.6) { _toldWrong = true; Trouble("mark: " + wrong); }
        }
        _wrong = wrong;
    }

    /// <summary>What the player shows of a transition against what is so.</summary>
    private string? MarkTrouble(PlayerController player, bool plays = false)
    {
        if (FlowMarker.Mark is not { } mark) return _flowRun is { Begun: true } ? "none, though both songs play" : null;
        if (player.Current?.Id is not { } current) return "shown without a song";
        if (mark.Begun)
        {
            if (_flowRun is not { Begun: true }) return "says it runs, it doesn't";
            return mark.NextId == current ? null : "runs into a song that doesn't play";
        }
        if (FlowWanted?.Invoke() != true) return "shown with Flow off";
        if (mark.TrackId != current) return "is another song's";
        var next = player.RepeatMode == RepeatMode.One ? current
            : AppModel.Current.Following is { } following ? following.Track.Id
            : player.RepeatMode == RepeatMode.All ? player.Queue[0].Track.Id : null;
        if (mark.NextId != next) return "goes into a song that isn't next";
        if (Duration is { } length && mark.Start > length) return "lies past the end";
        if (plays && Duration - CurrentTime > 1 && mark.Start < CurrentTime + 0.6 && !_standbyReady) return "begins at once, and the next song isn't open";
        return mark.Start < CurrentTime - 0.6 ? "lies behind, and hasn't begun" : null;
    }

    /// <summary>After a scenario: waits until nothing goes on between two songs, and says whether the song plays as itself.
    /// </summary>
    internal async Task<string> VerdictAsync()
    {
        var player = AppModel.Current.Player;
        var waited = Stopwatch.StartNew();
        while (waited.Elapsed.TotalSeconds < 40 && (!IsSettled || player.State == PlaybackState.Loading)) await Task.Delay(100);
        await Task.Delay(1500);
        var (deck, song, from) = (Active, _track, Active.Seconds);
        var (blocks, clock) = (deck.Sound.Blocks, Stopwatch.StartNew());
        await Task.Delay(1000);
        var bad = new List<string>();
        var state = player.State;
        if (state == PlaybackState.Playing && deck == Active && song == _track)
        {
            var ran = (deck.Seconds - from) / clock.Elapsed.TotalSeconds;
            var (rate, level) = (PaceOf(deck, song), LevelOf(deck));
            if (Math.Abs(ran - rate) > 0.1) bad.Add(FormattableString.Invariant($"runs at {ran:F2}, not {rate:F2}"));
            if (Math.Abs(deck.Rate - rate) > 0.0005) bad.Add(FormattableString.Invariant($"tempo {deck.Rate:F3}, its own is {rate:F3}"));
            if (Math.Abs(deck.Player.Volume - level) > 0.01 || level < player.Volume - 0.01) bad.Add(FormattableString.Invariant($"volume {deck.Player.Volume:F2} of {level:F2}"));
            if (!deck.Sound.IsPlain) bad.Add("still through a filter or a volume");
            if (deck.Sound.Blocks == blocks) bad.Add("no sound goes through");
            if (Other.IsPlaying) bad.Add("the other player still plays");
            if (Math.Abs(player.CurrentTime - deck.Seconds) > 0.6) bad.Add(FormattableString.Invariant($"shown at {player.CurrentTime:F1}, heard at {deck.Seconds:F1}"));
        }
        else if (state == PlaybackState.Playing) bad.Add("changed songs meanwhile");
        if (player.Current?.Id != _track?.Id) bad.Add($"shows “{player.Current?.Title}”, holds “{_track?.Title}”");
        if (MarkTrouble(player) is { } wrong) bad.Add("mark: " + wrong);
        return FormattableString.Invariant($"{(bad.Count == 0 && _troubles == 0 ? "OK" : "BAD")} “{player.Current?.Title}” at {player.CurrentTime:F1}, {state}, ×{deck.Rate:F3}, volume {deck.Player.Volume:F2}, {(deck.Sound.IsPlain ? "untouched" : "not untouched")}, settled in {Math.Max(0, waited.Elapsed.TotalSeconds - 2.5):F1} s, both at most {_longestBoth:F1} s, {_troubles} troubles{(bad.Count == 0 ? "" : ": " + string.Join("; ", bad))}");
    }
}
#endif
