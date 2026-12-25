using OpenMusic.Core;
using Songless.Mobile.Audio;

namespace Songless.Mobile.App;

/// <summary>The equalizer, the transitions, and each song's own tempo, start and end (AppModel+Player.swift).</summary>
public sealed partial class AppModel
{
    private SongRecordStore<SongTempo>? _tempos;
    private SongRecordStore<SongTrim>? _trims;

    public IMixingEngine? Mixer => Engine as IMixingEngine;

    /// <summary>The music while the transition editor is open.</summary>
    internal PlayerViews.EditorPause EditorPause
    {
        get
        {
            if (field is not null) return field;
            field = new(Player) { PlaysThere = () => Hub.PlaysThere, PlaysAfterCall = () => Platform.Current.PlayAfterCall() };
            field.PreviewStops += PlayerViews.FlowLab.Stop;
            return field;
        }
    }

    /// <summary>The listener's Pause from outside the app's own buttons (a headset, the lock screen, a link, another device):
    /// it counts too while the transition editor has paused the music already.</summary>
    public void Pause()
    {
        EditorPause.Paused();
        Player.Pause();
    }
    public FlowSettings Flow => Settings.Flow;
    /// <summary>The beats measured for Flow; null where nothing can be decoded.</summary>
    public FlowAnalyzer? Beats { get; internal set; }
    /// <summary>What they are measured with.</summary>
    internal SongDecoder? Decoder { get; set; }
    /// <summary>A transition, Flow or a song's measurement changed.</summary>
    public event Action? FlowChanged;
    /// <summary>Karaoke in the lyrics. Without it nothing of the voice is taken out, and it starts again from nothing.</summary>
    public bool Karaoke
    {
        get => Settings.Karaoke;
        set
        {
            Settings.Karaoke = value;
            if (!value) ReduceVocals = 0;
        }
    }

    /// <summary>Remember per Output Device (Settings › Equalizer).</summary>
    public OutputMemory? Outputs { get; private set; }

    /// <summary>How much of the voice is taken out, 0…1, until the app closes.</summary>
    public double ReduceVocals { get => _vocals; set { _vocals = Math.Clamp(value, 0, 1); ApplySound(); } }
    private double _vocals;

