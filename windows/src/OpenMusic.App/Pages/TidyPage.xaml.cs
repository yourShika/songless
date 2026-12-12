using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using OpenMusic.App.Services;
using OpenMusic.Core.Library;
using static OpenMusic.App.Pages.PageParts;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Clean Up (iOS: TidyView.swift): everything <see cref="PlaylistTidy"/> found in a Songless playlist as a list with
/// checkboxes; the button at the bottom says what it does. The parameter is the playlist's id.</summary>
public sealed partial class TidyPage : Page
{
    private sealed record Head(string Text, string Detail, bool Searches = false);

    private Guid _mix;
    private PlaylistTidy? _tidy;
    private CancellationTokenSource? _searching;
    private readonly ObservableCollection<object> _items = [];
    private readonly ListView _list;
    private readonly TextBlock _title = Title("");
    private readonly TextBlock _empty = Secondary("");
    private readonly ProgressRing _busy = new() { IsActive = true, Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 16, 0, 0) };
    private readonly Button _apply = new() { Style = Style("AccentButtonStyle"), MinWidth = 140, IsEnabled = false, Content = T("Clean Up") };
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center };

    public TidyPage()
    {
        InitializeComponent();
        var header = new StackPanel();
        header.Children.Add(_title);
        var intro = Secondary(T("Checked songs are taken out or replaced when you press the button below, not before."));
        intro.Margin = new Thickness(0, 4, 0, 8);
        header.Children.Add(intro);
        header.Children.Add(_busy);
        _empty.Visibility = Visibility.Collapsed;
        _empty.Margin = new Thickness(0, 16, 0, 0);
        header.Children.Add(_empty);
        _list = SongRows.Make(T("Clean Up"), "TidySongs", _items, header, Draw);
        AutomationProperties.SetAutomationId(_apply, "TidyApply");
        AutomationProperties.SetAutomationId(_count, "TidyCount");
        AutomationProperties.SetLiveSetting(_count, AutomationLiveSetting.Polite);
        _apply.Click += (_, _) => Apply();
        var cancel = new Button { Content = T("Cancel") };
        cancel.Click += (_, _) => Leave();
        Content = SongRows.WithBar(_list, _apply, cancel, _count);
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is not string text || !Guid.TryParse(text, out _mix) || App.Services.Mixes.Get(_mix) is not { } mix) return;
        _title.Text = F("Clean Up “{0}”", mix.Title);
        _tidy = await PlaylistTidy.LookAsync(mix);
        _busy.Visibility = Visibility.Collapsed;
        Fill();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => _searching?.Cancel();

    private void Fill()
    {
        if (_tidy is not { } tidy) return;
        _items.Clear();
        Add(PlaylistTidy.Kind.Duplicate, T("The Same Song Twice"), T("One of each stays: one that plays, is downloaded or liked, else the first."));
        Add(PlaylistTidy.Kind.Version, T("Different Versions"), T("The same song live, as a remix or in another length. Check what you don't need."));
        Add(PlaylistTidy.Kind.Unplayable, T("Can't Be Played"), T("The service no longer has these songs, or a download failed."), searches: true);
        _empty.Text = T("Nothing to clean up: no song is there twice, and all of them can be played.");
        _empty.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DrawBar();

        void Add(PlaylistTidy.Kind kind, string title, string detail, bool searches = false)
        {
            var songs = tidy.Songs.Where(s => s.Kind == kind).ToList();
            if (songs.Count == 0) return;
            _items.Add(new Head($"{title} ({(kind == PlaylistTidy.Kind.Unplayable ? songs.Count : songs.DistinctBy(s => s.Group).Count())})", detail, searches));
            foreach (var song in songs) _items.Add(song);
        }
    }

    private UIElement? Draw(object item) => item switch
    {
        Head head => DrawHead(head),
        PlaylistTidy.Song song => DrawSong(song),
        _ => null,
    };

    private StackPanel DrawHead(Head head)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 20, 0, 4), Spacing = 4 };
        var title = new TextBlock { Text = head.Text, Style = Style("SubtitleTextBlockStyle") };
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        panel.Children.Add(title);
        panel.Children.Add(Secondary(head.Detail));
        if (!head.Searches || _tidy is not { } tidy) return panel;
        if (tidy.IsSearching)
            panel.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0),
                Children = { new ProgressRing { IsActive = true, Width = 16, Height = 16 }, Secondary(T("Looking for replacements…")) },
            });
        else if (tidy.Songs.Any(s => s.Kind == PlaylistTidy.Kind.Unplayable && s.Replacement is null && !s.HasNone))
        {
            var search = SongRows.Button("\uE721", T("Look for Replacements"), "TidySearch", () => _ = SearchAsync());
            search.Margin = new Thickness(0, 4, 0, 0);
            panel.Children.Add(search);
        }
        return panel;
    }

    private Grid DrawSong(PlaylistTidy.Song song)
    {
        // A new group keeps its distance from the one before.
        var at = _items.IndexOf(song);
        var first = at > 0 && _items[at - 1] is PlaylistTidy.Song before && before.Group != song.Group && song.Kind != PlaylistTidy.Kind.Unplayable;
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 4 };
        texts.Children.Add(ConvertParts.SongLine(song.Track, null, null));
        if (song.Replacement is { } other)
        {
            var line = ConvertParts.SongLine(other, song.Track, null);
            line.Margin = new Thickness(0, 4, 0, 0);
            texts.Children.Add(Small(T(song.IsUnsure ? "Perhaps the same song:" : "Replaced with:")));
            texts.Children.Add(line);
        }
        else if (song.HasNone) texts.Children.Add(Small(T("No replacement found")));
        var state = Small("");
        state.VerticalAlignment = VerticalAlignment.Center;
        void Say() => state.Text = string.Join(" · ", new[] { song.Note, song.IsChecked ? T(song.Replacement is null ? "goes" : "is replaced") : T("stays") }.Where(t => t.Length > 0));
        Say();
        var box = new CheckBox { IsChecked = song.IsChecked, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, $"{song.Track.DisplayTitle}, {song.Track.ArtistLine}, {T(song.Replacement is null ? "Remove" : "Replace")}");
        box.Click += (_, _) =>
        {
            _tidy!.Check(song, box.IsChecked == true);
            Say();
            DrawBar();
        };
        var front = new StackPanel { Orientation = Orientation.Horizontal, Children = { box, ConvertParts.Cover(song.Track, 40) } };
        var row = ConvertParts.Row(front, texts, state);
        if (first) row.Margin = new Thickness(0, 12, 0, 0);
        return row;

        static TextBlock Small(string text) => new() { Text = text, Style = Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap, MaxWidth = 280, HorizontalAlignment = HorizontalAlignment.Left };
    }

    private void DrawBar()
    {
        if (_tidy is not { } tidy) return;
        var (removals, replacements) = (tidy.Removals, tidy.Replacements);
        var parts = new List<string>();
        if (removals > 0) parts.Add(removals == 1 ? T("1 song goes") : F("{0} songs go", removals));
        if (replacements > 0) parts.Add(replacements == 1 ? T("1 song is replaced") : F("{0} songs are replaced", replacements));
        _count.Text = parts.Count > 0 ? string.Join(", ", parts) : tidy.Songs.Count > 0 ? T("Nothing is checked.") : "";
        _apply.IsEnabled = parts.Count > 0 && !tidy.IsSearching;
    }

    internal async Task SearchAsync()
    {
        if (_tidy is not { } tidy || tidy.IsSearching) return;
        using var stop = _searching = new CancellationTokenSource();
        var search = tidy.SearchAsync(stop.Token);
        Fill();
        try
        {
            await search;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception e)
        {
            ShellPage.Current.ShowNotice(ViewModels.PageViewModel.Friendly(e), InfoBarSeverity.Warning);
        }
        finally
        {
            _searching = null;
        }
        Fill();
    }

    internal void Apply()
    {
        if (_tidy is not { } tidy || App.Services.Mixes.Get(_mix) is not { } mix) return;
        MediaMenus.Rearrange(mix, tidy.Result(), T("Clean Up"), $"{mix.Title}: {_count.Text}", exactly: true);
        Leave();
    }

    private void Leave()
    {
        if (Frame.CanGoBack) Frame.GoBack();
        else ShellPage.Current.Navigate("library");
    }
}
