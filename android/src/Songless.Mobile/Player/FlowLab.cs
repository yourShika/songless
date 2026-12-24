using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OpenMusic.Core;
using Songless.Mobile.Audio;

namespace Songless.Mobile.PlayerViews;

/// <summary>Measures songs for the Flow lines of a playlist and the transition editor, and plays the editor's preview
/// (FlowEditor.swift's FlowLab). Two songs at a time, and only those on screen.</summary>
public static class FlowLab
{
    private static readonly TimeSpan AskAgain = TimeSpan.FromMinutes(2);

    /// <summary>Measured for a song as listed. Only what the player's own list of measurements doesn't find by itself: the
    /// screenshots' songs, and the copy (its id) found for a song that another service plays.</summary>
    private static readonly Dictionary<string, FlowInfo> Sampled = [];
    private static readonly Dictionary<string, string> Copies = [];
    private static readonly Dictionary<string, DateTime> NotLoaded = [];
    private static readonly HashSet<string> Measuring = [];
    private static readonly List<Track> Waiting = [];
    private static int _running;

    private static AppModel Model => AppModel.Current;

    /// <summary>A song's beat is known now, or is being measured.</summary>
    public static event Action<string>? Changed;

    public static FlowInfo? Info(Track track)
    {
        if (Sampled.TryGetValue(track.Id, out var sample)) return sample;
        if (Model.Beats is not { } beats) return null;
        var played = Model.AsPlayed(track);
        // Still as listed: the copy found before, where it is a copy that plays.
        if (played.Id == track.Id && Model.PlaysACopy(track) && Copies.TryGetValue(track.Id, out var copy) && beats.Shown(copy) is { } known) return known;
        return beats.Shown(played);
    }

    /// <summary>The id of the audio that plays for a song as listed, as far as it is known (after <see cref="MeasureAsync"/> for
    /// a transition).</summary>
    internal static string AudioOf(Track track)
    {
        var played = Model.AsPlayed(track);
        if (played.Id == track.Id && Model.PlaysACopy(track) && Copies.TryGetValue(track.Id, out var copy)) return copy;
        return Model.Beats?.Key(played) ?? played.Id;
    }

    public static bool IsMeasuring(Track track) => Measuring.Contains(track.Id);

    /// <summary>The song's tempo: the beat at its end, else at its start (only beats Flow trusts).</summary>
    public static double? Bpm(Track track) => Info(track) is not { } info ? null
        : info.Tail is { IsTrusted: true } tail ? tail.Bpm : info.Intro is { IsTrusted: true } intro ? intro.Bpm : null;

    public static void Request(Track track)
    {
        if (Model.Beats is null || Info(track) is not null || Measuring.Contains(track.Id) || Waiting.Any(t => t.Id == track.Id)) return;
        if (NotLoaded.TryGetValue(track.Id, out var at) && DateTime.UtcNow - at < AskAgain) return;
        Waiting.Add(track);
        Pump();
    }

    /// <summary>The row went off screen before its turn: scrolling through a long playlist asks nothing for the songs
    /// passed by.</summary>
    public static void Cancel(Track track) => Waiting.RemoveAll(t => t.Id == track.Id);

    private static void Pump()
    {
        while (_running < 2 && Waiting.Count > 0 && !YouTubeBotCheck.IsPaused)
        {
            var track = Waiting[0];
            Waiting.RemoveAt(0);
            // A tempo in a list is no reason to ask YouTube for a whole page of songs: a few at a time, the others when the
            // list is looked at again (YouTubeRequests). Songs kept on the phone are measured from their file.
            if (track.Provider != ProviderId.SoundCloud && !Model.Downloads.IsDownloaded(track) && !Model.Played.Has(track) && !YouTubeRequests.TryExtra(YouTubeExtra.ListBeats)) continue;
            One(track);
        }
    }

    private static async void One(Track track)
    {
        _running++;
        Measuring.Add(track.Id);
        Changed?.Invoke(track.Id);
        var info = await MeasureAsync(track);
        Measuring.Remove(track.Id);
        if (info is null && !Model.IsOffline && !YouTubeBotCheck.IsPaused) NotLoaded[track.Id] = DateTime.UtcNow;
        _running--;
        Changed?.Invoke(track.Id);
        Pump();
    }

