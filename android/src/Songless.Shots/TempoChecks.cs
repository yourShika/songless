using OpenMusic.Core;
using Songless.Mobile.App;
using Songless.Mobile.Audio;
using Songless.Mobile.Design;
using Songless.Mobile.PlayerViews;
using Songless.Mobile.Views;

/// <summary>The next song's tempo in the transition editor, without its looks: picked, stepped, put back and kept.</summary>
internal static class TempoChecks
{
    private const double Length = 200;

    public static IEnumerable<(string, Func<string?>)> All(AppModel model, Shell shell, Action<Task> wait) =>
    [
        ("flow-tempo", () => PlaceChecks.Guarded(model, shell, PlaceChecks.Run, () => new[] { FlowVersion.Experimental, FlowVersion.Classic }.Select(v => Picked(model, wait, v) is { } wrong ? $"{v}: {wrong}" : null).FirstOrDefault(w => w is not null))),
        ("flow-tempo-steps", () => PlaceChecks.Guarded(model, shell, PlaceChecks.Run, () => Stepped(model, wait))),
        ("flow-tempo-without-a-beat", () => PlaceChecks.Guarded(model, shell, PlaceChecks.Run, () => NoBeat(model, wait))),
        ("flow-tempo-places", () => PlaceChecks.Guarded(model, shell, PlaceChecks.Run, () => WithPlaces(model, wait))),
    ];

    private static TransitionWork Open(AppModel model, Action<Task> wait)
    {
        var (a, b) = PlaceChecks.Songs(model);
        var work = new TransitionWork(a, b);
        wait(work.LoadAsync());
        return work;
    }

    /// <summary>Two songs at these tempos; 0: a chord without a beat.</summary>
    private static void Play(AppModel model, double bpmA, double bpmB)
    {
        var (a, b) = PlaceChecks.Songs(model);
        FlowLab.Sample(a, Sound(bpmA, 220), streamed: true);
        FlowLab.Sample(b, Sound(bpmB, 330), streamed: true);
        static float[] Sound(double bpm, double note)
        {
            if (bpm > 0) return FlowShots.Song(bpm, note, Length);
            var sound = new float[(int)(Length * FlowAnalyzer.Rate)];
            for (var i = 0; i < sound.Length; i++) sound[i] = (float)(Math.Sin(2 * Math.PI * note * i / FlowAnalyzer.Rate) * 0.2);
            return sound;
        }
    }

    private static bool Is(TransitionWork work, TempoMode mode, double rate) =>
        work.Tempo.Mode == mode && Math.Abs(work.Plan!.Rate - rate) < 0.004 && Math.Abs(work.Tempo.Rate - work.Plan.Rate) < 1e-6
        && work.TempoChoices.Count(c => c.IsChecked) == (mode == TempoMode.Set ? 0 : 1);

    private static string Shown(TransitionWork work) => $"{work.Tempo.Mode} x{work.Plan!.Rate:F4}, \"{work.TempoText}\", \"{work.TempoChange}\"";

    private static string? Picked(AppModel model, Action<Task> wait, FlowVersion version)
    {
        // Too far apart for Flow to bend by itself, near enough to be brought on the beat.
        Play(model, 126, 96);
        model.Flow.Version = version;
        model.Flow.SetTransition(null, Id(0), Id(1));
        var other = version == FlowVersion.Classic ? FlowVersion.Experimental : FlowVersion.Classic;
        var work = Open(model, wait);
        if (!Is(work, TempoMode.Automatic, 1) || work.CanReset || work.TempoChange is not null) return $"opened it shows {Shown(work)}";
        var (label, style, mix) = (FlowText.Line(work.Choice), work.Choice.Style, work.Choice.Mix);

        work.Take(TempoPick.OnBeat);
        if (!Is(work, TempoMode.Match, 126 / 96.0) || work.TempoText != "126 BPM" || work.TempoChange != "96 \u2192 126 BPM") return $"matched it shows {Shown(work)}";
        if (work.Plan!.RunsFree || work.TemposTooFar || !work.IsChanged || !work.CanReset) return "matched, it counts as unmatched or unchanged";
        work.Take(new TempoPick(false, 1.2));
        if (!Is(work, TempoMode.Set, 1.2) || !work.Plan!.RunsFree || work.TempoText != L.F("%@ BPM", 115.2.ToString(L.Culture)) || work.TempoSpoken != work.TempoText) return $"at 1.2 it shows {Shown(work)}";
        if (work.TempoLine() != work.TempoText) return $"at 1.2 the line says \"{work.TempoLine()}\"";
        if ((FlowText.Line(work.Choice), work.Choice.Style, work.Choice.Mix) != (label, style, mix)) return $"a tempo makes \"{label}\" \"{FlowText.Line(work.Choice)}\"";

        // Whatever else is picked, it stays.
        work.Take(12);
        work.Use(other);
        if (!Is(work, TempoMode.Set, 1.2)) return $"the other Flow has it at {Shown(work)}";
        work.Use(version);
        if (!Is(work, TempoMode.Set, 1.2)) return $"back again it has {Shown(work)}";
        if (work.Version == FlowVersion.Experimental) { work.NextVariant(); if (!Is(work, TempoMode.Set, 1.2)) return $"another variant has it at {Shown(work)}"; }

        work.Save();
        var saved = model.Flow.TransitionBetween(Id(0), Id(1));
        if (saved is not { TempoMatch: false, TempoRate: 1.2 }) return $"saved: {saved}";
        var again = Open(model, wait);
        if (again.IsChanged || !again.CanReset || !Is(again, TempoMode.Set, 1.2) || !again.Plan!.SameTiming(work.Plan!)) return $"saved and opened again it shows {Shown(again)}";
        again.Reset();
        if (again.CanReset || again.Choice.HasTempo || !Is(again, TempoMode.Automatic, 1)) return $"Reset leaves {Shown(again)}";
        again.Take(TempoPick.Own);
        if (!Is(again, TempoMode.Own, 1) || again.TempoText != "96 BPM" || !again.CanReset) return $"Own Tempo shows {Shown(again)}";

        // A cut has nothing to bend.
        again.Use(FlowVersion.Classic);
        again.Take(new TempoPick(false, 1.2));
        again.Pick(TransitionStyle.Cut);
        if (again.Tempo is not { CanChange: false, CanLower: false, CanRaise: false } || again.Plan!.Rate != 1) return $"a cut shows {Shown(again)}";
        again.Pick(TransitionStyle.Blend);
        if (!Is(again, TempoMode.Set, 1.2)) return $"after a cut it shows {Shown(again)}";
        work.Close();
        again.Close();
        return null;

        string Id(int song) => AppModel.FlowId(song == 0 ? PlaceChecks.Songs(model).A : PlaceChecks.Songs(model).B);
    }

