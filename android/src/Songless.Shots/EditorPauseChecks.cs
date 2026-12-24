using OpenMusic.Core;
using OpenMusic.Core.Mock;
using OpenMusic.Core.Support;
using Songless.Mobile.App;
using Songless.Mobile.Audio;
using Songless.Mobile.PlayerViews;
using Songless.Mobile.Views;

/// <summary>The music while the transition editor is open (<see cref="EditorPause"/>): by itself on a player of its own, and
/// with the real sheet, preview and Back.</summary>
internal static class EditorPauseChecks
{
    public static IEnumerable<(string, Func<string?>)> All(AppModel model, Shell shell, Action<double> pump) =>
    [
        ("editor-pause", () => Logic(pump)),
        ("editor-pause-loading", () => Loading(pump)),
        ("editor-pause-late", () => Late(pump)),
        ("editor-pause-group", () => Group(pump)),
        ("editor-pause-sheet", () => InSheet(model, shell, pump)),
    ];

    /// <summary>A player with songs, its engine's sounds counted, and the editor's piece over it.</summary>
    private sealed class Desk
    {
        public readonly Engine Engine = new();
        public readonly PlayerController Player = new();
        public readonly EditorPause Pause;
        public readonly IReadOnlyList<Track> Songs;
        public bool There, Call;
        public int Stops;
        /// <summary>Whether the music was owed when the pause was told: headphones pulled out later count only then.</summary>
        public bool? OwedWhenTold;