    /// <param name="detailed">For a transition (<see cref="FlowAnalyzer.InfoAsync"/>); a tempo in a list needs less.</param>
    public static async Task<FlowInfo?> MeasureAsync(Track track, bool detailed = false)
    {
        if (Sampled.TryGetValue(track.Id, out var sample)) return sample;
        if (Model.Beats is not { } beats) return null;
        if (await PlayableAsync(track, asPlayed: detailed) is { } playable) return await beats.InfoAsync(playable, detailed);
        // The copy couldn't be asked for: a transition isn't laid out with the song's own audio, which won't play.
        return detailed && Model.PlaysACopy(track) ? null : beats.Cached(track);
    }

    private static readonly Dictionary<string, FlowWaveforms> Samples = [];

    /// <summary>For the screenshots, which have no sound to measure.</summary>
    internal static void Sample(Track track, float[] sound)
    {
        Sampled[track.Id] = FlowAnalyzer.MeasureWhole(sound);
        if (FlowWaveforms.From(new FlowAudio.Whole(sound)) is { } waves) Samples[track.Id] = waves;
    }

    public static async Task<FlowWaveforms?> WaveformsAsync(Track track) => Samples.TryGetValue(track.Id, out var sample) ? sample :
        Model.Beats is { } beats && await PlayableAsync(track, asPlayed: true) is { } playable ? await beats.WaveformsAsync(playable) : null;

    /// <summary>The song whose audio plays for this one: a Spotify song's is its copy on YouTube Music.</summary>
    /// <param name="asPlayed">For a transition: exactly the copy the player will play, also where another service plays the song.
    /// A row's tempo is no reason to look for that one.</param>
    private static async Task<Track?> PlayableAsync(Track track, bool asPlayed)
    {
        if (!asPlayed && Model.AsPlayed(track) is { Provider: not ProviderId.Spotify } known) return known;
        try
        {
            Track? found;
            using (YouTubeBotCheck.Background()) found = await (asPlayed ? Model.AsPlayedAsync(track) : Model.StandInForAsync(track));
            if (found is not null && found.Id != track.Id) Copies[track.Id] = found.Id;
            return found;
        }
        catch (Exception e)
        {
            Log.Info($"flow: no audio to measure ({e.GetType().Name})");
            return null;
        }
    }

    // MARK: Preview

    private static ITransitionPreview? _preview;
    private static int _previews;

    public static bool IsPreviewing { get; private set; }
    /// <summary>Its songs are being fetched, nothing is heard yet.</summary>
    public static bool IsStarting => IsPreviewing && Position is null;
    public static double? Position => _preview?.Position;
    public static bool CanPreview => Model.Mixer is not null || Pretends || Pretended is not null;
    /// <summary>For the screenshots, which have no player to preview with.</summary>
    internal static bool Pretends { get; set; }
    /// <summary>For the checks: what plays instead of the player's own preview.</summary>
    internal static Func<ITransitionPreview>? Pretended { get; set; }

    /// <summary>Plays the transition as laid out; the music is quiet meanwhile (<see cref="EditorPause"/>).</summary>
    /// <returns>False when the songs couldn't be loaded.</returns>
    public static async Task<bool> PreviewAsync(FlowPlan plan, Track a, Track b, double around)
    {
        if (Model.Mixer is null && Pretended is null) return false;
        var mine = ++_previews;
        _preview?.Dispose();
        _preview = null;
        IsPreviewing = true;
        Model.EditorPause.PreviewStarts();
        try
        {
            if (await PlayableAsync(a, asPlayed: true) is not { } from || await PlayableAsync(b, asPlayed: true) is not { } to) throw ProviderException.NotFound();
            if (mine != _previews) return true;
            var preview = _preview = Pretended?.Invoke() ?? Model.Mixer!.MakePreview(plan, around);
            await preview.StartAsync(from, to, CancellationToken.None);
            return true;
        }
        catch (Exception) when (mine != _previews)
        {
            return true;
        }
        catch (Exception e)
        {
            Log.Info($"flow: no preview ({e.GetType().Name})");
            Stop();
            return false;
        }
    }

    /// <summary>Told by the editor's clock: over when the preview is.</summary>
    public static bool IsOver => _preview?.IsOver == true;

    public static void Stop()
    {
        if (!IsPreviewing) return;
        _previews++;
        _preview?.Dispose();
        (_preview, IsPreviewing) = (null, false);
        Model.EditorPause.PreviewEnds();
    }

