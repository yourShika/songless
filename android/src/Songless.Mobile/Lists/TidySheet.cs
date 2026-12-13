using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Lists;

/// <summary>Clean Up: everything <see cref="PlaylistTidy"/> found in a Songless playlist, as a list with checks; the button
/// says what it does (TidyView.swift).</summary>
public sealed class TidySheet : FormSheet
{
    private readonly Mix _mix;
    private PlaylistTidy? _tidy;
    private readonly CancellationTokenSource _gone = new();
    private readonly TextBlock _count = Ui.Text("", Style.Subheadline, weight: FontWeight.SemiBold, lines: 2).Centered();
    private readonly Press _button;
    private readonly Control _bar;
    private readonly List<Action> _states = [];

    public TidySheet(Mix mix)
    {
        _mix = mix;
        _button = new Press { Shrink = 0.97, OnTap = Apply, Child = Ui.Rounded(Ui.Text(L.T("Clean Up"), Style.Headline, Design.Look.OnAccent).Center(), Design.Look.Accent, 25).Frame(height: 50) }.Named(L.T("Clean Up"));
        _bar = new Border { Background = Design.Look.Sheet, Margin = new Thickness(0, 0, 0, -60), Padding = new Thickness(20, 12, 20, 72), Child = Ui.Column(8, _count, _button) };
        Look();
    }

    protected override string Title => L.F("Clean Up “%@”", _mix.Title);
    protected override string DoneText => "";
    protected override double BottomRoom => 130;

    private async void Look()
    {
        try { _tidy = await PlaylistTidy.LookAsync(_mix); }
        catch (Exception e) { Model.Report(e); return; }
        Write();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _gone.Cancel();
    }

    protected override void Fill(Stack into)
    {
        _states.Clear();
        if (_tidy is not { } tidy)
        {
            into.Children.Add(new Spinner { Width = 30, Height = 30 }.Center().Pad(0, 120, 0, 0));
            return;
        }
        if (tidy.Songs.Count == 0)
        {
            into.Children.Add(Parts.Unavailable(L.T("Clean Up"), "checkmark.circle", L.T("Nothing to clean up: no song is there twice, and all of them can be played.")).Pad(20, 90, 20, 0));
            return;
        }
        into.Children.Add(Ui.Text(L.T("Checked songs are taken out or replaced when you press the button below, not before."), Style.Subheadline, Design.Look.Secondary, lines: 5).Pad(16, 0, 16, 22));
        Part(PlaylistTidy.Kind.Duplicate, "The Same Song Twice", "One of each stays: one that plays, is downloaded or liked, else the first.");
        Part(PlaylistTidy.Kind.Version, "Different Versions", "The same song live, as a remix or in another length. Check what you don't need.");
        Part(PlaylistTidy.Kind.Unplayable, "Can't Be Played", "The service no longer has these songs, or has no audio for them.");
        if (_bar.Parent is null) Float(_bar);
        Tell();

        void Part(PlaylistTidy.Kind kind, string title, string detail)
        {
            var songs = tidy.Songs.Where(s => s.Kind == kind).ToList();
            if (songs.Count == 0) return;
            into.Children.Add(Ui.Row(6, Ui.Text(L.T(title), Style.Headline, Design.Look.Secondary), Ui.Text(songs.Select(s => s.Group).Distinct().Count().ToString(), Style.Headline, Design.Look.Tertiary)).Pad(16, 0, 16, 8));
            var card = new Stack();
            if (kind == PlaylistTidy.Kind.Unplayable)
            {
                if (tidy.IsSearching) card.Children.Add(Ui.Row(10, new Spinner { Width = 18, Height = 18 }, Ui.Text(L.T("Looking for replacements…"), Style.Body, Design.Look.Secondary)).Pad(16, 14, 16, 14));
                else if (songs.Any(s => PlaylistTidy.IsSearchable(s) && !s.HasNone)) card.Children.Add(Forms.Button(L.T("Look for Replacements"), Search, "magnifyingglass"));
            }
            for (var i = 0; i < songs.Count; i++)
            {
                // Rows of one group stand together.
                if (card.Children.Count > 0 && (i == 0 || songs[i].Group != songs[i - 1].Group || kind == PlaylistTidy.Kind.Unplayable)) card.Children.Add(Ui.Divider(16, 16));
                card.Children.Add(Row(tidy, songs[i]));
            }
            into.Children.Add(new Border { Background = Forms.CardColor, CornerRadius = new CornerRadius(26), ClipToBounds = true, Child = card });
            into.Children.Add(Ui.Text(L.T(detail), Style.Footnote, Design.Look.Secondary, lines: 5).Pad(16, 8, 16, 28));
        }
    }

    private Control Row(PlaylistTidy tidy, PlaylistTidy.Song song)
    {
        var mark = Forms.Check(song.IsChecked);
        var state = Ui.Text("", Style.Caption, Design.Look.Secondary, lines: 2);
        state.TextAlignment = TextAlignment.Right;
        state.MaxWidth = 96;
        void Show()
        {
            mark.Icon = song.IsChecked ? "checkmark.circle.fill" : "circle";
            mark.Foreground = song.IsChecked ? Design.Look.Accent : Design.Look.Secondary;
            var what = L.T(!song.IsChecked ? "stays" : song.Replacement is null ? "goes" : "is replaced");
            state.Text = song.Kind == PlaylistTidy.Kind.Unplayable || song.Note.Length == 0 ? what : song.Note + "\n" + what;
        }
        Show();
        _states.Add(Show);
        var column = Ui.Column(0, new Press
        {
            Shrink = 1, Dim = 0.7, Height = Forms.SongHeight, Child = Forms.Song(song.Track, state, mark),
            OnTap = () => { Haptics.Selection(); tidy.Check(song, !song.IsChecked); foreach (var show in _states) show(); Tell(); },
        }.Named(song.Track.DisplayTitle));
        static Control Small(string text) => Ui.Text(text, Style.Caption, Design.Look.Secondary, lines: 4).Pad(50, 0, 16, 8);
        if (song.Kind == PlaylistTidy.Kind.Unplayable && song.Note.Length > 0) column.Children.Add(Small(song.Note));
        if (song.Replacement is { } other)
        {
            column.Children.Add(Small(L.T(song.IsUnsure ? "Perhaps the same song:" : "Replaced with:")));
            column.Children.Add(Forms.Song(other).Pad(34, -6, 0, 4));
        }
        else if (song.HasNone) column.Children.Add(Small(L.T("No replacement found")));
        return column;
    }

    private async void Search()
    {
        var search = _tidy!.SearchAsync(_gone.Token);
        Write();
        try { await search; }
        catch (OperationCanceledException) { return; }
        catch (Exception e) { Model.Report(e); }
        Write();
    }

    /// <summary>"3 songs go, 1 song is replaced"; empty when nothing is checked.</summary>
    private string Counted()
    {
        var parts = new List<string>();
        if (_tidy!.Removals > 0) parts.Add(L.F("%lld songs go", _tidy.Removals));
        if (_tidy.Replacements > 0) parts.Add(L.F("%lld songs are replaced", _tidy.Replacements));
        return string.Join(", ", parts);
    }

    private void Tell()
    {
        var count = Counted();
        _count.Text = count.Length == 0 ? L.T("Nothing is checked.") : count;
        _button.IsEnabled = count.Length > 0 && !_tidy!.IsSearching;
    }

    private void Apply()
    {
        var (said, result) = ($"{_mix.Title}: {Counted()}", _tidy!.Result());
        Close();
        Model.Rearrange(_mix.Id, result, said, "wand.and.sparkles", exactly: true);
    }
}