        public Desk(Action<double> pump, bool plays = true)
        {
            var provider = new MockProvider(ProviderId.YouTubeMusic, engine: Engine);
            Player.Register(provider);
            Player.Autoplay = false;
            Songs = provider.SampleTracks(4);
            Pause = new EditorPause(Player) { PlaysThere = () => There, PlaysAfterCall = () => Call };
            Pause.PreviewStops += () => { Stops++; Pause.PreviewEnds(); };
            Player.Play(Songs);
            pump(0.1);
            Player.Seek(40);
            if (!plays) Player.Pause();
            Player.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Player.IsPlaying) && !Player.IsPlaying) OwedWhenTold ??= Pause.IsOwed; };
        }
    }

    private sealed class Engine : IPlaybackEngine
    {
        public TaskCompletionSource? Gate;
        public bool Fails;
        private bool _wants;
        public Action<PlaybackEvent>? OnEvent { get; set; }
        public float Volume { get; set; } = 1;
        public double CurrentTime { get; private set; }
        public double? Duration { get; private set; }

        public async Task LoadAsync(Track track, double startAt, bool autoplay, CancellationToken ct)
        {
            (_wants, CurrentTime, Duration) = (autoplay, startAt, track.Duration);
            if (Fails) throw ProviderException.Unplayable("not today");
            if (Gate is { } gate) await gate.Task.WaitAsync(ct);
            OnEvent?.Invoke(new PlaybackEvent.StateChanged(_wants ? PlaybackState.Playing : PlaybackState.Paused));
        }

        public void Play() => Set(true);
        public void Pause() => Set(false);
        private void Set(bool plays)
        {
            _wants = plays;
            if (Gate is null or { Task.IsCompleted: true }) OnEvent?.Invoke(new PlaybackEvent.StateChanged(plays ? PlaybackState.Playing : PlaybackState.Paused));
        }
        public void Stop() => OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Idle));
        public void Seek(double seconds) => OnEvent?.Invoke(new PlaybackEvent.Time(CurrentTime = seconds, Duration));
        public void PrepareNext(Track? track) { }
    }

    private static string? Logic(Action<double> pump)
    {
        // Each: what happens between opening and closing, and whether the music plays afterwards.
        foreach (var (name, played, meanwhile, after) in new (string, bool, Action<Desk>, bool)[]
        {
            ("nothing", true, _ => { }, true),
            ("nothing, paused before", false, _ => { }, false),
            ("a preview", true, d => { d.Pause.PreviewStarts(); d.Pause.PreviewEnds(); Quiet(d); d.Pause.PreviewStarts(); d.Pause.PreviewEnds(); Quiet(d); }, true),
            ("a preview, paused before", false, d => { d.Pause.PreviewStarts(); d.Pause.PreviewEnds(); Quiet(d); }, false),
            ("a second editor", true, d => { d.Pause.Open(); d.Pause.Close(); Quiet(d); }, true),
            ("Play", true, d => { d.Pause.PreviewStarts(); d.Player.Resume(); Heard(d); }, true),
            ("Play, paused before", false, d => { d.Pause.PreviewStarts(); d.Player.Resume(); Heard(d); }, true),
            ("Play, Pause", true, d => { d.Player.Resume(); d.Pause.Paused(); d.Player.Pause(); }, false),
            ("Play, another preview", true, d => { d.Player.Resume(); d.Pause.PreviewStarts(); Quiet(d); d.Pause.PreviewEnds(); Quiet(d); }, true),
            ("Pause", true, d => { d.Pause.PreviewStarts(); d.Pause.Paused(); d.Player.Pause(); if (d.Stops != 1) throw new Wrong("the preview plays on after Pause"); }, false),
            ("Pause, and a snippet's end", true, d => { d.Pause.Paused(); d.Player.Pause(); d.Player.GoOn(); Quiet(d); }, true),
            ("headphones pulled out", true, d => { d.Pause.PreviewStarts(); d.Pause.Paused(); if (d.Pause.IsOwed || d.Stops != 1) throw new Wrong("it is still owed, or the preview plays on"); }, false),
            ("a jump", true, d => d.Player.Seek(90), true),
            ("Next", true, d => { d.Player.Next(); if (!d.Player.IsPlaying) throw new Wrong("the next song doesn't play"); }, true),
            ("other songs, paused", true, d => { d.Player.Load([new QueueEntry(d.Songs[2])], 0, 5, false, RepeatMode.Off, autoplay: false); pump(0.1); }, false),
            ("a session from elsewhere", true, d => { if (d.Player.Cue(null, 2, 12, RepeatMode.Off) || d.Player.CurrentIndex != 0) throw new Wrong("it took the place of the music that comes back"); }, true),
            ("a session from elsewhere, paused before", false, d => { if (!d.Player.Cue(null, 2, 12, RepeatMode.Off)) throw new Wrong("it isn't taken over"); }, false),
            ("a session from elsewhere after Pause", true, d => { d.Pause.Paused(); d.Player.Pause(); if (!d.Player.Cue(null, 2, 12, RepeatMode.Off)) throw new Wrong("it isn't taken over"); }, false),
            ("a guest's wish after the last song", true, d =>
            {
                d.Player.ClearUpNext();
                d.Engine.OnEvent!(PlaybackEvent.Finished.Instance);
                if (d.Player.State != PlaybackState.Ended) throw new Wrong($"the player is {d.Player.State}");
                new PartyWishes(d.Player).Apply([new PartyWishItem("1", "Anna", d.Songs[2], 1, true, false)]);
                pump(0.1);
                if (d.Player.Current?.Id != d.Songs[2].Id || d.Stops != 0) throw new Wrong("the wish isn't there, or it ended the preview");
                Quiet(d);
            }, true),
            ("the queue emptied", true, d => d.Player.ClearQueue(), false),
            ("the music on another device", true, d => d.There = true, false),
            ("Play, and then on another device", true, d => { d.Player.Resume(); d.Pause.PreviewStarts(); d.There = true; }, false),
            ("a song that can't play any more", true, d => { d.Engine.Fails = true; d.Engine.OnEvent!(new PlaybackEvent.Failed("not today")); pump(0.3); if (d.Player.State != PlaybackState.Failed) throw new Wrong($"the player is {d.Player.State}"); }, false),
            ("the queue cleared after this song", true, d => d.Player.ClearUpNext(), true),
            ("the song's end", true, d => { d.Engine.OnEvent!(PlaybackEvent.Finished.Instance); pump(0.1); if (d.Player.CurrentIndex != 1) throw new Wrong("the next song isn't there"); Quiet(d); }, true),
            ("the sleep timer", true, d => { d.Player.SetSleepTimer(0.05 / 60); pump(0.3); }, false),
            ("a sleep timer switched off", true, d => { d.Player.SetSleepTimer(10); d.Player.CancelSleepTimer(); }, true),
            ("a call", true, d => { d.Pause.PreviewStarts(); d.Pause.SoundTaken(); if (d.Stops != 1) throw new Wrong("the preview plays over a call"); Quiet(d); }, true),
            ("a call that goes on", true, d => { d.Pause.SoundTaken(); d.Call = true; }, false),
            ("the end of a call from before", false, d => { d.Player.GoOn(); Quiet(d); }, true),
            ("Play, a call and its end", true, d => { d.Player.Resume(); d.Player.Pause(); d.Player.GoOn(); Heard(d); }, true),
        })
        {
            var desk = new Desk(pump, played);
            if (desk.Player.IsPlaying != played) return $"{name}: the player isn't as the check needs it";
            var at = desk.Player.CurrentTime;
            desk.Pause.Open();
            try
            {
                Quiet(desk);
                if (played && desk.OwedWhenTold != true) throw new Wrong("who hears of the pause doesn't know that the music comes back");
                meanwhile(desk);
            }
            catch (Wrong e) { return $"{name}: {e.Message}"; }
            desk.Pause.Close();
            if (desk.Player.IsPlaying != after) return $"{name}: closed, the music {(after ? "stays paused" : "plays")}";
            if (name == "nothing" && desk.Player.CurrentTime != at) return $"it goes on at {desk.Player.CurrentTime} s, not at {at}";
            // Closed, the piece has no say any more.
            desk.Player.Pause();
            desk.Player.GoOn();
            if (desk.Pause.IsOwed || (desk.Player.Current is not null && !desk.Player.IsPlaying)) return $"{name}: something is left over";
            desk.Player.Stop();
        }
        return null;

        static void Quiet(Desk desk)
        {
            if (desk.Player.IsPlaying) throw new Wrong("the music plays while the editor is open");
        }
        static void Heard(Desk desk)
        {
            if (desk.Stops == 0 || !desk.Player.IsPlaying) throw new Wrong($"Play ended {desk.Stops} previews, the music {(desk.Player.IsPlaying ? "plays" : "is paused")}");
        }
    }

    private sealed class Wrong(string what) : Exception(what);

    /// <summary>A song that still loads when the editor opens gets ready quietly; closed before that, it plays when it is
    /// ready.</summary>
    private static string? Loading(Action<double> pump)
    {
        foreach (var readyFirst in new[] { true, false })
        {
            var desk = new Desk(pump);
            var gate = desk.Engine.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            desk.Player.Next();
            pump(0.1);
            if (!desk.Player.LoadsToPlay) return "nothing loads";
            desk.Pause.Open();
            if (readyFirst)
            {
                gate.SetResult();
                pump(0.1);
                if (desk.Player.State != PlaybackState.Paused || desk.Stops != 0) return $"ready, the song is {desk.Player.State}";
            }
            desk.Pause.Close();
            if (!readyFirst)
            {
                gate.SetResult();
                pump(0.1);
            }
            if (desk.Player.State != PlaybackState.Playing || desk.Player.CurrentIndex != 1) return $"closed, the song is {desk.Player.State}";
            desk.Player.Stop();
        }

        // Opened in the very moment the song starts, before the engine was asked for it.
        var now = new Desk(pump);
        now.Player.Next();
        now.Pause.Open();
        pump(0.1);
        if (now.Player.State != PlaybackState.Paused) return $"opened as the song started, it is {now.Player.State}";
        now.Pause.Close();
        if (now.Player.State != PlaybackState.Playing || now.Player.CurrentIndex != 1) return $"opened as the song started and closed, it is {now.Player.State}";
        return null;
    }

    /// <summary>A radio or a playlist chosen before the editor opened, whose songs come while it is open: they wait for its
    /// end. One chosen meanwhile plays.</summary>
    private static string? Late(Action<double> pump)
    {
        foreach (var list in new[] { "a radio", "a playlist" })
            foreach (var (paused, chosenMeanwhile) in new[] { (false, false), (true, false), (false, true) })
            {
                var name = $"{list}{(paused ? ", paused before" : "")}{(chosenMeanwhile ? ", chosen meanwhile" : "")}";
                var desk = new Desk(pump, plays: !paused);
                var songs = desk.Songs.Reverse().ToList();
                var come = new TaskCompletionSource<Page<Track>>(TaskCreationOptions.RunContinuationsAsynchronously);
                Task? start = null;
                if (!chosenMeanwhile) Choose();
                desk.Pause.Open();
                desk.Pause.PreviewStarts();
                if (chosenMeanwhile) Choose();
                pump(0.1);
                if (desk.Stops != 0 || desk.Player.IsPlaying) return $"{name}: it plays before its songs are there";
                come.SetResult(new Page<Track>(songs));
                pump(0.2);
                if (!start!.IsCompleted) return $"{name}: it never came";
                if (desk.Player.Queue.Count != 4 || desk.Player.Current?.Id != songs[0].Id && list == "a radio") return $"{name}: its songs aren't there";
                if (desk.Player.IsPlaying != chosenMeanwhile || desk.Stops > 0 != chosenMeanwhile) return $"{name}: the music is {desk.Player.State}, {desk.Stops} previews ended";
                desk.Pause.Close();
                pump(0.1);
                if (desk.Player.State != PlaybackState.Playing) return $"{name}: closed, the music is {desk.Player.State}";
                desk.Player.Stop();

                void Choose() => start = list == "a radio" ? Radio() : PlaylistPlayback.PlayAsync(desk.Player, new PlaylistPager([], "more", 4), (_, _) => come.Task, null, shuffled: true);
                // As every start here that has to ask a service first.
                async Task Radio()
                {
                    var ticket = desk.Player.BeginStart();
                    var found = await come.Task;
                    if (desk.Player.IsLatestStart(ticket)) desk.Player.Play(found.Items, 0, false);
                }
            }
        return null;
    }

    /// <summary>In a group the editor pauses nobody; only the preview does, and gives back right after it.</summary>
    private static string? Group(Action<double> pump)
    {
        var desk = new Desk(pump);
        var gate = new Gate();
        desk.Player.StartSync(gate);
        desk.Pause.Open();
        if (gate.Pauses != 0 || !desk.Player.IsPlaying) return "opening paused everybody";
        desk.Pause.PreviewStarts();
        if (gate.Pauses != 1) return $"the preview paused {gate.Pauses} times";
        desk.Pause.PreviewEnds();
        if (gate.Plays != 1) return $"after the preview Play was sent {gate.Plays} times";
        desk.Pause.Close();
        if ((gate.Pauses, gate.Plays) != (1, 1)) return "closing did something more";
        // The listener's Pause during a preview is meant for everybody, and stays.
        desk.Engine.Play();
        desk.Pause.Open();
        desk.Pause.PreviewStarts();
        desk.Pause.Paused();
        desk.Player.Pause();
        desk.Pause.Close();
        if (desk.Stops != 1 || gate.Plays != 1) return "paused during a preview, the group's music came back";
        // Their Play ends the preview, and is sent once.
        desk.Engine.Play();
        desk.Pause.Open();
        desk.Pause.PreviewStarts();
        desk.Player.Resume();
        if (desk.Stops != 2) return "the group's music and the preview play at once";
        desk.Pause.Close();
        if (gate.Plays != 2) return $"Play during a preview was sent {gate.Plays - 1} times";
        desk.Player.EndSync(pause: true);

        // The group ends during a preview: as without one, the music comes back when the editor closes.
        desk = new Desk(pump);
        desk.Player.StartSync(new Gate());
        desk.Pause.Open();
        desk.Pause.PreviewStarts();
        desk.Player.EndSync(pause: true);
        desk.Pause.PreviewEnds();
        if (desk.Player.IsPlaying) return "the group is over, and the music plays into the editor";
        desk.Pause.Close();
        if (!desk.Player.IsPlaying) return "the group ended during a preview, and the music stays paused";

        // Joined while the editor held the music: closing it doesn't start everybody's.
        desk = new Desk(pump);
        desk.Pause.Open();
        desk.Player.StartSync(gate = new Gate());
        desk.Pause.PreviewStarts();
        desk.Engine.Play();
        if (desk.Stops == 0) return "the music of a group joined meanwhile doesn't end the preview";
        desk.Pause.Close();
        return gate.Plays == 0 ? null : "closing started the music of a group joined meanwhile";
    }

    private sealed class Gate : ISyncGate
    {
        public int Pauses, Plays;
        public bool Extends => false;
        public bool IsPrivate => false;
        public void Starts(int index, double position, bool plays, bool atEnd) { }
        public void Loaded() { }
        public void Failed(Exception? error) { }
        public void Resumes() => Plays++;
        public void Paused() => Pauses++;
        public void Seeks(double position) { }
        public void QueueEnded(bool stops) { }
        public void Stopped() { }
    }

    private sealed class Preview(bool fails) : ITransitionPreview
    {
        public double? Position { get; private set; }
        public bool IsOver { get; set; }
        public bool IsGone { get; private set; }
        public Task StartAsync(Track a, Track b, CancellationToken ct)
        {
            if (fails) throw ProviderException.NotFound();
            Position = 0;
            return Task.CompletedTask;
        }
        public void Dispose() => (IsOver, IsGone) = (true, true);
    }

    /// <summary>The real sheet: opened over playing music, a preview that ends, one that fails, one the listener's Play ends;
    /// closed by Cancel and by Back.</summary>
    private static string? InSheet(AppModel model, Shell shell, Action<double> pump)
    {
        var player = model.Player;
        // Songs with a sound of their own here: the demo's Spotify songs have no copy to preview.
        var tracks = model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.YouTubeMusic).SampleTracks(5);
        var (a, b) = (tracks[0], tracks[1]);
        Preview? preview = null;
        var fails = false;
        try
        {
            FlowLab.Sample(a, FlowShots.Song(124, 220));
            FlowLab.Sample(b, FlowShots.Song(122, 330));
            FlowLab.Pretended = () => preview = new Preview(fails);
            model.Play(tracks, new PlaybackContext(PlaybackContextKind.Playlist, "Late Night Drive"), 0);
            pump(0.5);
            if (!player.IsPlaying) return "no music to begin with";

            var editor = Open();
            if (player.IsPlaying) return "open, the music plays";
            if (!Until(() => editor.Work.Plan is not null)) return "no transition to preview";
            Play();
            if (!FlowLab.IsPreviewing || player.IsPlaying) return "the preview isn't heard alone";
            preview!.IsOver = true;
            if (!Until(() => !FlowLab.IsPreviewing)) return "the preview is over and nobody notices";
            pump(0.3);
            if (player.IsPlaying) return "after the preview the music plays";
            fails = true;
            Play();
            if (!Until(() => !FlowLab.IsPreviewing)) return "a preview that failed goes on";
            pump(0.3);
            if (player.IsPlaying) return "after a preview that failed the music plays";
            fails = false;
            Sheet.CloseFrom(editor);
            if (!Until(() => player.IsPlaying)) return "closed, the music stays paused";

            // The app's screen goes (Android ended the activity) and comes back: nothing starts to play by itself.
            editor = Open();
            var window = (Avalonia.Controls.Window)shell.Parent!;
            window.Content = null;
            pump(0.3);
            if (player.IsPlaying) return "with the screen gone the music started";
            window.Content = shell;
            pump(0.3);
            if (player.IsPlaying) return "with the screen back the music started";
            shell.Back();
            if (!Until(() => player.IsPlaying)) return "after Back the music stays paused";

            // Closed, and the screen goes while the sheet still slides away: no frame comes any more to finish that.
            editor = Open();
            pump(0.5);
            Sheet.CloseFrom(editor);
            window.Content = null;
            var back = Until(() => player.IsPlaying);
            window.Content = shell;
            pump(0.3);
            if (!back) return "closed as the screen went, the music stays paused";
            if (!shell.IsQuiet) return "closed as the screen went, the sheet is still there";

            // A snippet (Convert Playlist's) gives the music back a moment after its end: not into the editor.
            var snippet = new Songless.Mobile.Lists.PreviewPlayer();
            snippet.Toggle(b);
            pump(0.3);
            if (player.IsPlaying) return "the snippet doesn't pause the music";
            snippet.Stop();
            editor = Open();
            pump(2);
            if (player.IsPlaying) return "the music comes back from a snippet into the editor";
            Sheet.CloseFrom(editor);
            if (!Until(() => player.IsPlaying)) return "after a snippet and the editor the music stays paused";

            // The same when the page with the snippets goes (Convert Playlist, the Recap).
            snippet.HoldsMain = true;
            snippet.Toggle(b);
            pump(0.3);
            editor = Open();
            snippet.Close();
            pump(0.3);
            if (player.IsPlaying) return "closed snippets give the music back into the editor";
            Sheet.CloseFrom(editor);
            if (!Until(() => player.IsPlaying)) return "after closed snippets and the editor the music stays paused";

            // Liked Songs, asked for just before: their songs come into the open editor.
            var liked = model.PlayLikedAsync(false);
            editor = Open();
            if (!Until(() => liked.IsCompleted)) return "the liked songs never came";
            pump(0.3);
            if (player.CurrentEntry?.Context?.Kind != PlaybackContextKind.LikedSongs) return "the liked songs aren't in the queue";
            if (player.IsPlaying) return "the liked songs play into the editor";
            Sheet.CloseFrom(editor);
            if (!Until(() => player.IsPlaying)) return "after the editor the liked songs stay paused";

            editor = Open();
            if (!Until(() => editor.Work.Plan is not null)) return "opened again there is no transition";
            Play();
            var heard = preview;
            player.TogglePlayPause();
            pump(0.1);
            if (!heard!.IsGone || FlowLab.IsPreviewing || !player.IsPlaying) return "the listener's Play doesn't end the preview";
            Play();
            if (player.IsPlaying) return "another preview plays over the music";
            model.Pause();
            if (FlowLab.IsPreviewing) return "Pause leaves the preview";
            shell.CloseOverlays();
            if (!Until(() => shell.IsQuiet)) return "the editor doesn't close";
            pump(0.3);
            return player.IsPlaying ? "paused by the listener, it plays after closing" : null;

            TransitionEditor Open()
            {
                var opened = new TransitionEditor(a, b);
                model.ShowSheet(opened);
                return opened;
            }
            void Play() => editor.Preview();
            // A busy PC takes its time.
            bool Until(Func<bool> done)
            {
                for (var i = 0; i < 100 && !done(); i++) pump(0.05);
                return done();
            }
        }
        finally
        {
            FlowLab.Pretended = null;
            shell.CloseOverlays();
            pump(0.4);
            player.Pause();
        }
    }
}
