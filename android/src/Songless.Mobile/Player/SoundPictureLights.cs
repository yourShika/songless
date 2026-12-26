using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using SkiaSharp;

namespace Songless.Mobile.PlayerViews;

/// <summary>The Sound Picture: behind Now Playing, four soft lights in the cover's colors that wander, and breathe with the
/// beat where it is known. Off until the listener turns it on (SoundPictureView.swift). Drawn 30 times a second while the
/// music plays and the player is open; otherwise nothing runs.</summary>
public sealed class SoundPictureLights : Control
{
    /// <summary>The measured beat of a song, from whatever measures it; without it the lights only wander.</summary>
    public static Func<Track, SoundPicture?>? Measured { get; set; }

    private readonly AppModel _model;
    private readonly DispatcherTimer _tick;
    private SoundPicture _picture = SoundPicture.Calm;
    private SKColor[] _colors = [], _before = [];
    private double _blend = 1;
    private Track? _track;

    public SoundPictureLights(AppModel model)
    {
        _model = model;
        IsHitTestVisible = false;
        ClipToBounds = true;
        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => Step());
        _tick.Stop();
        this.OnPlayer(Follow, nameof(PlayerController.Current));
        this.OnPlayer(Run, nameof(PlayerController.IsPlaying));
        this.While(Run, _tick.Stop);
        this.While(() => ArtworkLoader.Came += Came, () => ArtworkLoader.Came -= Came);
    }

    private void Came(Uri url)
    {
        if (!ArtworkPalette.IsOf(_track?.Artwork, url)) return;
        _track = null;
        Follow();
    }

    /// <summary>A Canvas is in its place.</summary>
    public bool IsCovered { get; set { field = value; Run(); } }

    /// <summary>The setting, the player or the music changed.</summary>
    public void Run()
    {
        IsVisible = _model.Settings.SoundPicture;
        var runs = IsVisible && !IsCovered && Shell.Current.NowPlaying.IsShown && _model.Player.IsPlaying && Platform.Current.IsInForeground && !Still;
        if (runs) _tick.Start(); else _tick.Stop();
        InvalidateVisual();
    }

    private static bool Still => Motion.Reduced || Platform.Current.SavesEnergy;

    private void Step()
    {
        if (!Platform.Current.IsInForeground) { _tick.Stop(); return; }
        _blend = Math.Min(1, _blend + 0.04);
        if (_picture == SoundPicture.Calm && _track is { } track && Measured?.Invoke(track) is { } measured) _picture = measured;
        InvalidateVisual();
    }

    private async void Follow()
    {
        if (_model.Player.Current is not { } now || now.Id == _track?.Id) return;
        (_track, _picture) = (now, SoundPicture.Calm);
        var palette = ArtworkPalette.Cached(now.Artwork) ?? await ArtworkPalette.LoadAsync(now.Artwork) ?? ArtworkPalette.Neutral;
        if (_track?.Id != now.Id) return;
        // Four of the cover's colors, a little brighter than the backdrop they move over.
        Color[] four = [palette.Accent == Colors.White ? palette.Colors[4].Mix(Colors.White, 0.25) : palette.Accent, palette.Colors[0].Mix(Colors.White, 0.15), palette.Colors[5].Mix(Colors.White, 0.15), palette.Colors[7].Mix(Colors.White, 0.1)];
        (_before, _colors) = (_colors, [.. four.Select(c => new SKColor(c.R, c.G, c.B))]);
        _blend = _before.Length == 0 || !_tick.IsEnabled ? 1 : 0;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_colors.Length == 0) return;
        var colors = _blend >= 1 || _before.Length == 0 ? _colors : [.. _colors.Select((c, i) => Between(_before[i], c, _blend))];
        context.Custom(new Operation(new Rect(Bounds.Size), colors, Still ? SoundPicture.Calm.Frame(8) : _picture.Frame(_model.Player.ExactTime)));
    }

    private static SKColor Between(SKColor a, SKColor b, double t) =>
        new((byte)(a.Red + (b.Red - a.Red) * t), (byte)(a.Green + (b.Green - a.Green) * t), (byte)(a.Blue + (b.Blue - a.Blue) * t));

    private sealed class Operation(Rect box, SKColor[] colors, SoundPictureFrame frame) : ICustomDrawOperation
    {
        public Rect Bounds => box;
        public void Dispose() { }
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => false;

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            var side = Math.Max(box.Width, box.Height);
            for (var i = 0; i < colors.Length; i++)
            {
                // Each on its own slow round, in turn the ones that answer the beat.
                var turn = (frame.Drift + i * 0.25) * 2 * Math.PI;
                var center = new SKPoint((float)(box.Width * (0.5 + 0.36 * Math.Cos(turn + i))), (float)(box.Height * (0.34 + 0.26 * Math.Sin(turn * (i % 2 == 0 ? 1 : 2) + i * 1.7))));
                var beat = i % 2 == 0 ? frame.Pulse : frame.Pulse * 0.45;
                var radius = (float)(side * (0.62 + 0.1 * (i % 3) + 0.1 * frame.Level + 0.09 * beat) / 2);
                var strength = Math.Min(1, 0.34 + 0.22 * frame.Level + 0.3 * beat) * 255;
                using var light = SKShader.CreateRadialGradient(center, radius, [colors[i].WithAlpha((byte)(strength * 0.85)), colors[i].WithAlpha((byte)(strength * 0.4)), colors[i].WithAlpha(0)], [0, 0.35f, 1], SKShaderTileMode.Clamp);
                using var paint = new SKPaint { Shader = light, IsDither = true };
                lease.SkCanvas.DrawCircle(center, radius, paint);
            }
        }
    }
}
