using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using OpenMusic.Core;
using Songless.Mobile.App;
using Songless.Mobile.Pages;
using Songless.Mobile.PlayerViews;

/// <summary>A playlist with Flow, and the transition editor over two made-up songs.</summary>
internal static class FlowShots
{
    /// <summary>A minute and a half of drums, bass and a chord, quieter towards both ends.</summary>
    internal static float[] Song(double bpm, double note)
    {
        const double length = 90;
        var rate = FlowAnalyzer.Rate;
        var sound = new float[(int)(length * rate)];
        var noise = new Random(7);
        for (var i = 0; i < sound.Length; i++)
        {
            var t = i / rate;
            var beat = t * bpm / 60;
            var since = (beat - Math.Floor(beat)) * 60 / bpm;
            var level = Math.Clamp(Math.Min(t / 12, (length - t) / 14), 0.25, 1);
            var kick = Math.Sin(2 * Math.PI * 55 * since) * Math.Exp(-since * 16) * ((int)beat % 4 == 0 ? 1 : 0.8);
            var off = (beat + 0.5 - Math.Floor(beat + 0.5)) * 60 / bpm;
            var hat = (noise.NextDouble() * 2 - 1) * Math.Exp(-off * 60) * 0.3;
            var chord = Math.Sin(2 * Math.PI * note * t) * 0.12 + Math.Sin(2 * Math.PI * note * 1.5 * t) * 0.1 * (1 + Math.Sin(t * 0.7)) / 2;
            sound[i] = (float)(level * (kick * 0.6 + hat + chord));
        }
        return sound;
    }

    public static void Run(Action<string, double, Action> take, Action<double> wait, AppModel model, Shell shell, Window window, IReadOnlySet<string> only)
    {
        if (only.Count > 0 && !only.Any(n => n.StartsWith("flow"))) return;
        var mix = model.Mixes.Sorted.First(m => m.Tracks.Count > 4);
        var tempos = new[] { 124.0, 122, 128, 0, 96 };
        for (var i = 0; i < 5; i++) if (tempos[i] > 0) FlowLab.Sample(mix.Tracks[i], Song(tempos[i], 220 + 40 * i));
        take("flow-off", 1.5, () => { shell.NowPlaying.Show(false); model.Open(new MixPage(mix.Id)); });
        take("flow-list", 1.5, () => { model.Flow.SetFlow(true, mix.Context); wait(0.3); shell.Stack.Top.ScrollBy(330); });
        TransitionEditor? editor = null;
        take("flow-editor", 1.5, () => model.ShowSheet(editor = new TransitionEditor(mix.Tracks[0], mix.Tracks[1])));
        editor ??= new TransitionEditor(mix.Tracks[0], mix.Tracks[1]);
        take("flow-editor-cards", 1, () => editor.Show(TransitionPart.Volume, 900));
        take("flow-editor-timing", 1, () => editor.Show(TransitionPart.Timing, 900));
        take("flow-editor-eq", 1, () => { editor.Show(TransitionPart.EQ); editor.Work.Pick(TransitionStyle.Blend); editor.Work.Customize(TransitionPart.EQ); });
        take("flow-editor-eq-card", 1, () => editor.Show(TransitionPart.EQ, 900));
        take("flow-editor-drag", 0.6, () =>
        {
            editor.Work.StopDrawing();
            editor.Show(TransitionPart.Effect);
            editor.Work.Pick(TransitionStyle.Echo);
            wait(0.3);
            window.MouseDown(new Point(200, 250), MouseButton.Left);
            for (var i = 1; i < 9; i++) window.MouseMove(new Point(200 + i * 8, 250), RawInputModifiers.LeftMouseButton);
        });
        window.MouseUp(new Point(272, 250), MouseButton.Left);
        take("flow-editor-dragged", 0.6, () => { });
        take("flow-editor-far", 1.5, () => { shell.CloseOverlays(); wait(0.4); model.ShowSheet(new TransitionEditor(mix.Tracks[2], mix.Tracks[4])); });
        take("flow-editor-none", 1.5, () => { shell.CloseOverlays(); wait(0.4); model.ShowSheet(new TransitionEditor(mix.Tracks[2], mix.Tracks[3])); });
        shell.CloseOverlays(); wait(0.5);
        var beat = Songless.Mobile.Lists.SongFacts.Beat;
        Songless.Mobile.Lists.SongFacts.Beat = id => mix.Tracks.FirstOrDefault(t => t.Id == id) is { } track ? FlowLab.Info(track) : null;
        take("flow-order", 1.5, () => model.ShowSheet(new Songless.Mobile.Lists.FlowOrderSheet(mix.Title, mix.Tracks, mix.Id)));
        Songless.Mobile.Lists.SongFacts.Beat = beat;
        shell.CloseOverlays(); wait(0.5);
        model.Flow.SetFlow(false, mix.Context);
        shell.Stack.Pop(); wait(0.8);
        shell.NowPlaying.ShowAtOnce(PlayerMode.Artwork); wait(0.5);
    }
}
