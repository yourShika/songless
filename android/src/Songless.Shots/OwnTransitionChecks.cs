using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.VisualTree;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Songless.Mobile.App;
using Songless.Mobile.Audio;
using Songless.Mobile.Design;
using Songless.Mobile.Pages;
using Songless.Mobile.PlayerViews;
using Songless.Mobile.Views;

/// <summary>A transition made for two songs reads as the listener's own (<c>--checks</c>, and pictures as <c>flow-own-*</c>):
/// in the playlist, before and after it is saved, and in the player. The demo has no engine that plans, so the player's marks
/// are set by hand.</summary>
internal static class OwnTransitionChecks
{
    public static IEnumerable<(string, Func<string?>)> All(AppModel model, Shell shell, Action<double> pump, Action<Task> wait) =>
    [
        ("flow-own-row", () => Row(model, shell, pump, wait)),
        ("flow-own-fits", () => Fits(model, shell, pump)),
        ("flow-own-player", () => Player(model, shell, pump)),
        ("flow-own-round", () => Round(model, shell, pump)),
    ];

    private static string Own => L.T("Your Transition");

    /// <summary>What the lines under the songs say of the transition, in the page's order.</summary>
    private static List<string> Lines(Control page) => [.. page.GetVisualDescendants().OfType<FlowSongLine>().Select(Line)];

    private static string Line(FlowSongLine line) => string.Join("", line.GetVisualDescendants().OfType<Press>().SelectMany(p => p.GetVisualDescendants().OfType<TextBlock>()).Select(t => t.Text));

    private static Mix Songs(AppModel model)
    {
        var mix = model.Mixes.Sorted.First(m => m.Tracks.Count > 4);
        foreach (var (track, bpm, note) in new[] { (mix.Tracks[0], 124.0, 220.0), (mix.Tracks[1], 122, 330), (mix.Tracks[2], 126, 260) }) FlowLab.Sample(track, FlowShots.Song(bpm, note));
        return mix;
    }

    private static T Guarded<T>(AppModel model, Shell shell, Action<double> pump, Func<Mix, T> run)
    {
        var flow = model.Flow;
        var (version, mix) = (flow.Version, Songs(model));
        var on = flow.IsFlowOn(mix.Context);
        try
        {
            flow.Version = FlowVersion.Classic;
            flow.SetFlow(true, mix.Context);
            return run(mix);
        }
        finally
        {
            FlowMarker.Mark = null;
            shell.CloseOverlays();
            shell.NowPlaying.Show(false);
            model.Player.Pause();
            foreach (var key in flow.PairTransitions.Keys.ToList()) flow.PairTransitions.Remove(key);
            flow.Version = version;
            flow.SetFlow(on, mix.Context);
            while (shell.Stack.Pop()) pump(0.6);
            pump(0.4);
        }
    }

    private static TransitionWork Open(Track a, Track b, Action<Task> wait)
    {
        var work = new TransitionWork(a, b);
        wait(work.LoadAsync());
        return work;
    }

    private static void Settle(TransitionWork work, Action<double> pump)
    {
        for (var i = 0; i < 200 && work.IsMeasuring; i++) pump(0.02);
    }

