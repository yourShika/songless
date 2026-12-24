using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Windows.ApplicationModel.DataTransfer;
using static OpenMusic.App.Services.Strings;
using Format = OpenMusic.App.ViewModels.Format;

namespace OpenMusic.App.Pages;

/// <summary>Change Match…: which service's song a file of the listener's is. On top what counts now, below what Songless found
/// before (without asking anyone again), a search on the services and a link from the clipboard. A pick counts at once; the
/// window stays open, so it can be seen and changed again.</summary>
internal sealed class OwnMatchDialog
{
    private const int MostRows = 25;

    internal static OwnMatchDialog? Current { get; private set; }

    private static AppServices S => App.Services;
    private static OwnFiles Own => App.Services.Own;

    private readonly string _id;
    private readonly Track _song;
    private readonly StackPanel _now = new() { Spacing = 4 };
    private readonly TextBox _find = new();
    private readonly StackPanel _list = new() { Spacing = 2 };
    private readonly CancellationTokenSource _closed = new();
    private CancellationTokenSource? _asking;
    private IReadOnlyList<Track> _shown = [];

    private OwnMatchDialog(Track song)
    {
        (_id, _song) = (song.Id, song);
        AutomationProperties.SetLiveSetting(_now, AutomationLiveSetting.Polite);
        _find.Text = string.Join(' ', new[] { song.Artists.FirstOrDefault()?.Name, song.Title }.Where(t => !string.IsNullOrWhiteSpace(t)));
        AutomationProperties.SetName(_find, T("Search"));
        AutomationProperties.SetAutomationId(_find, "OwnMatchFind");
        _find.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            _ = AskAsync();
        };
    }

    public static async Task ShowAsync(Track track)
    {
        // One of a playlist whose file never was on this PC has no entry here, and a match all the same.
        var song = Own.Library.Song(track.Id);
        track = song?.Track ?? track;
        var match = new OwnMatchDialog(track);
        var search = new Button { Content = new FontIcon { Glyph = "\uE721", FontSize = 14 }, Height = 32 };
        AutomationProperties.SetName(search, T("Search"));
        AutomationProperties.SetAutomationId(search, "OwnMatchSearch");
        ToolTipService.SetToolTip(search, T("Search"));
        search.Click += (_, _) => _ = match.AskAsync();
        var paste = new Button { Content = T("Paste Link"), Height = 32 };
        AutomationProperties.SetAutomationId(paste, "OwnMatchPaste");
        paste.Click += (_, _) => _ = match.PasteAsync();
        var bar = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = GridLength.Auto } }, Children = { match._find, search, paste } };
        Grid.SetColumn(search, 1);
        Grid.SetColumn(paste, 2);
        var file = new TextBlock { Text = string.Join(" · ", new[] { track.DisplayTitle, track.ArtistLine, Format.Time(track.Duration) }.Where(t => t.Length > 0)), Style = Ui.Style("OpenMusicSecondaryTextStyle"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, -8, 0, 0) };
        var scroll = new ScrollViewer { Content = match._list, Padding = new Thickness(0, 0, 14, 0), Margin = new Thickness(0, 0, -14, 0) };
        var body = new Grid
        {
            RowSpacing = 12, Width = Math.Clamp(ShellPage.Current.ActualWidth - 100, 280, 560), Height = Math.Clamp(ShellPage.Current.ActualHeight - 240, 220, 540),
            RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = GridLength.Auto }, new RowDefinition() },
            Children = { file, match._now, bar, scroll },
        };
        Grid.SetRow(match._now, 1);
        Grid.SetRow(bar, 2);
        Grid.SetRow(scroll, 3);
        var dialog = new ContentDialog { Title = T("Match"), Content = body, CloseButtonText = T("Done"), DefaultButton = ContentDialogButton.None };
        AutomationProperties.SetAutomationId(dialog, "OwnMatch");
        dialog.Resources["ContentDialogMaxWidth"] = 660.0;
        Current = match;
        Own.Changed += match.DrawNow;
        match.DrawNow();
        match.Draw([.. (song?.Maybe ?? []).Select(m => m.Track).OfType<Track>()], known: true);
        try { await Dialogs.ShowAsync(dialog); }
        finally
        {
            Own.Changed -= match.DrawNow;
            match._closed.Cancel();
            if (Current == match) Current = null;
        }
    }

    // MARK: What counts now

    private string _drawn = "";

    private void DrawNow()
    {
        var song = Own.Library.Song(_id);
        var link = Own.Links.Of(song?.Track ?? _song);
        var drawn = $"{link}|{song?.Names}|{song?.Looked}|{_isSearching}";
        if (drawn == _drawn) return;
        _drawn = drawn;
        _now.Children.Clear();
        var actions = new FlowPanel { Spacing = 8, LineSpacing = 8 };
        if (link?.Song is { } match)
        {
            _now.Children.Add(new Border { Style = Ui.Style("OpenMusicCardStyle"), Padding = new Thickness(8, 6, 8, 6), Child = Line(match, OwnFiles.HowMatched(link)) });
            actions.Children.Add(Action(T("Remove Match"), "OwnMatchRemove", () => Choose(null)));
        }
        else
            _now.Children.Add(new TextBlock
            {
                Text = _isSearching ? T("Loading") : link is { ByHand: true } ? $"{T("None")} · {T("Chosen by you")}" : song?.Looked is not null ? T("Nothing found") : T("Not searched yet"),
                Style = Ui.Style("OpenMusicSecondaryTextStyle"), Margin = new Thickness(0, 0, 0, 2),
            });
        if (link is { ByHand: true } || link is null && song is not null) actions.Children.Add(Action(T("Match Automatically"), "OwnMatchAuto", () => _ = AgainAsync()));
        // The file has no names of its own: those of its match, when the listener wants them.
        if (link?.Song is { } named && song is { IsGuessed: true, Names: null })
            actions.Children.Add(Action(T("Use Title and Artist from There"), "OwnMatchNames", () => Own.Library.SetNames(_id, new OwnNamesTaken(named.Title, [.. named.Artists.Select(a => a.Name)]))));
        if (song?.Names is not null) actions.Children.Add(Action(T("Use the Names from the File"), "OwnMatchFileNames", () => Own.Library.SetNames(_id, null)));
        if (actions.Children.Count > 0) _now.Children.Add(actions);
        if (!Own.LooksUp) _now.Children.Add(new TextBlock { Text = T("Look Up Online is off, so Songless doesn't search by itself."), Style = Ui.Style("OpenMusicSecondaryCaptionStyle") });
    }

    private static Button Action(string text, string id, Action run)
    {
        var button = new Button { Content = text };
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) => run();
        return button;
    }

    private void Choose(Track? match)
    {
        Own.Choose(_id, match);
        DrawNow();
        foreach (var mark in _marks) mark();
    }

    private bool _isSearching;

    private async Task AgainAsync()
    {
        if (_isSearching) return;
        _isSearching = true;
        DrawNow();
        try
        {
            if (await Own.MatchAgainAsync(_id) is { Maybe.Count: > 0 } answer && !_closed.IsCancellationRequested) Draw(answer.Maybe, known: true);
        }
        catch (Exception e)
        {
            Log.Info($"match: couldn't look for it ({e.GetType().Name})");
        }
        finally
        {
            _isSearching = false;
            if (!_closed.IsCancellationRequested) DrawNow();
        }
    }

    // MARK: Candidates

    private readonly List<Action> _marks = [];

    /// <param name="known">From before: nothing found there is no news.</param>
    private void Draw(IReadOnlyList<Track> tracks, bool known = false)
    {
        _shown = tracks;
        _marks.Clear();
        _list.Children.Clear();
        if (tracks.Count == 0 && !known) Hint(T("No songs found."));
        foreach (var track in tracks.Take(MostRows))
        {
            var mark = new FontIcon { FontSize = 16, VerticalAlignment = VerticalAlignment.Center };
            var content = Line(track, null);
            Grid.SetColumn(mark, 2);
            content.Children.Add(mark);
            var row = new Button
            {
                Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 6, 8, 6),
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
            };
            AutomationProperties.SetAutomationId(row, "OwnMatch-" + track.Id);
            row.Click += (_, _) => Choose(track);
            _marks.Add(() =>
            {
                var isChosen = Own.MatchOf(_song)?.Id == track.Id;
                mark.Glyph = isChosen ? "\uE73E" : "";
                mark.Foreground = Appearance.ThemeBrush("AccentTextFillColorPrimaryBrush");
                var said = string.Join(", ", new[] { track.DisplayTitle, track.ArtistLine, track.Provider.DisplayName(), Format.Time(track.Duration), isChosen ? T("Match") : "" }.Where(t => t.Length > 0));
                AutomationProperties.SetName(row, said);
            });
            _list.Children.Add(row);
        }
        foreach (var mark in _marks) mark();
    }

    /// <summary>Cover, title, and below it the service, the artist and the length.</summary>
    private static Grid Line(Track track, string? note)
    {
        var line = string.Join(" · ", new[] { track.ArtistLine, Format.Time(track.Duration), note }.Where(t => !string.IsNullOrEmpty(t)));
        var below = new Grid { ColumnSpacing = 6, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() } };
        var service = BrandMarks.For(track.Provider, 11);
        ToolTipService.SetToolTip(service, track.Provider.DisplayName());
        below.Children.Add(service);
        var about = new TextBlock { Text = line, Style = Ui.Style("CardSubtitleTextStyle"), TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(about, 1);
        below.Children.Add(about);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = track.DisplayTitle, TextTrimming = TextTrimming.CharacterEllipsis }, below } };
        Grid.SetColumn(names, 1);
        return new Grid
        {
            ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } },
            Children = { new ArtworkView { Width = 40, Height = 40, CornerRadius = new CornerRadius(4), Source = track.Artwork?.Url(80), Pixels = 64 }, names },
        };
    }

    private void Hint(string text) => _list.Children.Add(new TextBlock { Text = text, Style = Ui.Style("OpenMusicSecondaryTextStyle"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 4, 8, 4) });

    private CancellationToken Begin()
    {
        _asking?.Cancel();
        _asking = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        _marks.Clear();
        _list.Children.Clear();
        _list.Children.Add(new ProgressRing { IsActive = true, Width = 28, Height = 28, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 12) });
        return _asking.Token;
    }

    private void Failed(string text)
    {
        _list.Children.Clear();
        Hint(text);
    }

    internal async Task AskAsync()
    {
        var words = _find.Text.Trim();
        if (words.Length == 0) return;
        // A link typed or pasted into the box is one, too.
        if (ServiceLink.Find(words) is { } link)
        {
            await OpenAsync(link);
            return;
        }
        var ct = Begin();
        try
        {
            var found = await Own.SearchAsync(words, _song, ct);
            if (!ct.IsCancellationRequested) Draw(found);
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        catch (Exception e)
        {
            Log.Info($"match: a search failed ({e.GetType().Name})");
            Failed(PageViewModel.Friendly(e));
        }
    }

    private async Task PasteAsync()
    {
        string? text = null;
        try
        {
            if (Clipboard.GetContent() is { } content && content.Contains(StandardDataFormats.Text)) text = await content.GetTextAsync();
        }
        catch (Exception e)
        {
            Log.Info($"match: clipboard ({e.GetType().Name})");
        }
        if (text is null || ServiceLink.Find(text) is not { } link)
        {
            Begin();
            Failed(T("This link doesn't lead to music Songless can open."));
            return;
        }
        await OpenAsync(link);
    }

    /// <summary>The song a link leads to, to pick it.</summary>
    internal async Task OpenAsync(ServiceLink link)
    {
        var ct = Begin();
        try
        {
            var song = await ShellPage.Current.SongOfAsync(link);
            if (ct.IsCancellationRequested) return;
            if (song is null) Failed(T("This link doesn't lead to music Songless can open."));
            else Draw([song]);
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        catch (Exception e)
        {
            Log.Info($"match: a link failed ({e.GetType().Name})");
            Failed(e is ProviderException { Kind: ProviderErrorKind.NotFound } ? T("This link doesn't lead to music Songless can open.") : PageViewModel.Friendly(e));
        }
    }

    /// <summary>Self-test: a search for other words.</summary>
    internal Task AskAsync(string words)
    {
        if (words.Length > 0) _find.Text = words;
        return AskAsync();
    }

    /// <summary>Self-test: what is on the list, and the pick of one of it.</summary>
    internal string Pick(int n)
    {
        if (n >= 0 && n < _shown.Count) Choose(_shown[n]);
        return $"{_shown.Count} candidates, match {(Own.MatchOf(_song) is { } m ? m.Provider.RawValue() : "none")}";
    }
}
