using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Songless.Mobile.Audio;

namespace Songless.Mobile.PlayerViews;

// What shows a transition, whichever Flow plans it: all of it reads the one FlowMark the engine keeps in FlowMarker.

/// <summary>The two songs of a mark, and the way to their transition editor.</summary>
internal static class FlowSongs
{
    public static Track? Of(string id)
    {
        var player = AppModel.Current.Player;
        if (player.Current is { } current && current.Id == id) return current;
        return player.Queue.FirstOrDefault(e => e.Track.Id == id)?.Track ?? player.ListeningHistory.FirstOrDefault(p => p.Track.Id == id)?.Track;
    }

    public static void Edit(FlowMark? mark)
    {
        if (mark is null || Of(mark.TrackId) is not { } a || Of(mark.NextId) is not { } b) return;
        Haptics.Selection();
        AppModel.Current.ShowSheet(new TransitionEditor(a, b));
    }

    /// <summary>"Transition at 3:58 · Harmonic Blend · 11 s" (a cut has no length), and shorter for where that doesn't
    /// fit: the words before the time go first, which the wand says too, then the way's name; when and how long stay.</summary>
    public static string[] Words(FlowMark mark)
    {
        var (time, way) = (Ui.Clock(mark.Start), FlowText.Way(mark));
        var at = L.F("Transition at %@", time);
        return mark.Length >= 0.5 && FlowText.Seconds(mark.Length) is var length
            ? [$"{at} · {way} · {length}", $"{time} · {way} · {length}", $"{at} · {length}", $"{time} · {way}", at] : [$"{at} · {way}", $"{time} · {way}", at];
    }
}

/// <summary>The stretch of the progress bar where both songs play: a capsule from the one's colour to the other's. It fades
/// in and out, and what stood there before fades away beside it.</summary>
internal sealed class FlowCapsule
{
    /// <summary>Its room to the line on both sides, and its least width: twice its height, or it looks like a knob.</summary>
    private const double Gap = 1.5, Least = 16;

    private sealed record Stretch(string Song, bool Begun, double Start, double End);

    private readonly Motion _in, _out;
    private readonly Action _changed;
    private Stretch? _here, _gone;
    private (string Id, Color? Ink) _from, _to;

    public FlowCapsule(Visual owner, Action changed)
    {
        _changed = changed;
        _in = new Motion(owner, _ => changed());
        _out = new Motion(owner, _ => changed());
    }

    /// <summary>What is to be seen now. The colours come when the covers are known; until then it is white.</summary>
    public void Update(FlowMark? mark, string? song, double position)
    {
        var range = AppModel.Current.Settings.FlowMarker ? mark?.Range(song) : null;
        // Over, and not taken away yet.
        if (mark is { Begun: true } && range is { } r && position >= r.End) range = null;
        var next = range is { } at && song is not null ? new Stretch(song, mark!.Begun, at.Start, at.End) : null;
        // Another song's bar: neither its stretch nor what is still fading of it belongs here.
        if (_here is not null && _here.Song != song) _here = null;
        if (_gone is not null && _gone.Song != song) _gone = null;
        if (next is null)
        {
            if (_here is null) return;
            Leave();
            return;
        }
        if (_here is null || _here.Begun != next.Begun)
        {
            if (_here is not null) Leave();
            _here = next;
            _in.Set(0);
            _in.Ease(1, 0.2);
        }
        else _here = next;
        Colour(mark!);
    }

    private void Leave()
    {
        (_gone, _here) = (_here, null);
        _out.Set(_in.Value);
        _out.Ease(0, 0.2, () => _gone = null);
    }

    private void Colour(FlowMark mark)
    {
        if (_from.Id != mark.TrackId) { _from = (mark.TrackId, null); Load(mark.TrackId, true); }
        if (_to.Id != mark.NextId) { _to = (mark.NextId, null); Load(mark.NextId, false); }
    }

