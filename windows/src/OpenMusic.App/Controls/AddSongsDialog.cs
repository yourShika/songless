using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>
/// "Add Songs" on a Songless playlist (iOS <c>AddSongsSheet</c>): search in your own music and on the services, or pick
/// from what played lately and your liked songs. Each row's plus turns into a check, a second click takes the song out
/// again; the window stays open until Done. Typing asks the services nothing, only Enter or the search button does.
/// </summary>
public sealed class AddSongsDialog
{
    public static AddSongsDialog? Current { get; private set; }

    private static AppServices S => App.Services;

    private readonly Guid _mix;
    private readonly TextBox _find = new();
    private readonly StackPanel _list = new() { Spacing = 2, TabFocusNavigation = Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Once, XYFocusKeyboardNavigation = Microsoft.UI.Xaml.Input.XYFocusKeyboardNavigationMode.Enabled };
    private readonly ScrollViewer _scroll;
    private readonly List<Action> _marks = [];
    /// <summary>Added in this window: clicking the check takes them out again.</summary>
    private readonly HashSet<string> _added = new(StringComparer.Ordinal);
    private DispatcherTimerLite? _typed;
    private IReadOnlyList<Track> _liked = [];
    /// <summary>The first of them as rows.</summary>
    private List<Track> _likedRows = [];
    /// <summary>What the services were asked for last, and what they gave (null: still asking).</summary>
    private string _asked = "";
    private IReadOnlyList<Track>? _found;
    private string? _problem;
    private bool _open = true;

    private string Query => _find.Text.Trim();