    private static string? Row(AppModel model, Shell shell, Action<double> pump, Action<Task> wait) => Guarded(model, shell, pump, mix =>
    {
        var flow = model.Flow;
        var (a, b) = (mix.Tracks[0], mix.Tracks[1]);
        shell.NowPlaying.Show(false);
        model.Open(new MixPage(mix.Id));
        pump(1.2);
        var page = shell.Stack.Top;
        string First() { pump(0.1); return Lines(page) is [var first, ..] ? first : "nothing"; }
        var automatic = L.T("Flow (Automatic)");
        if (First() != automatic) return $"with nothing saved the row says \"{First()}\"";

        // Each kind, made in the editor and saved while the playlist is open.
        foreach (var version in Enum.GetValues<FlowVersion>())
        {
            flow.Version = version;
            var gentle = version == FlowVersion.Experimental;
            foreach (var (kind, change, wanted) in new (string, Action<TransitionWork>, Func<TransitionChoice, string?>)[]
            {
                ("a place", w => { w.Move(true, -8); Settle(w, pump); }, _ => null),
                ("a length", w => w.Take(24), _ => null),
                ("a style", w => { w.Use(FlowVersion.Classic); w.Pick(TransitionStyle.Echo); w.Take(8); }, _ => FlowText.Title(TransitionStyle.Echo)),
                ("a curve", w => { w.Use(FlowVersion.Classic); w.Customize(TransitionPart.Volume); w.MovePoint(0, 1, 0.3, 0.4); w.StopDrawing(); }, _ => null),
                ("another variant", w => { if (gentle) w.NextVariant(); }, _ => null),
            })
            {
                var work = Open(a, b, wait);
                change(work);
                if (First() != automatic) return $"{kind} ({version}), not saved yet: the row says \"{First()}\"";
                work.Save();
                var kept = flow.TransitionBetween(AppModel.FlowId(a), AppModel.FlowId(b))!;
                var parts = new List<string> { Own };
                if (kept.Mix is null && kept.Blend is { } blend) parts.Add(FlowText.Title(blend));
                if (wanted(kept) is { } name) parts.Add(name);
                var says = string.Join(" · ", parts);
                if (!kept.IsAutomaticLength) says = L.F("%@ · %lld beats", says, kept.Beats);
                // The row says as much of it as fits (flow-own-fits), and always that it is the listener's own.
                if (FlowText.Lines(kept, isOwn: true) is not [var whole, ..] all || whole != says || !all.Contains(First())) return $"{kind} ({version}) saved: the row says \"{First()}\", not \"{says}\"";
                work.Forget();
                if (First() != automatic) return $"{kind} ({version}) taken back: the row says \"{First()}\"";
            }
        }
        flow.Version = FlowVersion.Classic;

        // Made on another device.
        var id = TransitionLedger.Id(TransitionKind.Pair, FlowSettings.PairKey(AppModel.FlowId(a), AppModel.FlowId(b)));
        var at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ledger = new TransitionLedger(new());
        ledger.Apply(flow, [SharedRecords.ForTransition(id, at, new TransitionChoice { OutAt = 60_000, Version = FlowVersion.Classic })]);
        if (First() != Own) return $"from another device the row says \"{First()}\"";
        ledger.Apply(flow, [SharedRecords.TransitionRemoval(id, at + 5000)]);
        if (First() != automatic) return $"taken back on another device the row says \"{First()}\"";

        // A copy from another service stands in for the first song: it is kept under the song itself.
        flow.SetTransition(new TransitionChoice { Beats = 24, Version = FlowVersion.Classic }, AppModel.FlowId(a), AppModel.FlowId(b));
        var copy = a with { ProviderID = "copy", Provider = ProviderId.SoundCloud, Extra = new Dictionary<string, string> { ["substituteFor"] = a.Id } };
        var line = new FlowSongLine(copy, b, Look.White(1));
        if (copy.Id == a.Id || Line(line) != L.F("%@ · %lld beats", Own, 24)) return $"a stand-in's row says \"{Line(line)}\"";
        // Picked for one song alone, part by part: not made for these two, and not Flow's either.
        flow.SetTransition(null, AppModel.FlowId(a), AppModel.FlowId(b));
        flow.SetTransition(new TransitionChoice { Mix = new TransitionMix() }, AppModel.FlowId(a));
        var custom = First();
        flow.SetTransition(null, AppModel.FlowId(a));
        return custom == L.T("Custom") ? null : $"picked part by part for one song, the row says \"{custom}\"";
    });

    private static FlowMark Mark(AppModel model, bool own) => new()
    {
        TrackId = model.Player.Current!.Id, NextId = model.Following!.Track.Id, Start = 100, End = 111, NextStart = 1, NextEnd = 12, Length = 11, Recipe = FlowRecipe.Blend, IsOwn = own,
    };