    private static string? Stepped(AppModel model, Action<Task> wait)
    {
        Play(model, 100, 97);
        var work = Open(model, wait);
        // Up from its own: 98, 99, 100 on the beat, where a held button stops, and on.
        work.Take(TempoPick.Own);
        var texts = new List<string>();
        for (var i = 0; i < 5; i++) texts.Add($"{(work.StepTempo(true) ? "stop " : "")}{work.TempoText} {work.Tempo.Mode}");
        var wanted = "98 BPM Set, 99 BPM Set, stop 100 BPM Match, 101 BPM Set, 102 BPM Set";
        if (string.Join(", ", texts) != wanted) return $"up from 97: {string.Join(", ", texts)}";
        texts.Clear();
        for (var i = 0; i < 6; i++) texts.Add($"{(work.StepTempo(false) ? "stop " : "")}{work.TempoText} {work.Tempo.Mode}");
        wanted = "101 BPM Set, stop 100 BPM Match, 99 BPM Set, 98 BPM Set, stop 97 BPM Own, 96 BPM Set";
        if (string.Join(", ", texts) != wanted) return $"down from 102: {string.Join(", ", texts)}";
        // To both ends, and no further.
        for (var i = 0; i < 80 && work.Tempo.CanLower; i++) work.StepTempo(false);
        if (work.Tempo.CanLower || Math.Abs(work.Plan!.Rate - TransitionChoice.LeastRate) > 1e-6) return $"the lowest is {Shown(work)}";
        for (var i = 0; i < 120 && work.Tempo.CanRaise; i++) work.StepTempo(true);
        if (work.Tempo.CanRaise || Math.Abs(work.Plan!.Rate - TransitionChoice.MostRate) > 1e-6) return $"the highest is {Shown(work)}";
        work.Close();
        return null;
    }

    private static string? NoBeat(AppModel model, Action<Task> wait)
    {
        Play(model, 124, 0);
        var work = Open(model, wait);
        if (work.TempoText != "0 %" || work.TempoChange is not null || !work.TempoChoices[1].IsOff) return $"without a beat it shows {Shown(work)}";
        work.StepTempo(true);
        work.StepTempo(true);
        work.StepTempo(true);
        if (work.TempoText != "+3 %" || !Is(work, TempoMode.Set, 1.03)) return $"three up it shows {Shown(work)}";
        for (var i = 0; i < 5; i++) work.StepTempo(false);
        if (work.TempoText != "\u22122 %" || !Is(work, TempoMode.Set, 0.98)) return $"five down it shows {Shown(work)}";
        // Kept from a time there was a beat: as automatic, not a tempo made up.
        work.Take(TempoPick.OnBeat);
        if (!Is(work, TempoMode.Automatic, 1)) return $"matched without a beat it shows {Shown(work)}";
        work.Close();
        return null;
    }

    private static string? WithPlaces(AppModel model, Action<Task> wait)
    {
        Play(model, 126, 96);
        var work = Open(model, wait);
        work.Take(TempoPick.OnBeat);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        FlowLab.MadeUp.Until = gate.Task;
        work.Slide(true, 100.9);
        if (work.TempoText != "126 BPM") return $"under the finger it shows {Shown(work)}";
        work.Drop(true);
        PlaceChecks.Run(0.3);
        // While the beat there is measured the row stays as it is, and can be used.
        if (!work.IsMeasuring || work.TempoText != "126 BPM" || work.TempoChoices[1].IsOff) return $"while it is measured it shows {Shown(work)}";
        gate.SetResult();
        if (!PlaceChecks.Until(PlaceChecks.Run, () => !work.IsMeasuring)) return "never measured";
        if (!Is(work, TempoMode.Match, 126 / 96.0)) return $"at a place it shows {Shown(work)}";
        var place = work.Place(true);
        work.StepTempo(false);
        if (work.TempoText != "125 BPM" || Math.Abs(work.Place(true) - place) > 0.001) return $"a step at a place shows {Shown(work)}, at {work.Place(true):F3}, not {place:F3}";
        work.Reset();
        if (work.CanReset || work.Choice.HasPlace || work.Choice.HasTempo) return "Reset leaves a place or a tempo";
        work.Close();
        return null;
    }
}
