using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core;

namespace Songless.Mobile.PlayerViews;

/// <summary>The playing song's lyrics (LyricsPane in LyricsAndQueue.swift): synced lines that follow it, a line at a time as
/// karaoke, or plain text. Karaoke, Share and the menu stand at the top right.</summary>
public sealed partial class LyricsView : Panel
{
    private readonly AppModel _model;
    private readonly Panel _lines = new(), _notice = new(), _timingBar = new() { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(18, 0, 18, 4) };
    private readonly Stack _buttons = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 14, 0) };
    private Track? _track;
    /// <summary>Why this song's lyrics couldn't be asked for.</summary>
    private string? _failed;
    private Color _accent = Colors.White;
    /// <summary>What is on screen: the same lines in the same look are only moved, not made again.</summary>
    private (string Song, string Look, ShownLyrics Shown)? _drawn;

    public LyricsView(AppModel model)
    {
        _model = model;
        var column = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { _notice, _lines } };
        Grid.SetRow(_lines, 1);
        Children.Add(column);
        Children.Add(_buttons);
        Children.Add(_timingBar);
        void Changed(string song) { if (song == _track?.Id) Load(); }
        this.While(() => model.Lyrics.Changed += Changed, () => model.Lyrics.Changed -= Changed);
        this.OnPlayer(() =>
        {
            if (model.Player.Current is not { } track || track.Id == _track?.Id) return;
            (_track, _failed, _timing) = (track, null, false);
            Load();
        }, nameof(PlayerController.Current));
    }

    /// <summary>A fade at each edge: lines dissolve instead of showing cut letters.</summary>
    internal static void FadeEdges(Control view) => view.OpacityMask = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = { new(Colors.Transparent, 0), new(Colors.Black, 0.11), new(Colors.Black, 0.92), new(Colors.Transparent, 1) },
    };

    /// <summary>"Lyrics from LRCLIB", or the service's own line as it stands.</summary>
    internal static Control? Credit(Lyrics lyrics) => lyrics.Source is not { } source ? null
        : Ui.Text(source.StartsWith("source", StringComparison.OrdinalIgnoreCase) ? source : L.F("Lyrics from %@", source), Style.Footnote, Look.White(0.5), lines: 2).Pad(0, 12, 0, 0);

    private async void Load()
    {
        if (_track is not { } track) return;
        _accent = ArtworkPalette.Cached(track.Artwork)?.Accent ?? Colors.White;
        Write();
        if (!_model.Lyrics.Knows(track))
        {
            _failed = null;
            try { await _model.Lyrics.LoadAsync(track); }
            catch (Exception e)
            {
                if (_track?.Id != track.Id) return;
                _failed = AppModel.Describe(e);
            }
            if (_track?.Id != track.Id) return;
            Write();
        }
        if (_model.Lyrics.Cached(track) is { Lines.Count: > 0 } found) _ = _model.Lyrics.TranslateAsync(track, found);
        if (_accent == Colors.White && await ArtworkPalette.LoadAsync(track.Artwork) is { } palette && _track?.Id == track.Id)
        {
            _accent = palette.Accent;
            if (_drawn is { Look: "karaoke" or "glow" }) _drawn = null;
            Write();
        }
    }

    private void Write()
    {
        if (_track is not { } track) return;
        if (_model.Lyrics.Cached(track) is not { Lines.Count: > 0 } found)
        {
            (_drawn, _timing) = (null, false);
            var searching = !_model.Lyrics.Knows(track) && _failed is null;
            _lines.Children.Clear();
            _lines.Children.Add(searching ? new Spinner { Width = 30, Height = 30, Foreground = Look.White(0.7) }.Center()
                : Nothing(_failed is null ? L.T("No Lyrics") : L.T("Lyrics Unavailable"), _failed ?? L.T("Lyrics aren't available for this song.")));
            WriteNotice(track, null);
            WriteButtons(track, searching ? null : new(new Lyrics([]), null));
            WriteTiming(track);
            return;
        }
        var shown = _model.Lyrics.Shown(track, found);
        var style = LyricsStyles.Shown(_model.Settings.LyricsStyle);
        // Moving the lyrics needs lines to tap.
        var look = !shown.Lyrics.IsSynced ? "plain" : _model.Settings.Karaoke && !_timing ? "karaoke" : style;
        if (_drawn is { } drawn && drawn.Song == track.Id && drawn.Look == look && look != "karaoke" && SameWords(drawn.Shown, shown))
        {
            if (_lines.Children is [SyncedLyrics synced]) synced.Lyrics = shown.Lyrics;
        }
        else
        {
            _lines.Children.Clear();
            _lines.Children.Add(look switch { "plain" => Plain(shown), "karaoke" => new KaraokeLyrics(shown, _accent), _ => new SyncedLyrics(shown, style, _accent) });
        }
        _drawn = (track.Id, look, shown);
        if (_lines.Children is [SyncedLyrics lines]) lines.SungNow = _timing ? time => _model.Lyrics.Sync(track, time, _model.Player.ExactTime) : null;
        WriteNotice(track, shown);
        WriteButtons(track, shown);
        WriteTiming(track);
    }

    private static bool SameWords(ShownLyrics a, ShownLyrics b) =>
        a.Lyrics.Lines.Select(l => l.Text).SequenceEqual(b.Lyrics.Lines.Select(l => l.Text)) && (a.Below is null == b.Below is null) && (a.Below ?? []).SequenceEqual(b.Below ?? []);

    private static Control Nothing(string title, string text) => Ui.Column(8, Ui.Icon("quote.bubble", 44, Look.White(0.5)).Center(), Ui.Text(title, Style.Title3, Brushes.White, FontWeight.Bold).Centered(),
        Ui.Text(text, Style.Subheadline, Look.White(0.7), lines: 4).Centered()).At(HorizontalAlignment.Center).Pad(56, 0, 56, 60);

    private static Control Plain(ShownLyrics shown)
    {
        var column = new Stack { Spacing = 14, Margin = new Thickness(24, 56, 60, 60) };
        for (var i = 0; i < shown.Lyrics.Lines.Count; i++)
            column.Children.Add(Ui.Column(2, Ui.Text(shown.Lyrics.Lines[i].Text, Style.Title3, Look.White(0.85), FontWeight.SemiBold, 0),
                shown.Below?[i] is { } below ? Ui.Text(below, Style.Subheadline, Look.White(0.7), FontWeight.Medium, 0) : null));
        if (Credit(shown.Lyrics) is { } credit) column.Children.Add(credit);
        var scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = column };
        FadeEdges(scroll);
        return scroll;
    }
}