    /// <summary>Whether the words of a row run into its tempo, or out of the row.</summary>
    private static string? Collision(Control page) => page.GetVisualDescendants().OfType<FlowSongLine>().Select(line =>
    {
        if (line.Children is not [var tempo, Press press]) return null;
        var words = press.GetVisualDescendants().OfType<TextBlock>().Single();
        return press.Bounds.X < tempo.Bounds.Right - 0.5 || press.Bounds.Right > line.Bounds.Width + 0.5 || !words.Text!.StartsWith(Own) && words.Text != L.T("Flow (Automatic)")
            ? $"\"{words.Text}\" from {press.Bounds.X:F0} to {press.Bounds.Right:F0}, the tempo ends at {tempo.Bounds.Right:F0} of {line.Bounds.Width:F0}" : null;
    }).FirstOrDefault(p => p is not null);

    /// <summary>Whether the first row says less than it has room for.</summary>
    private static string? Wasted(Control page, string[] lines)
    {
        var line = page.GetVisualDescendants().OfType<FlowSongLine>().First();
        var press = (Press)line.Children[1];
        var words = press.GetVisualDescendants().OfType<TextBlock>().Single();
        var at = Array.IndexOf(lines, words.Text);
        if (at == 0) return null;
        var longer = Ui.Text(lines[at - 1], Style.Caption, null, words.FontWeight);
        longer.Measure(Avalonia.Size.Infinity);
        return line.Children[0].Bounds.Right + press.Bounds.Width - words.Bounds.Width + longer.DesiredSize.Width < line.Bounds.Width - 1 ? $"\"{words.Text}\", though \"{lines[at - 1]}\" fits" : null;
    }

    /// <summary>The longest names beside a tempo, on whatever phone this runs as.</summary>
    private static string? Fits(AppModel model, Shell shell, Action<double> pump) => Guarded(model, shell, pump, mix =>
    {
        shell.NowPlaying.Show(false);
        model.Open(new MixPage(mix.Id));
        pump(1);
        foreach (var blend in Enum.GetValues<FlowBlend>())
        {
            var choice = new TransitionChoice { Version = FlowVersion.Experimental, Blend = blend, Beats = 32, OutAt = 90_000 };
            for (var i = 0; i < 3; i++) model.Flow.SetTransition(choice, AppModel.FlowId(mix.Tracks[i]), AppModel.FlowId(mix.Tracks[i + 1]));
            pump(0.1);
            var lines = FlowText.Lines(choice, isOwn: true);
            if ((Collision(shell.Stack.Top) ?? Wasted(shell.Stack.Top, lines)) is { } problem) return problem;
            // However little stands there, TalkBack says all of it.
            var said = ControlAutomationPeer.CreatePeerForElement(shell.Stack.Top.GetVisualDescendants().OfType<FlowSongLine>().First().Children[1]).GetName();
            if (said != $"{L.T("Edit Transition")}, {lines[0]}") return $"it is read as \"{said}\"";
        }
        return null;
    });

