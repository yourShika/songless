using System.Collections.ObjectModel;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using static OpenMusic.App.Pages.PageParts;

namespace OpenMusic.App.Pages;

/// <summary>
/// A Songless playlist: a cover mosaic, its name, which services its songs come from, Play and Shuffle, and its songs
/// (each plays through its own service). Songs are added here with Add Songs, or from any song's menu (Add to Playlist).
/// </summary>
public sealed partial class MixPage : Page, IFindable
{
    private readonly TrackList _list = new();
    private readonly Grid _header = new() { ColumnSpacing = 28, Padding = new Thickness(8, 28, 8, 20) };
    private Mix? _mix;
    /// <summary>Navigated to, and not looked at yet (<see cref="Opened"/>).</summary>
    private bool _isNew;

    public Guid MixId => _mix?.Id ?? Guid.Empty;

    public MixPage()
    {
        InitializeComponent();
        OpenMusic.App.Services.Strings.Localize(this);
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _header.ColumnDefinitions.Add(new ColumnDefinition());
        _header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _list.Header = _header;
        _list.Filterable = true;
        _list.Sortable = true;
        _list.Padding = new Thickness(28, 0, 28, 24);
        Content = _list;
        Loaded += (_, _) =>
        {
            App.Services.Mixes.Changed += Reload;
            App.Services.Smart.Changed += Redraw;
            App.Services.Links.Changed += Redraw;
            // What came before the page listened. Only now may a playlist be filled or looked at: it can be done in no time.
            Reload();
            if (!_isNew || _mix is not { } mix) return;
            _isNew = false;
            Opened(mix);
        };
        Unloaded += (_, _) =>
        {
            App.Services.Mixes.Changed -= Reload;
            App.Services.Smart.Changed -= Redraw;
            App.Services.Links.Changed -= Redraw;
        };
    }

    /// <summary>It became smart or normal, or its rules changed.</summary>
    private void Redraw()
    {
        if (_mix is null) return;
        _list.Mix = _mix.Id;
        DrawHeader();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is string id && Guid.TryParse(id, out var guid)) _mix = App.Services.Mixes.Get(guid);
        Draw();
        _isNew = true;
    }

    public bool Find() => _list.FocusFilter();

    /// <summary>Some playlist changed. Only when it's this one the header is drawn again, and only the rows that differ
    /// change: the place in the list and the selection stay.</summary>
    private void Reload()
    {
        if (_mix is not { } before) return;
        _mix = App.Services.Mixes.Get(before.Id);
        if (_mix is not { } mix)
        {
            ShellPage.Current.Navigate("library");
            return;
        }
        if (ReferenceEquals(mix, before)) return;
        if (_list.Rows is not ObservableCollection<TrackRow> rows)
        {
            Draw();
            return;
        }
        DrawHeader();
        ListSync.Apply(rows, mix.Tracks, r => r.Track.Id, t => t.Id, PlaylistViewModel.SameSong, Row);
    }

    private static TrackRow Row(OpenMusic.Core.Track track, int index) => new(track, index) { ShowArtist = true };

    private void Draw()
    {
        DrawHeader();
        _list.Mix = _mix?.Id;
        _list.Rows = _mix is { } mix ? new ObservableCollection<TrackRow>(mix.Tracks.Select(Row)) : [];
    }

    private void DrawHeader()
    {
        _header.Children.Clear();
        if (_mix is not { } mix)
        {
            _header.Children.Add(Secondary(Strings.Get("Mix_Missing", "This playlist isn't here anymore.")));
            return;
        }
        var cover = MixCover(mix, 232);
        _header.Children.Add(cover);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Spacing = 4 };
        Grid.SetColumn(text, 1);
        text.Children.Add(new TextBlock
        {
            Text = MediaMenus.KindOf(mix),
            Style = Style("OpenMusicSecondaryCaptionStyle"),
        });
        text.Children.Add(new TextBlock { Text = mix.Title, Style = Style("TitleLargeTextBlockStyle"), TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
        var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (mix.Tracks.Count > 0 || mix.Pinned is not null) meta.Children.Add(MixMarks(mix, 14)); // win-n-data: with a pin when pinned
        var total = mix.Tracks.Sum(t => t.Duration ?? 0);
        meta.Children.Add(new TextBlock { Text = Format.Songs(mix.Tracks.Count, total), Style = Style("CaptionTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center });
        text.Children.Add(meta);
        // win-n-data: its description (Edit Details).
        if (!string.IsNullOrWhiteSpace(mix.About))
            text.Children.Add(new TextBlock { Text = mix.About, Style = Style("SecondaryBodyTextStyle"), TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left });

        AddRules(text, mix);
        AddLink(text, mix);

        var buttons = new FlowPanel { Spacing = 8, LineSpacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        Button Action(string glyph, string label, Action run, bool accent = false)
        {
            var b = new Button
            {
                MinWidth = 112,
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new FontIcon { Glyph = glyph, FontSize = 14 }, new TextBlock { Text = label } } },
            };
            if (accent) b.Style = Style("AccentButtonStyle");
            b.IsEnabled = mix.Tracks.Count > 0;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, label);
            b.Click += (_, _) => run();
            return b;
        }
        var player = App.Services.Player;
        buttons.Children.Add(Action("", Strings.Get("Play", "Play"), () => player.Play(_list.SortedTracks ?? mix.Tracks.ToList(), shuffled: false, context: mix.Context), accent: true));
        buttons.Children.Add(Action("", Strings.Get("Shuffle", "Shuffle"), () => player.Play(mix.Tracks.ToList(), shuffled: true, context: mix.Context)));
        var takes = MediaMenus.TakesSongs(mix.Id);
        if (takes && mix.Tracks.Count > 0)
        {
            var add = Action("\uE710", Strings.T("Add Songs"), () => _ = AddSongsDialog.ShowAsync(mix.Id));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(add, "MixAddSongs");
            buttons.Children.Add(add);
        }
        // win-flow: the playlist's Flow switch.
        _list.Context = mix.Context;
        buttons.Children.Add(FlowToggle.Make(_list, () => mix.Context));
        var more = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 } };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(more, Strings.Get("More", "More"));
        more.Click += (_, _) => MediaMenus.ForMix(mix).ShowAt(more);
        buttons.Children.Add(more);
        text.Children.Add(buttons);
        text.Children.Add(new CollectionDownloadRow(OpenMusic.Core.Library.KeptCollection.Of(mix), () => mix.Tracks.ToList(),
            () => Task.FromResult<IReadOnlyList<OpenMusic.Core.Track>?>(mix.Tracks.ToList())));
        _header.Children.Add(text);

        if (mix.Tracks.Count > 0 || !takes) return;
        // Empty: what to do about it, with the button that does it.
        var empty = EmptyState(Strings.T("No Songs Yet"), Strings.T("Add songs from YouTube Music, Spotify or SoundCloud with “Add to Playlist” in any song's menu."), 32);
        var first = SongRows.Button("\uE710", Strings.T("Add Songs"), "MixAddSongs", () => _ = AddSongsDialog.ShowAsync(mix.Id), accent: true);
        first.Margin = new Thickness(0, 8, 0, 0);
        first.Padding = new Thickness(20, 10, 20, 11);
        empty.Children.Add(first);
        Grid.SetRow(empty, 1);
        Grid.SetColumnSpan(empty, 2);
        _header.Children.Add(empty);
    }
}
