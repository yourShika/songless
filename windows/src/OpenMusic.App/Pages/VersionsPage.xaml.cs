using System.Collections.ObjectModel;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using static OpenMusic.App.Pages.PageParts;

namespace OpenMusic.App.Pages;

/// <summary>
/// Other Versions (iOS VersionsPage): a song's remixes, live and acoustic takes, sped up and slowed ones, instrumentals and
/// covers from every service, in groups. One search per service when the page opens, another one per service for each kind
/// picked under Look for More. Opened from a song in a Songless playlist, a version can take its place there.
/// </summary>
public sealed partial class VersionsPage : Page, IRefreshable
{
    /// <param name="Mix">The Songless playlist it was opened from.</param>
    internal sealed record Request(Track Song, Guid? Mix);

    private readonly StackPanel _content = new() { Padding = new Thickness(36, 20, 36, 24) };
    private readonly Grid _header = new() { ColumnSpacing = 18 };
    private readonly StackPanel _notes = new() { Spacing = 4, Margin = new Thickness(0, 14, 0, 0) };
    private readonly StackPanel _sections = new() { Spacing = 4 };
    private readonly PlaybackContext _context = new(PlaybackContextKind.Playlist, Strings.T("Other Versions"), "versions");
    private readonly Dictionary<ProviderId, List<Track>> _hits = [];
    private readonly Dictionary<ProviderId, Exception> _failed = [];
    private IReadOnlyList<SongVersions.Section> _shown = [];
    private Request? _request;
    private int _generation, _waiting;

    public VersionsPage()
    {
        InitializeComponent();
        AutomationProperties.SetLiveSetting(_notes, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        _content.Children.Add(_header);
        _content.Children.Add(_notes);
        _content.Children.Add(_sections);
        Content = new ScrollViewer { Content = _content };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is not Request request || request == _request) return;
        _request = request;
        _ = RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        if (_request is null) return;
        _hits.Clear();
        _failed.Clear();
        _shown = [];
        _sections.Children.Clear();
        _waiting = 0;
        _generation++;
        Head();
        await SearchAsync(null);
    }

    private async Task SearchAsync(SongVersions.Group? more)
    {
        if (_request is not { Song: var song }) return;
        var generation = _generation;
        var services = VersionSearch.Services(song);
        _waiting += services.Count;
        Notes();
        await Task.WhenAll(services.Select(async service =>
        {
            try
            {
                var found = await VersionSearch.HitsAsync(service, song, more);
                if (generation != _generation) return;
                _failed.Remove(service.Id);
                if (!_hits.TryGetValue(service.Id, out var hits)) _hits[service.Id] = hits = [];
                hits.AddRange(found);
            }
            catch (Exception e)
            {
                if (generation != _generation) return;
                Log.Info($"versions: {service.Id.DisplayName()}: {Log.Redact(e.Message)}");
                _failed[service.Id] = e;
            }
            _waiting--;
            Draw(services);
        }));
    }

    private void Head()
    {
        var (song, mixId) = (_request!.Song, _request.Mix);
        _header.Children.Clear();
        _header.ColumnDefinitions.Clear();
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _header.ColumnDefinitions.Add(new ColumnDefinition());
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _header.Children.Add(new ArtworkView { Source = song.Artwork?.Url(200), Pixels = 80, Width = 80, Height = 80, CornerRadius = new CornerRadius(8) });
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(Title(Strings.T("Other Versions")));
        titles.Children.Add(Secondary(song.ArtistLine.Length == 0 ? song.DisplayTitle : $"{song.DisplayTitle} – {song.ArtistLine}"));
        if (MediaMenus.ReplacesIn(mixId) is { } mix)
            titles.Children.Add(Secondary(Strings.F("A version's menu can put it in this song's place in “{0}”.", mix.Title)));
        Grid.SetColumn(titles, 1);
        _header.Children.Add(titles);
        var menu = new MenuFlyout();
        foreach (var group in Enum.GetValues<SongVersions.Group>().Where(g => SongVersions.SearchWord(g).Length > 0))
        {
            var item = new MenuFlyoutItem { Text = Name(group) };
            AutomationProperties.SetAutomationId(item, "VersionsMore" + group);
            item.Click += (_, _) => _ = SearchAsync(group);
            menu.Items.Add(item);
        }
        var button = new DropDownButton { Content = Strings.T("Look for More"), Flyout = menu, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(button, "VersionsMore");
        Grid.SetColumn(button, 2);
        _header.Children.Add(button);
    }

    internal static string Name(SongVersions.Group group) => group switch
    {
        SongVersions.Group.Original => Strings.T("Original"),
        SongVersions.Group.Remix => Strings.T("Remixes"),
        SongVersions.Group.Live => Strings.T("Live Versions"),
        SongVersions.Group.Acoustic => Strings.T("Acoustic Versions"),
        SongVersions.Group.Speed => Strings.T("Sped Up and Slowed"),
        SongVersions.Group.Instrumental => Strings.T("Instrumental Versions"),
        SongVersions.Group.Cover => Strings.T("Covers"),
        _ => Strings.T("Demos, Extended Mixes and Radio Edits"),
    };

    private void Draw(IReadOnlyList<IMusicProvider> services)
    {
        var song = _request!.Song;
        _shown = SongVersions.Sections([.. services.Select(s => (IReadOnlyList<Track>)(_hits.GetValueOrDefault(s.Id) ?? []))], song);
        Notes();
        _sections.Children.Clear();
        foreach (var section in _shown)
        {
            _sections.Children.Add(Section(Name(section.Group)));
            var list = new TrackList
            {
                Embedded = true,
                MarksAnywhere = true,
                Context = _context,
                ReplaceRow = MediaMenus.ReplacesIn(_request.Mix) is { } mix ? (Strings.F("Replace in “{0}”", mix.Title), row => MediaMenus.ReplaceInMix(song, row.Track, mix.Id)) : null,
            };
            AutomationProperties.SetAutomationId(list, "Versions" + section.Group);
            list.Rows = new ObservableCollection<TrackRow>(section.Tracks.Select((t, i) => new TrackRow(t, i) { ShowArtist = true, Service = t.Provider }));
            _sections.Children.Add(list);
        }
    }

    /// <summary>What is still asked, what couldn't be, and that nothing was found.</summary>
    private void Notes()
    {
        _notes.Children.Clear();
        if (_waiting > 0)
            _notes.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 10,
                Children = { new ProgressRing { Width = 18, Height = 18, IsActive = true }, Secondary(Strings.T("Looking on your services…")) },
            });
        foreach (var (service, _) in _failed)
        {
            var again = new HyperlinkButton { Content = Strings.T("Try Again"), Padding = new Thickness(4, 2, 4, 2) };
            again.Click += (_, _) => _ = RefreshAsync();
            var line = Secondary(Strings.F("{0} couldn't be asked.", service.DisplayName()));
            line.VerticalAlignment = VerticalAlignment.Center;
            _notes.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { line, again } });
        }
        if (_waiting == 0 && _shown.Count == 0 && _failed.Count == 0)
            _notes.Children.Add(Secondary(Strings.T("No other versions found. Look for More searches for one kind at a time.")));
    }
}