    private static string? Player(AppModel model, Shell shell, Action<double> pump) => Guarded(model, shell, pump, mix =>
    {
        var player = model.Player;
        model.Play(mix.Tracks, mix.Context, 0);
        pump(1);
        shell.NowPlaying.ShowAtOnce(PlayerMode.Queue);
        pump(0.8);
        var (a, b) = (player.Current!, model.Following!.Track);
        List<string?> Said() => [.. shell.NowPlaying.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible).Select(AutomationProperties.GetName)];
        // Flow's own first: nothing of it changes.
        FlowMarker.Mark = Mark(model, own: false);
        pump(0.6);
        var (flows, owns) = ($"{L.F("Transition at %@", "1:40")} · {L.T("Blend")} · {L.F("%lld s", 11)}", $"{L.F("Your Transition at %@", "1:40")} · {L.F("%lld s", 11)}");
        if (!Said().Contains(flows)) return $"Flow's own isn't in the queue as \"{flows}\"";
        // Saved: the same places, now the listener's.
        model.Flow.SetTransition(new TransitionChoice { OutAt = 100_000, Version = FlowVersion.Classic }, AppModel.FlowId(a), AppModel.FlowId(b));
        FlowMarker.Mark = Mark(model, own: true);
        pump(0.6);
        if (!Said().Contains(owns) || Said().Contains(flows)) return $"the listener's isn't in the queue as \"{owns}\"";
        if (Menus.Transition(a, b) is not { Symbol: FlowText.OwnSymbol } line || line.Text != Own) return "the song's menu doesn't say it";
        if (FlowSongs.Words(Mark(model, own: true)) is not [var whole, var shorter, var least, "1:40"] || whole != owns || shorter != $"1:40 · {Own} · {L.F("%lld s", 11)}" || least != $"1:40 · {Own}") return "the shorter lines are others";
        var info = SettingsSheet.ForStreamInfo();
        model.ShowSheet(info);
        pump(0.8);
        if (!info.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == Own)) return "Stream Info doesn't say it";
        shell.CloseOverlays();
        pump(0.5);
        // While both play.
        shell.NowPlaying.ShowAtOnce(PlayerMode.Artwork);
        model.Jump(player.UpNext[0].Uid);
        pump(0.8);
        FlowMarker.Mark = new() { TrackId = a.Id, NextId = b.Id, Start = 100, End = 111, NextStart = 1, NextEnd = 12, Length = 11, Recipe = FlowRecipe.Blend, IsOwn = true, Begun = true };
        player.Seek(5);
        pump(0.6);
        return Said().Contains($"{L.T("Flow")} · {Own}") ? null : $"while both play nothing says \"{L.T("Flow")} · {Own}\"";
    });

    /// <summary>With Repeat All the first song follows the last one, and theirs is named at the last one.</summary>
    private static string? Round(AppModel model, Shell shell, Action<double> pump) => Guarded(model, shell, pump, mix =>
    {
        var player = model.Player;
        var (repeat, autoplay) = (player.RepeatMode, player.Autoplay);
        try
        {
            // From an album: Repeat All changes only what comes next there, not the queue. (Only songs that play in the demo.)
            Track[] songs = [.. mix.Tracks.Where(t => t.Provider == ProviderId.YouTubeMusic).Take(3)];
            (player.Autoplay, player.RepeatMode) = (false, RepeatMode.Off);
            model.Play(songs, new PlaybackContext(PlaybackContextKind.Album, "Round", "round", ProviderId.YouTubeMusic), 0);
            pump(1);
            if (player.UpNext.Count != 2) return $"{player.UpNext.Count} songs follow";
            model.Flow.SetTransition(new TransitionChoice { OutAt = 100_000, Version = FlowVersion.Classic }, AppModel.FlowId(songs[2]), AppModel.FlowId(songs[0]));
            shell.NowPlaying.ShowAtOnce(PlayerMode.Queue);
            pump(0.8);
            foreach (var mode in new[] { RepeatMode.Off, RepeatMode.All })
            {
                player.RepeatMode = mode;
                pump(0.3);
                var row = shell.NowPlaying.GetVisualDescendants().OfType<RowPress>().Last(r => AutomationProperties.GetName(r) == songs[2].DisplayTitle);
                if (Menu(row, r => r.OnHold!(r)) != (mode == RepeatMode.All)) return $"the last row's menu is wrong with Repeat {mode}";
            }
            // (one after the other: a song that a jump skips would come after it)
            for (var i = 0; i < 2; i++)
            {
                player.Next();
                pump(1);
            }
            if (player.Current?.Id != songs[2].Id) return "the last song doesn't play";
            foreach (var mode in new[] { RepeatMode.All, RepeatMode.Off, RepeatMode.All })
            {
                player.RepeatMode = mode;
                pump(0.3);
                var symbol = shell.NowPlaying.GetVisualDescendants().OfType<Press>().Single(p => AutomationProperties.GetName(p) == L.T("Transition into the Next Song")).GetVisualDescendants().OfType<Symbol>().Single();
                if ((symbol.Icon == FlowText.OwnSymbol) != (mode == RepeatMode.All)) return $"the queue's symbol is {symbol.Icon} with Repeat {mode}";
            }
            var info = SettingsSheet.ForStreamInfo();
            model.ShowSheet(info);
            pump(0.8);
            if (!info.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == Own)) return "Stream Info doesn't say it";
            shell.CloseOverlays();
            shell.NowPlaying.ShowAtOnce(PlayerMode.Artwork);
            pump(0.8);
            var more = shell.NowPlaying.GetVisualDescendants().OfType<Press>().First(p => p.IsEffectivelyVisible && AutomationProperties.GetName(p) == L.T("More"));
            return Menu(more, m => m.OnTap!()) ? null : "the song's menu doesn't say it";

            // Whether the menu a button opens says it.
            bool Menu(Press press, Action<Press> open)
            {
                open(press);
                pump(0.6);
                var says = shell.GetVisualDescendants().OfType<GlassMenu>().Last().GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == Own);
                shell.CloseOverlays();
                pump(0.6);
                return says;
            }
        }
        finally { (player.RepeatMode, player.Autoplay) = (repeat, autoplay); }
    });

    public static void Pictures(Action<string, double, Action> take, Action<double> wait, Action<Task> finish, AppModel model, Shell shell) => Guarded(model, shell, wait, mix =>
    {
        var flow = model.Flow;
        var tracks = mix.Tracks;
        string Id(int i) => AppModel.FlowId(tracks[i]);
        take("flow-own-list-before", 1.5, () => { shell.NowPlaying.Show(false); model.Open(new MixPage(mix.Id)); wait(0.8); shell.Stack.Top.ScrollBy(330); });
        take("flow-own-list-after", 0.6, () =>
        {
            // A place moved in the editor; the others as they may be kept, the longest name among them.
            var work = Open(tracks[0], tracks[1], finish);
            work.Move(true, -8);
            Settle(work, wait);
            work.Save();
            flow.SetTransition(new TransitionChoice { Version = FlowVersion.Experimental, Blend = FlowBlend.Bass, Beats = 32, OutAt = 90_000 }, Id(1), Id(2));
            flow.SetTransition(new TransitionChoice { Style = TransitionStyle.Blend, Beats = 16, Version = FlowVersion.Classic }, Id(2), Id(3));
            flow.SetTransition(new TransitionChoice { Style = TransitionStyle.Blend, Mix = new TransitionMix(), Version = FlowVersion.Classic }, Id(3), Id(4));
        });
        // (only songs that play in the demo: no words about one that was skipped lie over it)
        model.Play([.. tracks.Where(t => t.Provider == ProviderId.YouTubeMusic)], mix.Context, 0);
        wait(6);
        var (a, b) = (model.Player.Current!, model.Following!.Track);
        flow.SetTransition(null, AppModel.FlowId(a), AppModel.FlowId(b));
        take("flow-own-queue-before", 1.2, () => { FlowMarker.Mark = Mark(model, own: false); shell.NowPlaying.ShowAtOnce(PlayerMode.Queue); });
        flow.SetTransition(new TransitionChoice { OutAt = 100_000, Version = FlowVersion.Classic }, AppModel.FlowId(a), AppModel.FlowId(b));
        take("flow-own-queue-after", 1.2, () => { FlowMarker.Mark = Mark(model, own: true); shell.NowPlaying.ShowAtOnce(PlayerMode.Queue); });
        take("flow-own-info", 1, () =>
        {
            var info = SettingsSheet.ForStreamInfo();
            model.ShowSheet(info);
            wait(0.6);
            info.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == Own).BringIntoView();
        });
        shell.CloseOverlays(); wait(0.5);
        take("flow-own-running", 1.2, () =>
        {
            shell.NowPlaying.ShowAtOnce(PlayerMode.Artwork);
            model.Jump(model.Player.UpNext[0].Uid); wait(0.8);
            FlowMarker.Mark = new() { TrackId = a.Id, NextId = b.Id, Start = 100, End = 111, NextStart = 1, NextEnd = 12, Length = 11, Recipe = FlowRecipe.Blend, IsOwn = true, Begun = true };
            model.Player.Seek(5);
        });
        return true;
    });
}