    private void StartSound(string data, IStreamResolver streams)
    {
        string? File(string name) => IsDemo ? null : Path.Combine(data, name);
        Settings.Flow = (Settings.Flow ?? new FlowSettings()).Normalize();
        Settings.Equalizer = (Settings.Equalizer ?? new EqualizerSettings()).Normalize();
        Settings.Flow.Changed = () =>
        {
            Settings.Save();
            Mixer?.FlowChanged();
            Player.TransitionsChanged();
            FlowChanged?.Invoke();
        };
        if (Platform.Current.MakeDecoder(streams) is { } decoder)
        {
            Decoder = decoder;
            Beats = new FlowAnalyzer(File("flow-beats.json"), decoder, Log.Info);
            Beats.Measured += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                // In a pause the engine plans only when told to.
                Mixer?.FlowChanged();
                FlowChanged?.Invoke();
            });
            // The beat at a chosen place is known, or can't be had: planned with it, in a pause too.
            Beats.StretchDone += _ => Avalonia.Threading.Dispatcher.UIThread.Post(() => Mixer?.FlowChanged());
            // Shuffle lets tempos follow each other where they are known (never measured for it).
            var beats = Beats;
            Player.ShuffleTempo = track => PlayerViews.FlowLab.Info(track)?.Tempo?.Start;
            if (Mixer is { } mixer) (mixer.Beats, mixer.Silence) = (Beats, new SilenceMeter(File("silence.json"), decoder) { KeyOf = beats.Key });
        }
        if (Mixer is { } engine)
        {
            engine.Transition = (a, b) => Flow.ResolvedTransition(a, b, Player.CurrentContext);
            engine.Taste = Flow.TasteFor;
            // Pairs are kept under the songs as listed: a stand-in asks with its original's id.
            engine.FlowWanted = () => Flow.FlowWanted(Player.Current is { } playing ? FlowId(playing) : null, Player.CurrentContext);
            // A long set is gone into at a chosen place, whatever spot it was left at.
            Player.EntersAtPlace = (a, b) => engine.FlowWanted?.Invoke() == true && Flow.ResolvedTransition(FlowId(a), FlowId(b), Player.CurrentContext)?.InAt is not null;
            engine.HasOwnTransition = Flow.HasOwnTransition;
            engine.IsPairTransition = Flow.IsPairTransition;
            engine.MovesAreShared = () => Hub?.SharesLibrary == true;
            engine.Sung = track => SungLine.Of(Lyrics.Cached(track), Lyrics.Offset(track));
            engine.FlowOnForContext = () => Flow.IsFlowOn(Player.CurrentContext);
            engine.AlbumInOrder = () => Player.PlaysAlbumInOrder;
        }
        if (!IsDemo)
        {
            _tempos = SongRecordStore.Tempos(File("speed.json")!);
            _trims = SongRecordStore.Trims(File("trim.json")!);
            Player.SetSongRecords(_tempos.Load(), _trims.Load());
            Player.OnTemposChanged = _tempos.Save;
            Player.OnTrimsChanged = _trims.Save;
        }
        Outputs = new OutputMemory(() => Settings.RememberPerOutput, () => Settings.OutputSounds, () => Settings.Equalizer, null, null, () =>
        {
            Settings.Save();
            ApplySound();
        });
        // Once more a little later: Android may switch over to new headphones a moment after they connect.
        Platform.Current.OutputsChanged += () =>
        {
            FollowOutput();
            Avalonia.Threading.DispatcherTimer.RunOnce(FollowOutput, TimeSpan.FromSeconds(2));
        };
        FollowOutput();
        ApplySound();
    }

    /// <summary>Headphones or a car came or went: the equalizer they were last used with comes back.</summary>
    private void FollowOutput()
    {
        if (Platform.Current.CurrentOutput is { } output) Outputs?.Switched(output);
    }

    /// <summary>The id a song's transitions are kept under: the song as listed.</summary>
    public static string FlowId(Track track) => track.Extra.GetValueOrDefault("substituteFor") ?? track.Id;

    /// <summary>The settings of the sound, as they are now, to the player.</summary>
    public void ApplySound()
    {
        var s = Settings;
        Outputs?.Changed();
        Player.CrossfadeDuration = s.Crossfade;
        Player.SoftNext = s.SoftNext;
        if (Mixer is { } engine) engine.Style = new CrossfadeStyle(CrossfadeCurves.Parse(s.CrossfadeCurve), s.GaplessAlbums, s.FadeOnPause, s.SkipSilence);
        SharedSound.Equalizer = s.Equalizer.Pack();
        SharedSound.ReduceVocals = Karaoke ? (float)_vocals : 0;
    }

    private void FlushSound()
    {
        _tempos?.Flush();
        _trims?.Flush();
    }

    // MARK: Transitions as one choice

    public TransitionMode TransitionMode
    {
        get => TransitionModes.Of(Flow.Flow, Settings.Crossfade);
        set
        {
            if (Settings.Crossfade >= 1) Settings.CrossfadeLast = Settings.Crossfade;
            var (flow, seconds) = value.Settings(Settings.Crossfade, Settings.CrossfadeLast);
            Settings.Crossfade = seconds;
            Flow.Flow = flow;
            Flow.Changed?.Invoke();
            ApplySound();
        }
    }

    // MARK: Start and end

    /// <summary>Start Here and End Here in the song's menu, with Undo.</summary>
    public void TrimHere(Track track, bool start)
    {
        // The song may have changed while the menu was open.
        if (Player.Current is not { } now || FlowId(now) != FlowId(track)) return;
        var before = Player.TrimOf(track);
        if ((start ? Player.StartHere() : Player.EndHere()) is not { } seconds) return;
        Show(L.F(start ? "From now on this song starts at %@." : "From now on this song ends at %@.", Ui.Clock(seconds)), "arrow.left.and.right", () => Player.SetTrim(track, before));
    }

    public void RemoveTrim(Track track)
    {
        var before = Player.TrimOf(track);
        if (Player.SetTrim(track, SongTrim.None)) Show(L.T("The song plays from start to end again."), "arrow.uturn.backward", () => Player.SetTrim(track, before));
    }
}
