using OpenMusic.Core;
using Songless.Mobile.App;
using Songless.Mobile.Audio;
using Songless.Mobile.Pages;
using Songless.Mobile.PlayerViews;

/// <summary>How both Flows show a transition: the progress bar before, just before and while it runs, the queue, the
/// settings and the editor. The demo has no engine that plans, so the marks are set by hand.</summary>
internal static class FlowLookShots
{
    public static void Run(Action<string, double, Action> take, Action<double> wait, AppModel model, Shell shell, IReadOnlyList<Track> songs)
    {
        // Two songs with covers of their own, so that both colours show.
        var a = songs[0];
        var b = songs.First(t => t.Provider == a.Provider && t.Artwork != a.Artwork);
        IReadOnlyList<Track> list = [a, b, .. songs.Where(t => t.Id != a.Id && t.Id != b.Id)];
        var player = model.Player;
        FlowLab.Pretends = true;
        foreach (var (track, bpm, note) in new[] { (a, 124.0, 220.0), (b, 122.0, 330.0) }) FlowLab.Sample(track, FlowShots.Song(bpm, note));
        model.Play(list, new PlaybackContext(PlaybackContextKind.Playlist, "Late Night Drive"), 0);
        wait(1.2);
        var length = player.Duration ?? a.Duration ?? 200;
        var mark = new FlowMark { TrackId = a.Id, NextId = b.Id, Start = length - 26, End = length - 9, NextStart = 1, NextEnd = 18, Length = 17, Blend = FlowBlend.Harmonic };
        var classic = mark with { Blend = null, Recipe = FlowRecipe.Quick, Start = length - 13, Length = 4, NextEnd = 5 };

        void Bar(string name, FlowMark? shown, double at) => take(name, 1.2, () =>
        {
            FlowMarker.Mark = shown;
            shell.NowPlaying.ShowAtOnce(PlayerMode.Artwork);
            player.Seek(at);
        });
        Bar("fx-bar-waiting", mark, length * 0.4);
        Bar("fx-bar-near", mark, mark.Start - 12.5);
        Bar("fx-bar-inside", mark, mark.Start + 9);
        Bar("fx-bar-classic", classic, length * 0.55);
        take("fx-bar-white", 1.2, () => { model.Settings.SongColoredProgress = false; FlowMarker.Mark = mark; player.Seek(length * 0.4); });
        model.Settings.SongColoredProgress = true;
        take("fx-bar-tempo", 1.2, () => { player.SetTempo(new SongTempo(1.1, true)); FlowMarker.Mark = null; });
        take("fx-bar-tempo-near", 1.2, () => { FlowMarker.Mark = mark; player.Seek(mark.Start - 9); });
        player.ResetTempo();
        FlowMarker.Mark = mark;
        take("fx-queue", 1.4, () => { player.Seek(length * 0.4); shell.NowPlaying.ShowAtOnce(PlayerMode.Queue); });
        take("fx-queue-classic", 1, () => { FlowMarker.Mark = classic; shell.NowPlaying.ShowAtOnce(PlayerMode.Queue); });
        take("fx-bar-running", 1.2, () =>
        {
            shell.NowPlaying.ShowAtOnce(PlayerMode.Artwork);
            model.Jump(player.UpNext[0].Uid); wait(0.8);
            FlowMarker.Mark = mark with { Begun = true };
            player.Seek(7);
        });
        take("fx-bar-over", 1.2, () => player.Seek(24));
        FlowMarker.Mark = null;
        shell.NowPlaying.Show(false); wait(0.6);

        var flow = model.Flow;
        model.TransitionMode = TransitionMode.Flow;
        foreach (var version in Enum.GetValues<FlowVersion>())
        {
            var name = version.ToString().ToLowerInvariant();
            flow.Version = version;
            take("fx-settings-overview-" + name, 1.2, () => model.ShowSheet(new SettingsSheet()));
            shell.CloseOverlays(); wait(0.5);
            var page = new SettingsSheet().ToTransitions().WithAdvancedFlow();
            take("fx-settings-" + name, 1.2, () => model.ShowSheet(page));
            take($"fx-settings-{name}-more", 0.8, () => page.ScrollTo(620));
            take($"fx-settings-{name}-end", 0.8, () => page.ScrollTo(5000));
            shell.CloseOverlays(); wait(0.5);
            var editor = new TransitionEditor(a, b);
            take("fx-editor-" + name, 1.8, () => model.ShowSheet(editor));
            take($"fx-editor-{name}-more", 0.8, () => editor.ScrollTo(420));
            if (version == FlowVersion.Experimental)
            {
                take("fx-editor-variant", 0.8, editor.Work.NextVariant);
                take("fx-editor-why", 0.8, () => { editor.ShowWhy(); wait(0.3); editor.ScrollTo(5000); });
            }
            shell.CloseOverlays(); wait(0.5);
        }
        flow.Version = FlowVersion.Classic;
        shell.NowPlaying.ShowAtOnce(PlayerMode.Artwork); wait(0.5);
    }
}
