using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using OpenMusic.Core;

namespace Songless.Mobile.Lists;

/// <summary>Plays 15 seconds of a song, from about 30 % in, so a match can be checked by ear (PreviewPlayer.swift). A
/// player of its own, fed by the same lookups: the queue doesn't notice. The music is paused meanwhile and goes on after
/// the last preview, if it was playing.</summary>
public sealed class PreviewPlayer
{
    public const double Length = 15;

    private static AppModel Model => AppModel.Current;
    private readonly HashSet<string> _failed = new(StringComparer.Ordinal);
    private CancellationTokenSource? _run;
    private bool _pausedMain, _watching, _mainPlays;
    /// <summary>Counts up when a planned resume no longer counts.</summary>
    private int _resume;

    /// <summary>The song previewing now, or loading.</summary>
    public string? Active { get; private set; }
    /// <summary>When its sound began; null while it loads.</summary>
    public DateTime? Started { get; private set; }
    public bool HasFailed(Track track) => _failed.Contains(track.Id);

    public event Action? Changed;

    public static string Label(Track track) => L.T(track.Provider == ProviderId.Spotify ? "Preview from YouTube Music" : "Preview");

    public void Toggle(Track track)
    {
        if (Active == track.Id) Stop();
        else Play(track);
    }

    public void Stop() => _run?.Cancel();

    /// <summary>The music comes back only with <see cref="Close"/>, not after each snippet (the Recap plays one after
    /// another).</summary>
    public bool HoldsMain { get; set; }

    /// <summary>Plays <paramref name="track"/>'s snippet unless it plays already.</summary>
    public void Start(Track track)
    {
        if (Active != track.Id) Play(track);
    }

    /// <summary>Stops, and gives the music back now if a snippet paused it.</summary>
    public void Close()
    {
        Stop();
        _resume++;
        if (!_pausedMain) return;
        _pausedMain = false;
        Watch(false);
        if (!Model.Player.IsPlaying) Model.Player.Resume();
    }

    private async void Play(Track track)
    {
        _run?.Cancel();
        using var run = new CancellationTokenSource();
        _run = run;
        (Active, Started) = (track.Id, null);
        _failed.Remove(track.Id);
        if (Model.Player.IsPlaying)
        {
            Model.Player.Pause();
            _pausedMain = true;
        }
        _resume++;
        Watch(true);
        Changed?.Invoke();
        var engine = Model.PreviewEngine;
        try
        {
            var play = await Model.PreviewedAsync(track);
            run.Token.ThrowIfCancellationRequested();
            var length = play.Duration ?? track.Duration ?? 60;
            engine.Volume = 0;
            // Where most songs are past the intro; at least a snippet before the end.
            await engine.LoadAsync(play, Math.Max(0, Math.Min(length * 0.3, length - Length - 2)), autoplay: true, run.Token);
            run.Token.ThrowIfCancellationRequested();
            Started = DateTime.UtcNow;
            Changed?.Invoke();
            await RampAsync(engine, 1, 0.4, run.Token);
            await Task.Delay(TimeSpan.FromSeconds(Length - 1), run.Token);
            await RampAsync(engine, 0, 0.6, run.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Log.Info($"convert: no preview ({e.Message})");
            _failed.Add(track.Id);
        }
        // Another preview may have taken over meanwhile.
        if (_run != run) return;
        engine.Stop();
        _run = null;
        (Active, Started) = (null, null);
        Changed?.Invoke();
        if (_pausedMain && !HoldsMain) ResumeMain();
        else if (!_pausedMain) Watch(false);
    }

    /// <summary>The music goes on a moment after the last preview, unless another one starts.</summary>
    private async void ResumeMain()
    {
        var mine = ++_resume;
        await Task.Delay(1500);
        if (mine != _resume || Active is not null || !_pausedMain) return;
        _pausedMain = false;
        Watch(false);
        // Not into the transition editor, opened since: it plays once that closes.
        if (!Model.Player.IsPlaying && !Model.EditorPause.PlaysLater()) Model.Player.Resume();
    }

    /// <summary>Follows the main player while a preview plays or the music waits for its end.</summary>
    private void Watch(bool on)
    {
        if (on == _watching) return;
        _watching = on;
        _mainPlays = Model.Player.IsPlaying;
        if (on) Model.Player.PropertyChanged += MainChanged;
        else Model.Player.PropertyChanged -= MainChanged;
    }

    /// <summary>The listener started the music meanwhile: the preview gives way, and what the music does from here on is
    /// theirs. The pause above may still be on its way, so only a start after a stop counts.</summary>
    private void MainChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(Model.Player.IsPlaying)) return;
        var started = Model.Player.IsPlaying && !_mainPlays;
        _mainPlays = Model.Player.IsPlaying;
        if (!started) return;
        _pausedMain = false;
        if (Active is null) Watch(false);
        else Stop();
    }

    private static async Task RampAsync(IPlaybackEngine engine, float to, double seconds, CancellationToken ct)
    {
        const int steps = 12;
        var from = engine.Volume;
        for (var i = 1; i <= steps; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds / steps), ct);
            engine.Volume = from + (to - from) * i / steps;
        }
    }

    /// <summary>Plays a song's preview, or stops it; a ring shows it running out.</summary>
    public Control Button(Track track)
    {
        var icon = Ui.Icon("play.fill", 14, Look.Accent).Center();
        var wait = new Spinner { Width = 18, Height = 18 }.Center();
        var ring = new Countdown();
        var press = new Press
        {
            Width = 44, Height = 44, Shrink = 0.86, OnTap = () => Toggle(track),
            Child = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = Look.Fill, Child = Ui.Layers(icon, wait, ring) }.Center(),
        }.Named(Label(track));
        void Show()
        {
            var active = Active == track.Id;
            icon.Icon = active ? "stop.fill" : HasFailed(track) ? "exclamationmark.triangle.fill" : "play.fill";
            icon.IsVisible = !active || Started is not null;
            wait.IsVisible = !icon.IsVisible;
            ring.Since = active ? Started : null;
        }
        press.While(() => { Changed += Show; Show(); }, () => Changed -= Show);
        return press;
    }

    private sealed class Countdown : Control
    {
        private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(66) };
        private DateTime? _since;

        public Countdown()
        {
            IsHitTestVisible = false;
            _tick.Tick += (_, _) => InvalidateVisual();
            this.While(() => _tick.IsEnabled = _since is not null, _tick.Stop);
        }

        public DateTime? Since
        {
            set
            {
                _since = value;
                _tick.IsEnabled = value is not null;
                InvalidateVisual();
            }
        }

        public override void Render(DrawingContext context)
        {
            if (_since is not { } since) return;
            var part = Math.Clamp((DateTime.UtcNow - since).TotalSeconds / Length, 0.001, 0.999);
            var (middle, radius) = (Bounds.Size / 2, Bounds.Width / 2 - 1.5);
            var angle = part * 2 * Math.PI;
            var arc = new StreamGeometry();
            using (var draw = arc.Open())
            {
                draw.BeginFigure(new Point(middle.Width, middle.Height - radius), false);
                draw.ArcTo(new Point(middle.Width + radius * Math.Sin(angle), middle.Height - radius * Math.Cos(angle)), new Size(radius, radius), 0, part > 0.5, SweepDirection.Clockwise);
                draw.EndFigure(false);
            }
            context.DrawGeometry(null, new Pen(Look.Accent, 2.5, lineCap: PenLineCap.Round), arc);
        }
    }
}