    /// <summary>The editor is gone: the two songs are let go too.</summary>
    public static void Close()
    {
        Stop();
        Model.Mixer?.ClosePreviews();
    }
}

/// <summary>Flow for one playlist, beside its other small buttons.</summary>
internal sealed class FlowPlaylistToggle : Press
{
    public FlowPlaylistToggle(PlaybackContext context, IBrush accent)
    {
        var model = AppModel.Current;
        (Shrink, Dim, Height) = (1, 0.6, 44);
        void Now()
        {
            var on = model.Flow.IsFlowOn(context);
            IBrush ink = on ? accent : Look.Secondary;
            Child = Ui.Row(6, Ui.Icon("wand.and.stars", 16, ink), Ui.Text(L.T(on ? "Flow On" : "Flow"), Style.Subheadline, ink, FontWeight.SemiBold)).Center();
            this.Named(L.T(on ? "Flow On" : "Flow"));
        }
        OnTap = () => { Haptics.Selection(); model.Flow.SetFlow(!model.Flow.IsFlowOn(context), context); };
        this.While(() => { model.FlowChanged += Now; Now(); }, () => model.FlowChanged -= Now);
        Now();
    }
}

/// <summary>Under a song in a Flow playlist: its tempo, and the transition into the next one with a button to edit it.</summary>
internal sealed class FlowSongLine : Panel
{
    public const double Tall = 30;

    private readonly Track _track;
    private readonly Track? _next;
    private readonly IBrush _accent;

    public FlowSongLine(Track track, Track? next, IBrush accent)
    {
        (_track, _next, _accent, Height) = (track, next, accent, Tall);
        Margin = new Thickness(Ui.Gutter + 58, -6, Ui.Gutter, 0);
        var model = AppModel.Current;
        this.While(() =>
        {
            FlowLab.Changed += Measured;
            model.FlowChanged += Write;
            FlowLab.Request(track);
            Write();
        }, () =>
        {
            FlowLab.Changed -= Measured;
            model.FlowChanged -= Write;
            FlowLab.Cancel(track);
        });
        Write();
    }

    /// <summary>A song's row with its line under it.</summary>
    public static Control Under(Control row, Track track, Track? next, IBrush accent) => Ui.Column(0, row, new FlowSongLine(track, next, accent));

    private void Measured(string id) { if (id == _track.Id) Write(); }

    private string? _written;

    private void Write()
    {
        var flow = AppModel.Current.Flow;
        var bpm = FlowLab.Bpm(_track);
        var busy = bpm is null && FlowLab.IsMeasuring(_track);
        // Measured, and there is none. A song that couldn't be loaded or measured keeps the dash.
        var tempo = bpm is { } beats ? L.F("%lld BPM", (int)Math.Round(beats)) : FlowLab.Info(_track) is not null ? L.T("No steady beat") : L.T("– BPM");
        string? line = null, symbol = null;
        if (_next is not null)
        {
            var (a, b) = (AppModel.FlowId(_track), AppModel.FlowId(_next));
            var own = flow.TransitionBetween(a, b);
            var choice = own ?? flow.TransitionAfter(a) ?? FlowText.Default(flow);
            (line, symbol) = (FlowText.Line(choice), own is null ? FlowText.Symbol(choice.Style) : "slider.horizontal.3");
        }
        // The measurements of a whole page come one by one: only what changed is drawn again.
        var written = $"{tempo}|{busy}|{line}|{symbol}";
        if (written == _written) return;
        _written = written;
        Children.Clear();
        Children.Add(Ui.Row(4, Ui.Icon("metronome", 14, Look.Secondary), busy ? new Spinner().Frame(14, 14) : Ui.Text(tempo, Style.Caption, Look.Secondary, FontWeight.Medium)).Leading());
        if (_next is not { } next || line is null) return;
        Children.Add(new Press
        {
            Shrink = 1, Dim = 0.6, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Padding = new Thickness(12, 0, 0, 0),
            Child = Ui.Row(4, Ui.Icon(symbol!, 14, _accent), Ui.Text(line, Style.Caption, _accent, FontWeight.Medium), Ui.Icon("chevron.right", 11, _accent)),
            OnTap = () => AppModel.Current.ShowSheet(new TransitionEditor(_track, next)),
        }.Named(L.T("Edit Transition")));
    }
}
