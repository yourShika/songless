using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core;
using Songless.Mobile.Audio;

namespace Songless.Mobile.PlayerViews;

// The song playing now at its own tempo, and where a song starts and ends (AdjustViews.swift).

/// <summary>The song whose handles show on the progress bar, until another one plays, Done, or Now Playing closes.</summary>
public static class TrimEditing
{
    private static string? _song;

    public static event Action? Changed;

    public static bool Is(Track? track) => _song is not null && track is not null && _song == AppModel.FlowId(track);

    public static void Set(Track? track)
    {
        var song = track is null ? null : AppModel.FlowId(track);
        if (song == _song) return;
        _song = song;
        Changed?.Invoke();
    }
}

/// <summary>A finger on a progress bar (ScrubDrag.swift): touching it changes nothing, and moving sideways moves the place
/// by as much as the finger moved, wherever on the bar it started.</summary>
internal sealed class ScrubFinger
{
    private Point? _down;
    private double _from, _origin;

    public double? Fraction { get; private set; }

    public void Press(PointerEventArgs e, Visual over) => (_down, Fraction) = (e.GetPosition(over), null);

    /// <returns>True once the place follows the finger.</returns>
    public bool Move(PointerEventArgs e, Visual over, double width, Func<double> now)
    {
        if (_down is not { } down) return false;
        var d = e.GetPosition(over) - down;
        if (Fraction is null)
        {
            // Up and down belongs to the page.
            if (Math.Abs(d.X) < 6 || Math.Abs(d.X) <= Math.Abs(d.Y)) return false;
            (_from, _origin) = (Math.Clamp(now(), 0, 1), d.X);
        }
        Fraction = Math.Clamp(_from + (d.X - _origin) / Math.Max(1, width), 0, 1);
        return true;
    }

    /// <returns>Where it was let go; null when it never dragged.</returns>
    public double? Let()
    {
        var last = Fraction;
        (_down, Fraction) = (null, null);
        return last;
    }
}

/// <summary>The progress bar with the song's own start and end over it, as two handles while they are being set, and its
/// tempo between the times.</summary>
public sealed class SongBar : Panel
{
    private readonly PlayerController _player;
    private readonly Scrubber _bar;
    private readonly TrimHandle _start, _end;
    private readonly Panel _badge = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
    private readonly FlowLine _flow;
    private readonly Motion _aside;

    public SongBar(PlayerController player)
    {
        _player = player;
        ClipToBounds = false;
        _bar = new Scrubber(player);
        _start = new TrimHandle(this, true);
        _end = new TrimHandle(this, false);
        _aside = new Motion(this, v => _badge.Opacity = v) { Fades = true };
        _aside.Set(1);
        _flow = new FlowLine(Aside);
        Children.Add(_bar);
        Children.Add(_badge);
        Children.Add(_flow);
        Children.Add(_start);
        Children.Add(_end);
        this.While(() => { TrimEditing.Changed += Now; FlowMarker.Changed += _bar.Refresh; Now(); }, () => { TrimEditing.Changed -= Now; FlowMarker.Changed -= _bar.Refresh; });
        (_bar.Moved, _bar.Hidden) = (Flow, _flow.Words.Settle);
        // The bar begins so close to the screen's edge that a finger there would go back instead of dragging.
        EffectiveViewportChanged += (_, _) => Guard();
        this.While(() => { if (Shell.Current is { } shell) shell.NowPlaying.CoveringChanged += Guard; Guard(); }, () =>
        {
            if (Shell.Current is { } shell) shell.NowPlaying.CoveringChanged -= Guard;
            if (_guarded is not null) Platform.Current.KeepFromBack(_guarded = null);
        });
        this.OnPlayer(() => { if (TrimEditing.Is(player.Current)) return; TrimEditing.Set(null); Now(); }, nameof(PlayerController.Current));
        this.OnPlayer(Now, nameof(PlayerController.CurrentTrim), nameof(PlayerController.Rate), nameof(PlayerController.Duration));
    }

    /// <summary>The transition's line under the bar: only where it is coming up or runs, and never beside the handles.</summary>
    private void Flow() => _flow.Update(FlowMarker.Mark, _player.Current?.Id, _player.ExactTime, _player.HeardRate, !_bar.HidesTrim, _bar.IsSeen, () => _bar.Between);

    /// <summary>The tempo's chip stands in the same place: it steps aside while the line is there.</summary>
    private void Aside()
    {
        _badge.IsHitTestVisible = !_flow.Shows;
        if (!_bar.IsSeen) _aside.Set(_flow.Shows ? 0 : 1);
        else _aside.Ease(_flow.Shows ? 0 : 1, Motion.Calm ? FlowMarkMotion.CalmSeconds : FlowMarkMotion.WordsSeconds);
    }