    private async void Load(string id, bool from)
    {
        var palette = await ArtworkPalette.LoadAsync(FlowSongs.Of(id)?.Artwork);
        if ((from ? _from : _to).Id != id) return;
        var ink = Ink(palette);
        if (from) _from = (id, ink); else _to = (id, ink);
        _changed();
    }

    /// <summary>A cover's colour as the bar shows it; null: it has none.</summary>
    public static Color? Ink(ArtworkPalette? palette) => palette is { IsColorful: true } p ? p.Accent.Mix(Colors.White, 0.25) : null;

    /// <summary>The bar's line, drawn by <paramref name="line"/> around the capsules, and the capsules in it.</summary>
    public void Draw(DrawingContext context, Rect bar, double length, double played, Action line)
    {
        var shown = new List<(Rect Place, double Strength)>(2);
        void Add(Stretch? look, double strength)
        {
            if (look is null || strength <= 0 || length <= 0) return;
            var from = bar.Width * Math.Clamp(look.Start / length, 0, 1);
            var wide = Math.Max(Least, bar.Width * Math.Clamp(look.End / length, 0, 1) - from);
            var tall = bar.Height * 2;
            shown.Add((new Rect(Math.Clamp(from, 0, Math.Max(0, bar.Width - wide)), bar.Center.Y - tall / 2, wide, tall), strength));
        }
        Add(_here, _in.Value);
        Add(_gone, _out.Value);
        if (shown.Count == 0) { line(); return; }

        // The line stops short of a capsule, so that it reads as a part of its own; while one fades, the line fades back.
        var at = 0.0;
        foreach (var (place, strength) in shown.OrderBy(s => s.Place.X))
        {
            var (left, right) = (Math.Max(at, place.X - Gap), Math.Min(bar.Width, place.Right + Gap));
            Part(at, left, 1);
            Part(left, right, 1 - strength);
            at = Math.Max(at, right);
        }
        Part(at, bar.Width, 1);

        var plain = !AppModel.Current.Settings.SongColoredProgress || _from.Ink is null || _to.Ink is null;
        foreach (var (place, strength) in shown)
        {
            var ink = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                GradientStops =
                {
                    new(plain ? Colors.White.Fade(0.9) : _from.Ink!.Value, 0),
                    new(plain ? Colors.White.Fade(0.8) : _to.Ink!.Value, 1),
                },
            };
            var round = new RoundedRect(place, place.Height / 2);
            // What was played of it at full strength, the rest quieter.
            var done = Math.Clamp(bar.Width * played, place.X, place.Right);
            if (done > place.X)
                using (context.PushClip(new Rect(place.X, place.Y, done - place.X, place.Height)))
                using (context.PushOpacity(strength)) context.DrawRectangle(ink, null, round);
            if (done < place.Right)
                using (context.PushClip(new Rect(done, place.Y, place.Right - done, place.Height)))
                using (context.PushOpacity(strength * 0.55)) context.DrawRectangle(ink, null, round);
        }

        void Part(double from, double to, double strength)
        {
            // (a sliver left at the very start or end would only look like a crumb)
            if (to - from < 3 || strength <= 0) return;
            using (context.PushClip(new Rect(from, bar.Y - 20, to - from, bar.Height + 40)))
            using (context.PushOpacity(strength)) line();
        }
    }
}

/// <summary>Between the two times under the progress bar: a countdown shortly before a transition, and which way it goes
/// while both play. Nothing else moves for it; a tap opens the two songs' transition.</summary>
internal sealed class FlowLine : Panel
{
    private readonly TextBlock _words;
    private readonly Motion _fade;
    private readonly Action _seen;
    private bool _shown;

