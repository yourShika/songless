using System.Diagnostics;
using System.Numerics;
using OpenMusic.App.Services;
using OpenMusic.Core;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI;

namespace OpenMusic.App.Controls;

/// <summary>
/// The Sound Picture (iOS SoundPictureView.swift): behind a song without a Canvas, four soft lights in the cover's colors
/// that wander and breathe with its beat. The beat is the one Flow measured already (<see cref="SoundPicture"/>); nothing
/// listens to the sound. Composition visuals moved 30 times a second, so nothing is laid out or drawn by XAML, and nothing
/// runs while the song is paused or the picture can't be seen. <see cref="CanvasLayer"/> says when it is wanted.
/// </summary>
internal sealed partial class SoundPictureView : Grid
{
    private const int Count = 4;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Border _lights = new();
    private readonly SpriteVisual[] _visuals = new SpriteVisual[Count];
    private readonly CompositionColorGradientStop[][] _stops = new CompositionColorGradientStop[Count][];
    private ArtworkPalette? _palette;
    private SoundPicture _picture = SoundPicture.Calm;
    /// <summary>The song <see cref="_picture"/> is of; null while its beat isn't known yet.</summary>
    private string? _pictureOf;
    private bool _wanted;
    private Storyboard? _fade;
    /// <summary>The player's time moves in steps; between them the clock carries it on.</summary>
    private (double Seconds, long At) _anchor;