    private AddSongsDialog(Guid mix)
    {
        _mix = mix;
        _find.PlaceholderText = T("Find Songs");
        AutomationProperties.SetName(_find, T("Find Songs"));
        AutomationProperties.SetAutomationId(_find, "AddSongsFind");
        AutomationProperties.SetAutomationId(_list, "AddSongsList");
        _scroll = new ScrollViewer { Content = _list, Padding = new Thickness(0, 0, 14, 0), Margin = new Thickness(0, 0, -14, 0) };
        _find.TextChanged += (_, _) =>
        {
            _typed?.Cancel();
            _typed = DispatcherTimerLite.After(TimeSpan.FromMilliseconds(200), Typed);
        };
        _find.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                _ = AskAsync();
            }
            else if (e.Key == Windows.System.VirtualKey.Down && _list.Children.OfType<Button>().FirstOrDefault() is { } first)
            {
                e.Handled = true;
                first.Focus(FocusState.Keyboard);
            }
        };
    }

    public static async Task ShowAsync(Guid mix)
    {
        if (S.Mixes.Get(mix) is not { } playlist) return;
        var add = new AddSongsDialog(mix);
        var body = new Grid
        {
            RowSpacing = 12,
            Width = Math.Clamp(ShellPage.Current.ActualWidth - 100, 280, 520), Height = Math.Clamp(ShellPage.Current.ActualHeight - 260, 200, 520),
            RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = GridLength.Auto }, new RowDefinition() },
        };
        var into = new TextBlock { Text = playlist.Title, Style = Ui.Style("OpenMusicSecondaryTextStyle"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, -8, 0, 0) };
        body.Children.Add(into);
        Grid.SetRow(add._find, 1);
        body.Children.Add(add._find);
        Grid.SetRow(add._scroll, 2);
        body.Children.Add(add._scroll);
        var dialog = new ContentDialog { Title = T("Add Songs"), Content = body, CloseButtonText = T("Done"), DefaultButton = ContentDialogButton.None };
        AutomationProperties.SetAutomationId(dialog, "AddSongs");
        dialog.Resources["ContentDialogMaxWidth"] = 620.0;
        add._find.Loaded += (_, _) => add._find.Focus(FocusState.Programmatic);
        Current = add;
        S.Mixes.Changed += add.Mark;
        add.Draw();
        _ = add.ReadLikedAsync();
        try { await Dialogs.ShowAsync(dialog); }
        finally
        {
            add._open = false;
            add._typed?.Cancel();
            S.Mixes.Changed -= add.Mark;
            if (Current == add) Current = null;
        }
    }

    private async Task ReadLikedAsync()
    {
        // What is known at once, then the rest when it was never read (or not for a day).
        foreach (var read in new[] { false, true })
        {
            var liked = await S.Smart.LikedSongsAsync(read);
            if (!_open) return;
            if (liked.Count == _liked.Count) continue;
            (_liked, _likedRows) = (liked, [.. Liked(liked).Take(60)]);
            Draw();
        }
    }

    private void Typed()
    {
        if (_open) Draw();
    }

    // MARK: The lists

    /// <summary>The chosen songs (never a stand-in), each once.</summary>
    private static List<Track> Unique(IEnumerable<Track> tracks) => [.. tracks.Select(t => t.Chosen()).Where(t => t.IsPlayable).DistinctBy(t => t.Id)];

    /// <summary>The same with a song liked on several services once, as Liked Songs shows it.</summary>
    private static List<Track> Liked(IReadOnlyList<Track> tracks)
    {
        var each = Unique(tracks);
        if (each.All(t => t.Provider == each[0].Provider)) return each;
        return SameSongs.OneRow(each, LibraryViewModel.RowWorth);
    }

    private void Draw()
    {
        _marks.Clear();
        _list.Children.Clear();
        var query = Query;
        if (query.Length == 0)
        {
            var recent = SameSongs.NotAmong([], Unique(S.Player.RecentlyPlayed.Take(60).Select(p => p.Track))).Take(15).ToList();
            Songs(T("Recently Played"), recent);
            Songs(T("Liked Songs"), _likedRows);
            Own();
            if (recent.Count == 0 && _likedRows.Count == 0) Hint(T("Search for songs to add them to this playlist."));
        }
        else
        {
            // Only what is known here.
            var mine = YourMusicResults.Search(query, S.Mixes.Sorted, S.PlayLog.Plays, S.Player.RecentlyPlayed, _liked.Select(MediaItem.Of), own: S.Own.Library.Search(query).Select(s => s.Track));
            Songs(T("Your Music"), [.. Unique(mine.Tracks).Take(30)]);
            Services(query);
        }
        Mark();
    }

    /// <summary>The files added last, and more of them from here: they go into Your Files and into this playlist.</summary>
    private void Own()
    {
        var newest = S.Own.Library.Shown.Reverse().OrderByDescending(s => s.Added).Take(30).Select(s => s.Track).ToList();
        Songs(T("Your Files"), newest);
        if (newest.Count == 0) _list.Children.Add(Heading(T("Your Files")));
        var add = Plain(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 12,
            Children = { new FontIcon { Glyph = "\uE8E5", FontSize = 14 }, new TextBlock { Text = _isAdding ? T("Reading the files…") : T("Add Files…"), TextTrimming = TextTrimming.CharacterEllipsis } },
        }, async () => await AddFilesAsync(await OwnFiles.PickFilesAsync()));
        add.IsEnabled = !_isAdding;
        AutomationProperties.SetAutomationId(add, "AddSongsFiles");
        _list.Children.Add(add);
        if (_said is { } said) Hint(said);
    }

    private bool _isAdding;
    private string? _said;

    internal async Task AddFilesAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || _isAdding) return;
        (_isAdding, _said) = (true, null);
        Draw();
        var ids = new List<string>();
        try
        {
            var report = await S.Own.AddAsync(paths, ids);
            if (report.Refused > 0) _said = F("{0} files not added", Count(report.Refused));
        }
        catch (Exception e)
        {
            Log.Error("add songs: files", e);
        }
        var tracks = ids.Distinct().Select(S.Own.Library.Track).OfType<Track>().ToList();
        if (tracks.Count > 0 && S.Mixes.Get(_mix) is not null)
        {
            _added.UnionWith(tracks.Select(t => t.Id));
            S.Mixes.Add(tracks, _mix);
            MediaMenus.UsedMix(_mix);
        }
        _isAdding = false;
        if (_open) Draw();
    }

    private void Services(string query)
    {
        _list.Children.Add(Heading(T("Search Results")));
        if (_asked != query)
        {
            var ask = Plain(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 12,
                Children = { new FontIcon { Glyph = "", FontSize = 14 }, new TextBlock { Text = F("Search for “{0}” on your services", query), TextTrimming = TextTrimming.CharacterEllipsis } },
            }, () => _ = AskAsync());
            AutomationProperties.SetAutomationId(ask, "AddSongsAsk");
            _list.Children.Add(ask);
        }
        else if (_problem is { } problem)
        {
            Hint(problem);
            var again = new Button { Content = T("Try Again"), Margin = new Thickness(8, 4, 0, 0) };
            AutomationProperties.SetAutomationId(again, "AddSongsAgain");
            again.Click += (_, _) => _ = AskAsync();
            _list.Children.Add(again);
        }
        else if (_found is not { } found) _list.Children.Add(new ProgressRing { IsActive = true, Width = 28, Height = 28, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 12) });
        else if (found.Count == 0) Hint(T("No songs found."));
        else foreach (var track in found) _list.Children.Add(Row(track));
    }

    /// <summary>Asks the services whose music is shown, all at once, and a song several have is one row (as on the phones); one
    /// that fails is left out while another has songs.</summary>
    private async Task AskAsync()
    {
        var query = Query;
        if (query.Length == 0 || (query == _asked && _problem is null)) return;
        (_asked, _found, _problem) = (query, null, null);
        Draw();
        var results = new List<SearchResults>();
        Exception? error = null;
        var asks = ServiceSets.Suggesting(ProviderCapabilities.Search)
            .Select(p => (p.Id, Ask: S.Cache.GetAsync($"search:{p.Id.RawValue()}:{SearchScope.Songs}:{query}", () => p.SearchAsync(query, SearchScope.Songs)))).ToList();
        foreach (var (service, ask) in asks)
        {
            try { results.Add(await ask); }
            catch (Exception e)
            {
                error ??= PageViewModel.From(service, e);
                Log.Info($"add songs: a search failed: {Log.Redact(e.Message)}");
                YouTubePageCheck.TellIf(e);
            }
        }
        if (!_open || _asked != query) return;
        var songs = Unique(SearchMerge.Merge(results).Tracks);
        (_found, _problem) = (songs, songs.Count == 0 && error is not null ? PageViewModel.Friendly(error) : null);
        if (Query == query) Draw();
    }

    private void Songs(string title, List<Track> tracks)
    {
        if (tracks.Count == 0) return;
        _list.Children.Add(Heading(title));
        foreach (var track in tracks) _list.Children.Add(Row(track));
    }

    private TextBlock Heading(string text)
    {
        var heading = new TextBlock { Text = text, Style = Ui.Style("BodyStrongTextBlockStyle"), Margin = new Thickness(8, _list.Children.Count == 0 ? 0 : 14, 0, 4) };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        return heading;
    }

    private void Hint(string text) =>
        _list.Children.Add(new TextBlock { Text = text, Style = Ui.Style("OpenMusicSecondaryTextStyle"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 4, 8, 4) });

    /// <summary>A row that takes clicks, without a button's frame.</summary>
    private static Button Plain(FrameworkElement content, Action run)
    {
        var row = new Button
        {
            Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 6, 8, 6), MinHeight = 40,
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
        };
        row.Click += (_, _) => run();
        return row;
    }

    private Button Row(Track track)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { BrandMarks.For(track.Provider, 11) } };
        line.Children.Add(new TextBlock { Text = track.ArtistLine, Style = Ui.Style("CardSubtitleTextStyle"), VerticalAlignment = VerticalAlignment.Center });
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = track.DisplayTitle, TextTrimming = TextTrimming.CharacterEllipsis }, line } };
        var mark = new FontIcon { FontSize = 18, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(names, 1);
        Grid.SetColumn(mark, 2);
        var content = new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } },
            Children = { new ArtworkView { Width = 40, Height = 40, CornerRadius = new CornerRadius(4), Source = track.Artwork?.Url(80), Pixels = 64 }, names, mark },
        };
        var row = Plain(content, () => Toggle(track));
        AutomationProperties.SetAutomationId(row, "AddSong-" + track.Id);
        _marks.Add(() =>
        {
            var inside = Inside.Contains(track.Id);
            mark.Glyph = inside ? "" : "";
            mark.Foreground = Appearance.ThemeBrush(inside ? "AccentTextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
            var hint = !inside ? T("Adds it to the playlist") : _added.Contains(track.Id) ? T("Takes it out of the playlist again") : T("Already in this playlist");
            AutomationProperties.SetName(row, $"{track.DisplayTitle}, {track.ArtistLine}, {hint}");
            ToolTipService.SetToolTip(row, hint);
        });
        return row;
    }

    // MARK: Adding

    private HashSet<string> Inside { get; set; } = [];

    /// <summary>The rows' plus or check, as the playlist is now.</summary>
    private void Mark()
    {
        Inside = [.. (S.Mixes.Get(_mix)?.Tracks ?? []).Select(t => t.Id)];
        foreach (var mark in _marks) mark();
    }

    private void Toggle(Track track)
    {
        if (!Inside.Contains(track.Id))
        {
            _added.Add(track.Id);
            S.Mixes.Add([track], _mix);
            S.Suggestions.Added([track]);
            MediaMenus.UsedMix(_mix);
        }
        else if (_added.Remove(track.Id)) S.Mixes.Remove(track, _mix);
        Mark();
    }

    // MARK: Self-test

    internal async Task TypeAsync(string text, bool ask)
    {
        _find.Text = text;
        await Task.Delay(400);
        if (ask) await AskAsync();
    }

    internal string Press(int n)
    {
        var rows = _list.Children.OfType<Button>().Where(b => AutomationProperties.GetAutomationId(b).StartsWith("AddSong-", StringComparison.Ordinal)).ToList();
        if (n < rows.Count) ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)new ButtonAutomationPeer(rows[n])).Invoke();
        return $"{rows.Count} songs, {S.Mixes.Get(_mix)?.Tracks.Count} in the playlist";
    }
}