    /// <param name="seen">It came or went.</param>
    public FlowLine(Action seen)
    {
        _seen = seen;
        _words = new TextBlock
        {
            FontSize = Scrubber.TimeSize, FontWeight = FontWeight.Medium, Foreground = Look.White(0.85), VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, FontFeatures = [FontFeature.Parse("tnum")],
        };
        Children.Add(new Press
        {
            Shrink = 0.96, OnTap = () => FlowSongs.Edit(FlowMarker.Mark),
            // What can be touched reaches down to the buttons, not up: there the bar is dragged.
            Child = Ui.Row(5, Ui.Icon("wand.and.stars", Scrubber.TimeSize + 1, Look.White(0.85)), _words).Frame(height: 22).Pad(0, 0, 0, 10),
        });
        _fade = new Motion(this, v => { Opacity = v; IsVisible = v > 0; });
        _fade.Set(0);
        IsHitTestVisible = false;
    }

    public bool Shows => _shown;

    /// <param name="between">How much room the two times leave: asked only while it is shown.</param>
    public void Update(FlowMark? mark, string? song, double position, double rate, bool allowed, Func<double> between)
    {
        var now = mark?.At(song, position, rate) ?? default;
        var shown = allowed && now.Moment is FlowMoment.Soon or FlowMoment.Running;
        if (shown)
        {
            // The next song is the one the player shows by then: its title stands right above.
            var words = now.Moment == FlowMoment.Soon ? L.F("Flow in %@", Ui.Clock(Math.Ceiling(now.Seconds - 0.001))) : $"{L.T("Flow")} · {FlowText.Way(mark!)}";
            MaxWidth = Math.Max(0, between());
            if (words != _words.Text)
            {
                _words.Text = words;
                AutomationProperties.SetName(Children[0], words);
            }
        }
        if (shown == _shown) return;
        _shown = shown;
        IsHitTestVisible = shown;
        if (shown) IsVisible = true;
        _fade.Ease(shown ? 1 : 0, 0.2);
        _seen();
    }
}

/// <summary>Under the next song's artist: where the transition into it lies, which way it goes and how long.</summary>
internal sealed class FlowQueueLine : Panel
{
    private readonly string _song, _title;
    private readonly TextBlock _words = Ui.Text("", Style.Caption, Look.White(0.55));
    private string[] _ways = [];

    public FlowQueueLine(string song, string title)
    {
        (_song, _title) = (song, title);
        Children.Add(new Press
        {
            Shrink = 0.97, HorizontalAlignment = HorizontalAlignment.Left, OnTap = () => FlowSongs.Edit(FlowMarker.Mark),
            Child = Ui.Row(5, Ui.Icon("wand.and.stars", 12 * Ui.TextScale, Look.White(0.55)), _words),
        }.Reach(0, 7));
        Now();
        this.While(() => { FlowMarker.Changed += Now; Now(); }, () => FlowMarker.Changed -= Now);
    }

    public double Tall => IsVisible ? Math.Round(16 * Ui.TextScale) + 2 : 0;
    public Action? Resized { get; set; }

    private void Now()
    {
        var was = IsVisible;
        var mark = FlowMarker.Mark;
        IsVisible = mark is { Begun: false } && mark.NextId == _song && mark.TrackId == AppModel.Current.Player.Current?.Id;
        if (IsVisible)
        {
            _ways = FlowSongs.Words(mark!);
            AutomationProperties.SetName(Children[0], _ways[0]);
            InvalidateMeasure();
        }
        // TalkBack: the row says it too, and has a button more or less in it.
        if (this.FindAncestorOfType<Press>() is { } row)
        {
            AutomationProperties.SetName(row, IsVisible ? $"{_title}, {_ways[0]}" : _title);
            if (was != IsVisible) (ControlAutomationPeer.FromElement(row) as PressPeer)?.Refresh();
        }
        if (was != IsVisible) Resized?.Invoke();
    }

    /// <summary>With large text on a small phone it says less instead of breaking off.</summary>
    protected override Size MeasureOverride(Size available)
    {
        var room = available.Width - 12 * Ui.TextScale - 6;
        if (_ways.Length > 0) _words.Text = _ways.FirstOrDefault(w => Scrubber.WidthOf(w, _words.FontSize) <= room) ?? _ways[^1];
        return base.MeasureOverride(available);
    }
}
