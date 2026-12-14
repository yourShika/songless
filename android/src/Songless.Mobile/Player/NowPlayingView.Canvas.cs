using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Songless.Mobile.PlayerViews;

public sealed partial class NowPlayingView
{
    private CanvasStage? _canvas;
    private readonly Panel _behind = new() { IsHitTestVisible = false };

    internal CanvasStage Canvas => _canvas ??= new CanvasStage(_model, this);

    /// <summary>The cover's colors, the Sound Picture and the shade; the Canvas in their place when there is one.</summary>
    private Panel Backdrop(Control shade, Control? lights, Control content)
    {
        foreach (var kept in new Control[] { _mesh, _veil, _behind, Canvas.Hole }) (kept.Parent as Panel)?.Children.Remove(kept);
        _behind.Children.Clear();
        _behind.Children.Add(_mesh);
        if (lights is not null) _behind.Children.Add(lights);
        _behind.Children.Add(shade);
        return new Panel { Background = Brushes.Black, Children = { _behind, Canvas.Hole, _veil, content } };
    }

    /// <summary>Under a Canvas nothing of it is to be seen, so it isn't drawn.</summary>
    internal void ShowBehind(bool on)
    {
        if (_behind.IsVisible == on) return;
        _behind.IsVisible = on;
        if (_lights is not null) _lights.IsCovered = !on;
    }

    /// <summary>The mark beside the song's menu: whether this song has a Canvas, and everything about it in one menu
    /// (CanvasMark in NowPlayingView.swift).</summary>
    private Press CanvasMark()
    {
        var icon = Ui.Icon("video", 20, Brushes.White);
        var disc = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Child = icon.Center() };
        Press? mark = null;
        mark = new Press { Shrink = 0.84, Width = 44, Height = 48, Child = disc.Center(), OnTap = () => CanvasMenu(mark!) };
        mark.Named("Canvas");
        void Now()
        {
            var state = Canvas.State;
            icon.Icon = state switch { CanvasState.Showing => "video.fill", CanvasState.None or CanvasState.Off => "video.slash", _ => "video" };
            icon.Opacity = state switch { CanvasState.Showing => 0.95, CanvasState.Looking or CanvasState.Loading => 0.4, _ => 0.6 };
            disc.Background = state == CanvasState.Showing ? Look.Solid(Colors.Black.Fade(0.25)) : null;
            mark.IsVisible = _model.Canvases.IsAvailable && _mode == PlayerMode.Artwork;
        }
        mark.While(() => { Canvas.Changed += Now; ModeChanged += Now; Now(); }, () => { Canvas.Changed -= Now; ModeChanged -= Now; });
        return mark;
    }

    private event Action? ModeChanged;

    private void CanvasMenu(Control from)
    {
        if (_player.Current is not { } track) return;
        var lines = new List<MenuLine>
        {
            new(L.T(Canvas.State switch
            {
                CanvasState.Looking => "Looking for a Canvas…",
                CanvasState.Loading => "Loading the Canvas…",
                CanvasState.Showing => "Canvas from the music video",
                CanvasState.None => "No Canvas for this song",
                _ => "Canvas is off in Settings",
            }), IsHeader: true),
        };
        if (_model.Canvases.IsOn)
        {
            var choice = _model.Canvases.Choice(track);
            lines.Add(new(L.T("Choose Canvas…"), "film", () => _model.ShowSheet(new CanvasChooser(track))));
            if (choice is not OpenMusic.Providers.YouTube.CanvasChoice.Off) lines.Add(new(L.T("No Canvas for This Song"), "video.slash", () => _model.Canvases.Choose(new OpenMusic.Providers.YouTube.CanvasChoice.Off(), track)));
            if (choice is not null) lines.Add(new(L.T("Automatic Canvas"), "wand.and.stars", () => _model.Canvases.Choose(null, track)));
            lines.Add(MenuLine.Gap);
        }
        var on = _model.Settings.Canvas;
        lines.Add(new(L.T(on ? "Turn Off Canvas for All Songs" : "Turn On Canvas"), on ? "video.slash" : "video", () =>
        {
            Haptics.Selection();
            if (!on) Canvas.Announce();
            _model.Canvases.Turn(!on);
            _model.Show(L.T(on ? "Canvas Off" : "Canvas On"), on ? "video.slash" : "video.fill");
        }));
        Menus.Show(from, lines, dark: true);
    }
}