    private PixelRect? _guarded;

    private void Guard()
    {
        PixelRect? place = null;
        if (Shell.Current?.NowPlaying.IsCovering == true && IsEffectivelyVisible && TopLevel.GetTopLevel(this) is { } top && this.TranslatePoint(default, top) is { } at)
            place = PixelRect.FromRect(new Rect(0, at.Y - 22, top.Bounds.Width, 68), top.RenderScaling);
        if (place == _guarded) return;
        _guarded = place;
        Platform.Current.KeepFromBack(place);
    }

    internal double Length => _player.Duration ?? _player.Current?.Duration ?? 0;

    /// <summary>The handles' places now, seconds.</summary>
    internal double Place(bool start) => start ? _player.CurrentTrim.Start ?? 0 : _player.CurrentTrim.End ?? Length;

    internal void Take(bool start, double seconds)
    {
        if (_player.Current is not { } track) return;
        var trim = _player.TrimOf(track).FittedTo(Length);
        _player.SetTrim(track, start ? trim.WithStart(seconds, Length) : trim.WithEnd(seconds, Length));
        Now();
    }

    private void Now()
    {
        var editing = TrimEditing.Is(_player.Current) && _player.CanSetTrim && Length > SongTrim.MinLength;
        _start.IsVisible = _end.IsVisible = _bar.HidesTrim = editing;
        _bar.Refresh();
        InvalidateArrange();
        var chip = editing ? L.T("Done") : _player.Rate != 1 ? FlowText.Tempo(_player.Rate) : null;
        if (_badge.Children.Count > 0 && (string?)_badge.Tag == chip) return;
        _badge.Tag = chip;
        _badge.Children.Clear();
        if (chip is null) return;
        var press = new Press
        {
            MinWidth = 60, Shrink = 0.9, OnTap = () => { Haptics.Selection(); if (editing) TrimEditing.Set(null); else _player.ResetTempo(); },
            // What can be touched reaches down to the buttons, not up: there the bar is dragged.
            Child = Ui.Rounded(Ui.Text(chip, Style.Caption, Brushes.White, FontWeight.Bold).Center(), Look.White(0.18), 11, new Thickness(10, 0)).Frame(height: 22).Pad(0, 0, 0, 10),
        }.Named(editing ? chip : L.F("Tempo %@", chip));
        if (!editing)
            press.OnHold = from => Menus.Show(from,
            [
                new(L.T("Tempo & Pitch"), "gauge.with.dots.needle.67percent", () => AppModel.Current.ShowSheet(new TempoSheet())),
                new(L.T("Back to 1×"), "arrow.uturn.backward", _player.ResetTempo),
            ], dark: true);
        _badge.Children.Add(press);
    }

    protected override Size ArrangeOverride(Size final)
    {
        _bar.Arrange(new Rect(0, 0, final.Width, _bar.DesiredSize.Height));
        var badge = _badge.DesiredSize;
        _badge.Arrange(new Rect((final.Width - badge.Width) / 2, 25, badge.Width, badge.Height));
        var flow = _flow.DesiredSize;
        _flow.Arrange(new Rect((final.Width - flow.Width) / 2, 16 + Scrubber.TimeSize * 0.6, flow.Width, flow.Height));
        // A handle's line stands on the place itself; its touch area lies to the outer side, so close ends don't cover each
        // other.
        var y = Scrubber.LineAt + 8 - TrimHandle.Side;
        _start.Arrange(new Rect(final.Width * _start.Fraction - TrimHandle.Side + 9, y, TrimHandle.Side, TrimHandle.Side));
        _end.Arrange(new Rect(final.Width * _end.Fraction - 9, y, TrimHandle.Side, TrimHandle.Side));
        return final;
    }

    internal double Wide => Bounds.Width;
}

/// <summary>One of the song's own ends while it can be dragged: a line on the bar with a grip above it.</summary>
internal sealed class TrimHandle : Control
{
    public const double Side = 44;

    private readonly SongBar _bar;
    private readonly bool _isStart;
    private readonly ScrubFinger _finger = new();

    public TrimHandle(SongBar bar, bool isStart)
    {
        (_bar, _isStart) = (bar, isStart);
        (Width, Height, ClipToBounds, IsVisible) = (Side, Side, false, false);
        this.Named(L.T(isStart ? "Start of Song" : "End of Song"));
        PointerPressed += (_, e) => { _finger.Press(e, _bar); e.Pointer.Capture(this); e.Handled = true; };
        PointerMoved += (_, e) =>
        {
            var was = _finger.Fraction;
            if (!_finger.Move(e, _bar, _bar.Wide, () => _bar.Place(_isStart) / Math.Max(1, _bar.Length))) return;
            if (was is null) Haptics.Selection();
            e.Handled = true;
            _bar.InvalidateArrange();
            InvalidateVisual();
        };
        PointerReleased += (_, _) => Let(true);
        PointerCaptureLost += (_, _) => Let(false);
    }

