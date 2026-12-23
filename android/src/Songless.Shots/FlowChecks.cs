using OpenMusic.Core;
using Songless.Mobile.App;
using Songless.Mobile.Audio;
using Songless.Mobile.Design;
using Songless.Mobile.PlayerViews;

/// <summary>The transition editor over two made-up songs against what playback announced, moved, saved, opened again.</summary>
internal static class FlowChecks
{
    public static string? Editor(AppModel model, Action<double> pump, Action<Task> wait)
    {
        var flow = model.Flow;
        var tracks = model.Mixes.Sorted.First(m => m.Tracks.Count > 4).Tracks;
        var (a, b) = (tracks[0], tracks[1]);
        var (was, taste) = (flow.Version, flow.Taste);
        try
        {
            (flow.Version, flow.Taste) = (FlowVersion.Experimental, taste with { Character = FlowCharacter.Creative });
            FlowLab.Sample(a, FlowShots.Song(124, 220));
            var turns = 0;
            foreach (var (bpm, note) in new[] { (96.0, 330.0), (122, 330), (126, 220), (118, 277), (128, 247) })
            {
                FlowLab.Sample(b, FlowShots.Song(bpm, note));
                FlowVariety.Shared.Clear();
                var best = Open(a, b).Plan!;
                // The best way played last: another one's turn, if one is about as good, and the editor says so too.
                FlowVariety.Shared.Played(best);
                var opened = Open(a, b);
                var announced = FlowTempo.Plan(opened.InfoA!, opened.InfoB!, opened.InfoA!.Length ?? 0, new TransitionChoice(), true, null, 1, 1,
                    FlowVariety.Shared.Recent, flow.Taste, FlowVariety.Shared.RecentBlends)!;
                if (opened.Plan!.Score!.Blend != announced.Score!.Blend) return $"announced {announced.Score.Blend}, shown {opened.Plan.Score.Blend}";
                if (announced.Score.Blend != best.Score!.Blend) turns++;
                // While they play into each other, the way is what it was picked as.
                FlowMarker.Mark = FlowMark.Of(best, a.Id, b.Id) with { Begun = true };
                var running = Open(a, b).Plan!.Score!.Blend;
                FlowMarker.Mark = null;
                if (running != best.Score.Blend) return $"{best.Score.Blend} runs, the editor shows {running}";
            }
            if (turns == 0) return "no pair where another way has its turn: nothing was checked";

            var varied = Open(a, b);
            // Moved: the same way, elsewhere, still this Flow's; saved and opened again as it was.
            var (way, start) = (varied.Plan!.Score!.Blend, varied.Plan.OutStart);
            varied.Move(first: true, -4);
            for (var i = 0; i < 3; i++) varied.Move(first: false, 1);
            if (varied.Plan?.Score?.Blend != way) return $"moved, {way} became {varied.Plan?.Score?.Blend}";
            if ((varied.Choice.OutShift, varied.Choice.InShift) != (-4, 3)) return $"moved by {varied.Choice.OutShift} and {varied.Choice.InShift}, not -4 and 3";
            if (Math.Abs(start - varied.Plan.OutStart - 4 * varied.Plan.Beat) > 0.01) return $"it begins {start - varied.Plan.OutStart:F2} s earlier";
            var moved = varied.Plan;
            varied.Save();
            foreach (var version in Enum.GetValues<FlowVersion>())
            {
                flow.Version = version;
                var again = Open(a, b);
                if (again.Version != FlowVersion.Experimental || again.IsChanged || !again.Plan!.SameTiming(moved)) return $"saved and opened again with Flow {version}, it is another transition";
            }
            varied.Forget();
            return null;
        }
        finally
        {
            (flow.Version, flow.Taste) = (was, taste);
            FlowMarker.Mark = null;
            FlowVariety.Shared.Clear();
            flow.SetTransition(null, AppModel.FlowId(a), AppModel.FlowId(b));
        }

        TransitionWork Open(Track from, Track to)
        {
            var work = new TransitionWork(from, to);
            wait(work.LoadAsync());
            return work;
        }
    }

    /// <summary>The queue's line: with the seconds both are heard, without for a cut.</summary>
    public static string? QueueLine()
    {
        var mark = new FlowMark { TrackId = "a", NextId = "b", Start = 238, End = 249, Length = 11, Blend = FlowBlend.Harmonic };
        // Narrow, the way's name goes first.
        if (FlowSongs.Words(mark) is not { Length: 3 } words || !words.Take(2).All(w => w.EndsWith(L.F("%lld s", 11))) || words[1].Contains(L.T("Harmonic Blend"))) return "no seconds for eleven of them";
        var cut = FlowSongs.Words(mark with { Style = TransitionStyle.Cut, Blend = null, Length = 0.03 });
        return cut.Length == 2 && !cut[0].Contains(L.F("%lld s", 0)) ? null : $"a cut says \"{cut[0]}\"";
    }
}
