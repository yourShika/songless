using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.VisualTree;
using OpenMusic.Core;
using Songless.Mobile.App;
using Songless.Mobile.Audio;
using Songless.Mobile.Design;
using Songless.Mobile.Pages;
using Songless.Mobile.PlayerViews;
using Songless.Mobile.Views;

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

    /// <summary>What TalkBack gets of Flow's choices: which one is taken, also after a tap, and an intensity it can read and
    /// change.</summary>
    public static string? SpokenChoices(AppModel model, Shell shell, Action<double> pump)
    {
        var taken = -1;
        var segments = new Segments(["One", "Two"], 0, at => taken = at);
        var parts = segments.GetVisualDescendants().OfType<Press>().Select(ControlAutomationPeer.CreatePeerForElement).ToList();
        if (States(parts) != "On Off") return $"at first the two halves are {States(parts)}";
        var told = 0;
        foreach (var part in parts) part.PropertyChanged += (_, e) => told += e.Property == AutomationElementIdentifiers.NameProperty ? 1 : 0;
        DoubleTap(parts[1]);
        if (told != 2) return $"Android hears of {told} changed halves, not of both";
        if (taken != 1 || States(parts) != "Off On") return $"after a tap on the second half they are {States(parts)}";

        var flow = model.Flow;
        var (mode, version, taste) = (model.TransitionMode, flow.Version, flow.Taste);
        try
        {
            model.TransitionMode = TransitionMode.Flow;
            (flow.Version, flow.Taste) = (FlowVersion.Experimental, taste with { Character = FlowCharacter.Balanced, Intensity = 95 });
            var page = new SettingsSheet().ToTransitions();
            model.ShowSheet(page);
            pump(0.6);
            foreach (var character in Enum.GetValues<FlowCharacter>())
            {
                var row = Named(FlowText.Title(character));
                if (row?.GetName() != $"{FlowText.Title(character)}, {FlowText.Detail(character)}") return $"{character} is read as \"{row?.GetName()}\"";
                if (row.GetProvider<IToggleProvider>()?.ToggleState != (character == FlowCharacter.Balanced ? ToggleState.On : ToggleState.Off)) return $"{character}: nothing says whether it is taken";
            }
            var slider = page.GetVisualDescendants().OfType<Songless.Mobile.Views.Slider>().Single();
            var range = ControlAutomationPeer.CreatePeerForElement(slider);
            if (!range.IsControlElement() || range.GetName() != L.T("Effect Intensity") || range.GetProvider<IRangeValueProvider>() is not { Value: 95, Minimum: 0, Maximum: 100, SmallChange: 5 } value) return "the intensity's slider isn't there";
            string Button(int percent) => $"{L.T("Effect Intensity")}, {percent} %";
            var (less, more) = (Named(Button(90)), Named(Button(100)));
            if (less is null || more is null) return "no buttons for 90 and 100 %";
            told = 0;
            range.PropertyChanged += (_, e) => told += e.Property == AutomationElementIdentifiers.NameProperty ? 1 : 0;
            less.PropertyChanged += (_, e) => told += e.Property == AutomationElementIdentifiers.NameProperty ? 1 : 0;
            DoubleTap(more);
            if (told != 2) return $"Android hears {told} times of the new intensity, not of the slider and of minus";
            if (flow.Taste.Intensity != 100 || less.GetName() != Button(95)) return $"plus made {flow.Taste.Intensity} %, minus is then \"{less.GetName()}\"";
            DoubleTap(more);
            DoubleTap(less);
            if (flow.Taste.Intensity != 95) return $"100 %, plus, minus made {flow.Taste.Intensity} %";
            value.SetValue(42);
            if (flow.Taste.Intensity != 40) return $"set to 42 it is {flow.Taste.Intensity} %, not 40";
            // A row that switches: once for a double tap, not on and off again.
            DoubleTap(Named(L.T("Advanced"))!);
            return Named(L.T("Advanced"))!.GetProvider<IToggleProvider>()?.ToggleState == ToggleState.On ? null : "Advanced doesn't open";

            AutomationPeer? Named(string begins) => page.GetVisualDescendants().OfType<Press>().Select(ControlAutomationPeer.CreatePeerForElement).FirstOrDefault(p => p.GetName()?.StartsWith(begins) == true);
        }
        finally
        {
            shell.CloseOverlays();
            pump(0.4);
            (model.TransitionMode, flow.Version, flow.Taste) = (mode, version, taste);
        }

        // As Avalonia's Android side does it: each provider there is.
        static void DoubleTap(AutomationPeer peer)
        {
            var (invoke, toggle) = (peer.GetProvider<IInvokeProvider>(), peer.GetProvider<IToggleProvider>());
            invoke?.Invoke();
            toggle?.Toggle();
        }
        static string States(IEnumerable<AutomationPeer> parts) => string.Join(" ", parts.Select(p => p.GetProvider<IToggleProvider>()?.ToggleState.ToString() ?? "none"));
    }

    /// <summary>A transition planned while the queue is open already: the next song's row says it and has its button.</summary>
    public static string? SpokenQueue(AppModel model, Shell shell, Action<double> pump)
    {
        var player = model.Player;
        try
        {
            FlowMarker.Mark = null;
            model.Play(model.Mixes.Sorted.First(m => m.Tracks.Count > 4).Tracks, new PlaybackContext(PlaybackContextKind.Playlist, "Late Night Drive"), 0);
            pump(1);
            shell.NowPlaying.ShowAtOnce(PlayerMode.Queue);
            pump(1);
            var (from, to) = (player.Current!, player.UpNext[0].Track);
            var row = shell.NowPlaying.GetVisualDescendants().OfType<FlowQueueLine>().Single().FindAncestorOfType<Press>()!;
            var peer = ControlAutomationPeer.CreatePeerForElement(row);
            if (peer.GetName() != to.DisplayTitle || peer.GetChildren().Count != 0) return $"without a transition the row is \"{peer.GetName()}\" with {peer.GetChildren().Count} buttons";
            var mark = new FlowMark { TrackId = from.Id, NextId = to.Id, Start = 100, End = 111, NextStart = 1, NextEnd = 12, Length = 11, Blend = FlowBlend.Harmonic };
            FlowMarker.Mark = mark;
            pump(0.2);
            var said = FlowSongs.Words(mark)[0];
            if (peer.GetName() != $"{to.DisplayTitle}, {said}") return $"planned, the row is \"{peer.GetName()}\"";
            if (peer.GetChildren() is not [var button] || button.GetName() != said) return $"planned, it has {peer.GetChildren().Count} buttons";
            FlowMarker.Mark = null;
            pump(0.2);
            return peer.GetName() == to.DisplayTitle && peer.GetChildren().Count == 0 ? null : $"taken away, the row is \"{peer.GetName()}\" with {peer.GetChildren().Count} buttons";
        }
        finally
        {
            FlowMarker.Mark = null;
            shell.NowPlaying.Show(false);
            player.Pause();
            pump(0.4);
        }
    }

    /// <summary>The queue's line: with the seconds both are heard, without for a cut.</summary>
    public static string? QueueLine()
    {
        var mark = new FlowMark { TrackId = "a", NextId = "b", Start = 238, End = 249, Length = 11, Blend = FlowBlend.Harmonic };
        // Narrow, the way's name goes first.
        if (FlowSongs.Words(mark) is not { Length: 5 } words || !words.Take(3).All(w => w.EndsWith(L.F("%lld s", 11))) || words[2].Contains(L.T("Harmonic Blend"))) return "no seconds for eleven of them";
        // Narrow, the words before the time go before the way and the length do.
        if (words[1] != $"3:58 · {L.T("Harmonic Blend")} · {L.F("%lld s", 11)}" || words[3] != $"3:58 · {L.T("Harmonic Blend")}") return $"narrow it says \"{words[1]}\" and \"{words[3]}\"";
        var cut = FlowSongs.Words(mark with { Style = TransitionStyle.Cut, Blend = null, Length = 0.03 });
        return cut.Length == 3 && !cut[0].Contains(L.F("%lld s", 0)) ? null : $"a cut says \"{cut[0]}\"";
    }
}