    public double Fraction => _finger.Fraction ?? Math.Clamp(_bar.Place(_isStart) / Math.Max(1, _bar.Length), 0, 1);

    private void Let(bool take)
    {
        if (_finger.Let() is not { } at) return;
        if (take) { Haptics.Selection(); _bar.Take(_isStart, at * _bar.Length); }
        _bar.InvalidateArrange();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var x = _isStart ? Side - 9 : 9;
        Shade.Draw(context, new Rect(x - 9, 10, 18, 18), 9, 4, 1, Colors.Black.Fade(0.3));
        context.DrawEllipse(Brushes.White, null, new Point(x, 19), 9, 9);
        context.DrawRectangle(Brushes.White, null, new RoundedRect(new Rect(x - 1.25, 28, 2.5, 16), 1.25));
        var tip = _isStart ? 1 : -1;
        var arrow = new StreamGeometry();
        using (var pen = arrow.Open())
        {
            pen.BeginFigure(new Point(x - 2 * tip, 15), false);
            pen.LineTo(new Point(x + 2 * tip, 19));
            pen.LineTo(new Point(x - 2 * tip, 23));
            pen.EndFigure(false);
        }
        context.DrawGeometry(null, new Pen(Brushes.Black, 2.2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), arrow);
        if (_finger.Fraction is not { } at) return;
        var text = new FormattedText(Ui.Clock(at * _bar.Length), L.Culture, FlowDirection.LeftToRight, new Typeface("fonts:Inter#Inter", weight: FontWeight.Bold), 13, Brushes.White);
        var wide = text.Width + 16;
        var left = _isStart ? Side - wide : 0;
        context.DrawRectangle(Look.Solid(Colors.Black.Fade(0.6)), null, new RoundedRect(new Rect(left, -16, wide, 22), 11));
        context.DrawText(text, new Point(left + 8, -16 + (22 - text.Height) / 2));
    }
}

/// <summary>The tempo in steps of 0.05, whether the pitch stays, and whether it is remembered for this song.</summary>
public sealed class TempoSheet : FormSheet
{
    protected override string Title => L.T("Tempo & Pitch");

    private static PlayerController Player => Model.Player;

    protected override void Fill(Stack into)
    {
        var rate = Ui.Text("", Style.LargeTitle, weight: FontWeight.Bold).Centered();
        var slider = new Views.Slider(Player.Tempo.Rate, SongTempo.MinRate, SongTempo.MaxRate, SongTempo.Step);
        slider.Changed = v => Player.SetTempo(new SongTempo(v, Player.Tempo.KeepPitch));
        Control Step(string symbol, string name, int by) => new Press
        {
            Shrink = 0.86, Width = 44, Height = 44, Child = Ui.Icon(symbol, 20, Look.Accent).Center(), OnTap = () => { Haptics.Selection(); Player.SetTempo(Player.Tempo.Moved(by)); },
        }.Named(L.T(name));
        // Its switches go back with it.
        var back = Forms.Button(L.T("Back to 1×"), () => { Player.ResetTempo(); Write(); });
        Forms.Section(into, null, null, Ui.Column(12, rate, Ui.Row(4, Step("minus", "Slower", -1), slider.Named(L.T("Tempo")).Grow(), Step("plus", "Faster", 1))).Pad(8, 14, 8, 10), back);
        Forms.Section(into, null, L.T("When off, the pitch goes up and down with the tempo, as on a record player."),
            Forms.Switch(L.T("Keep Pitch"), Player.Tempo.KeepPitch, on => Player.SetTempo(new SongTempo(Player.Tempo.Rate, on))));
        Forms.Section(into, null, L.T("Otherwise the tempo holds for every song until you go back to 1× or close Songless."),
            Forms.Switch(L.T("Remember for This Song"), Player.RemembersTempo, Player.RememberTempo));
        into.OnPlayer(() =>
        {
            var tempo = Player.Tempo;
            rate.Text = FlowText.Tempo(tempo.Rate);
            slider.Value = tempo.Rate;
            back.IsEnabled = !tempo.IsNormal || Player.RemembersTempo;
            into.IsEnabled = Player.CanSetTempo;
        }, nameof(PlayerController.Tempo), nameof(PlayerController.Rate), nameof(PlayerController.RemembersTempo));
        // Another song has its own: the switches are written anew.
        var song = Player.Current?.Id;
        into.OnPlayer(() => { if (Player.Current?.Id != song) Avalonia.Threading.Dispatcher.UIThread.Post(Write); }, nameof(PlayerController.Current));
    }
}