    public SoundPictureView()
    {
        IsHitTestVisible = false;
        Opacity = 0;
        Visibility = Visibility.Collapsed;
        Children.Add(_lights);
        // As over a Canvas: the title and the controls stay readable.
        Children.Add(new Border
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0.5, 0),
                EndPoint = new Windows.Foundation.Point(0.5, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0x1A, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0x00, 0, 0, 0), Offset = 0.3 },
                    new GradientStop { Color = Color.FromArgb(0x73, 0, 0, 0), Offset = 0.7 },
                    new GradientStop { Color = Color.FromArgb(0xB3, 0, 0, 0), Offset = 1 },
                },
            },
        });
        _timer.Tick += (_, _) => Draw();
        SizeChanged += (_, _) => Draw();
        App.Services.FlowAnalyzer.Measured += (id, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (_wanted && App.Services.Player.Current is { } current && id == App.Services.Engine.AudioOf(current)) FindBeat();
        });
    }

    /// <summary>Whether it moves right now, for the self-test.</summary>
    internal string DebugState => $"{(_wanted ? "shown" : "hidden")}, {(_timer.IsEnabled ? "moving" : "still")}, beat {_picture.HasBeat}";

    /// <param name="wanted">Now Playing is open, the song has no Canvas and the setting is on.</param>
    /// <param name="seen">It can be seen, so it may move.</param>
    public void Update(bool wanted, bool seen)
    {
        if (wanted)
        {
            Prepare();
            ShowColors(App.Services.PlayerViewModel.Palette);
            FindBeat();
        }
        if (wanted != _wanted) Fade(wanted);
        _wanted = wanted;
        var moves = wanted && seen && App.Services.Player.IsPlaying && Motion.Enabled;
        WindowSight.Moves(this, wanted && App.Services.Player.IsPlaying);
        if (moves == _timer.IsEnabled)
        {
            if (!moves) Draw();
            return;
        }
        _anchor = default;
        if (moves) _timer.Start();
        else _timer.Stop();
        Draw();
    }

    public void ShowColors(ArtworkPalette palette)
    {
        if (_visuals[0] is null || ReferenceEquals(palette, _palette)) return;
        var first = _palette is null;
        _palette = palette;
        // Four of the cover's colors, a little brighter than the backdrop they move over.
        Color[] colors =
        [
            palette.Accent == Colors.White ? Light(palette.Colors[4], 0.25) : palette.Accent,
            Light(palette.Colors[0], 0.15), Light(palette.Colors[5], 0.15), Light(palette.Colors[7], 0.1),
        ];
        for (var i = 0; i < Count; i++)
            for (var s = 0; s < 3; s++)
            {
                var color = colors[i] with { A = s switch { 0 => 217, 1 => 102, _ => 0 } };
                if (first || !Motion.Enabled)
                {
                    _stops[i][s].Color = color;
                    continue;
                }
                // The next song's colors flow in, as on the backdrop.
                var flow = _stops[i][s].Compositor.CreateColorKeyFrameAnimation();
                flow.InsertKeyFrame(1, color);
                flow.Duration = TimeSpan.FromMilliseconds(900);
                _stops[i][s].StartAnimation(nameof(CompositionColorGradientStop.Color), flow);
            }
    }

    private static Color Light(Color color, double by)
    {
        byte Mix(byte c) => (byte)Math.Round(c + (255 - c) * by);
        return Color.FromArgb(255, Mix(color.R), Mix(color.G), Mix(color.B));
    }

    /// <summary>The visuals, with the first time it is wanted.</summary>
    private void Prepare()
    {
        if (_visuals[0] is not null) return;
        var compositor = ElementCompositionPreview.GetElementVisual(this).Compositor;
        var all = compositor.CreateContainerVisual();
        all.RelativeSizeAdjustment = Vector2.One;
        all.Clip = compositor.CreateInsetClip();
        for (var i = 0; i < Count; i++)
        {
            var brush = compositor.CreateRadialGradientBrush();
            _stops[i] = [.. new[] { 0f, 0.35f, 1f }.Select(at => compositor.CreateColorGradientStop(at, Colors.Transparent))];
            foreach (var stop in _stops[i]) brush.ColorStops.Add(stop);
            var visual = _visuals[i] = compositor.CreateSpriteVisual();
            visual.Brush = brush;
            visual.AnchorPoint = new Vector2(0.5f);
            all.Children.InsertAtTop(visual);
        }
        ElementCompositionPreview.SetElementChildVisual(_lights, all);
    }

    /// <summary>The song's beat as soon as Flow has measured it, while the song plays or long ago. Until then, and for a song
    /// it can't measure, the colors only wander.</summary>
    private void FindBeat()
    {
        if (App.Services.Player.Current is not { } track || _pictureOf == track.Id) return;
        _pictureOf = null;
        _picture = SoundPicture.Calm;
        if (App.Services.FlowAnalyzer.Cached(App.Services.Engine.AudioOf(track)) is not { } info) return;
        _picture = SoundPicture.Make(info.Intro, info.Tail, info.Length ?? App.Services.Player.Duration ?? track.Duration ?? 0);
        _pictureOf = track.Id;
    }

    private double Now()
    {
        var player = App.Services.Player;
        var seconds = player.CurrentTime;
        if (seconds != _anchor.Seconds || _anchor.At == 0 || !_timer.IsEnabled) _anchor = (seconds, Stopwatch.GetTimestamp());
        return _anchor.Seconds + (_timer.IsEnabled ? Math.Min(1, Stopwatch.GetElapsedTime(_anchor.At).TotalSeconds) * player.HeardRate : 0);
    }

    private void Draw()
    {
        double w = ActualWidth, h = ActualHeight;
        if (_visuals[0] is null || w <= 0 || h <= 0) return;
        // Without animations one quiet picture stands there.
        var frame = Motion.Allowed ? _picture.Frame(Now()) : SoundPicture.Calm.Frame(8);
        var side = Math.Max(w, h);
        for (var i = 0; i < Count; i++)
        {
            // Each on its own slow round, in turn the ones that answer the beat.
            var turn = (frame.Drift + i * 0.25) * 2 * Math.PI;
            var x = 0.5 + 0.36 * Math.Cos(turn + i);
            var y = 0.4 + 0.3 * Math.Sin(turn * (i % 2 == 0 ? 1 : 2) + i * 1.7);
            var beat = i % 2 == 0 ? frame.Pulse : frame.Pulse * 0.45;
            var size = (float)(side * (0.62 + 0.1 * (i % 3) + 0.1 * frame.Level + 0.09 * beat));
            _visuals[i].Size = new Vector2(size);
            _visuals[i].Offset = new Vector3((float)(w * x), (float)(h * y), 0);
            _visuals[i].Opacity = (float)Math.Min(1, 0.34 + 0.22 * frame.Level + 0.3 * beat);
        }
    }

    private void Fade(bool shown)
    {
        _fade?.Stop();
        var from = Opacity;
        Opacity = shown ? 1 : 0;
        if (shown) Visibility = Visibility.Visible;
        if (!Motion.Enabled)
        {
            if (!shown) Visibility = Visibility.Collapsed;
            return;
        }
        var fade = new DoubleAnimation { From = from, To = Opacity, Duration = TimeSpan.FromMilliseconds(600) };
        Storyboard.SetTarget(fade, this);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var story = _fade = new Storyboard { Children = { fade } };
        story.Completed += (_, _) =>
        {
            if (_fade != story) return;
            _fade = null;
            story.Stop();
            if (!_wanted) Visibility = Visibility.Collapsed;
        };
        story.Begin();
    }
}
