using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Lists;

/// <summary>"Add Songs" on a Songless playlist: search in your own music and on the services, or pick from what played
/// lately and your liked songs. Each row's plus turns into a check; the sheet stays open until Done (SongPicking.swift).</summary>
public sealed class AddSongsSheet : FormSheet
{
    private readonly Guid _mix;
    private readonly Field _field;
    private readonly Control _search;
    private readonly Stack _list = new();
    private readonly DispatcherTimer _typing;
    /// <summary>What the services are asked for: set with Search, not on every letter.</summary>
    private string _asked = "";
    private IReadOnlyList<Track> _mine = [], _liked = [], _recent = [];
    private IReadOnlyList<Track>? _found;
    private string? _problem;
    private int _ticket;
    /// <summary>Added in this sheet: tapping the check takes them out again.</summary>
    private readonly HashSet<string> _added = [];

    public AddSongsSheet(Guid mix)
    {
        _mix = mix;
        _field = new Field(L.T("Find Songs")) { Padding = new Avalonia.Thickness(42, 11, 40, 11), Height = 46 };
        TextInputOptions.SetReturnKeyType(_field, TextInputReturnKeyType.Search);
        TextInputOptions.SetAutoCapitalization(_field, false);
        var clear = Ui.IconButton("xmark.circle.fill", 19, () => { _field.Text = ""; _field.Focus(); }, Design.Look.Secondary, 44, L.T("Clear")).At(HorizontalAlignment.Right);
        clear.IsVisible = false;
        _search = Ui.Layers(_field, Ui.Icon("magnifyingglass", 18, Design.Look.Secondary).At(HorizontalAlignment.Left).Pad(14, 0, 0, 0), clear).Pad(0, 0, 0, 14);
        _typing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _typing.Tick += (_, _) => { _typing.Stop(); Mine(); };
        _field.TextChanged += (_, _) =>
        {
            clear.IsVisible = Query.Length > 0;
            _typing.Stop();
            if (Query.Length == 0) { (_mine, _asked) = ([], ""); List(); }
            else _typing.Start();
        };
        _field.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Services(); } };
        _recent = [.. Unique(Model.Player.RecentlyPlayed.Take(60).Select(p => p.Track)).Take(15)];
        this.While(Liked, () => { _typing.Stop(); _ticket++; });
    }

    /// <summary>For screenshots.</summary>
    public void Search(string text)
    {
        _field.Text = text;
        Services();
    }

    private string Query => (_field.Text ?? "").Trim();

    protected override string Title => L.T("Add Songs");

    /// <summary>The chosen songs (never a stand-in), each once.</summary>
    private static IEnumerable<Track> Unique(IEnumerable<Track> tracks) => tracks.Select(SmartLibrary.Chosen).Where(t => t.IsPlayable).DistinctBy(t => t.Id);

    /// <summary>What is known at once, then what the services have now.</summary>
    private async void Liked()
    {
        foreach (var read in new[] { false, true })
        {
            try { _liked = [.. Unique(await Model.Smart.LikedSongsAsync(read)).Take(60)]; }
            catch (Exception e) { Log.Error("liked songs", e); }
            if (Query.Length == 0) List();
        }
    }

    /// <summary>Only what is on this phone: typing asks the services nothing.</summary>
    private async void Mine()
    {
        var (query, ticket) = (Query, ++_ticket);
        var found = await Model.YourSongsAsync(query);
        if (ticket != _ticket) return;
        _mine = [.. Unique(found.Tracks).Take(30)];
        List();
    }

    private async void Services()
    {
        if (Query.Length == 0) return;
        _typing.Stop();
        (_asked, _found, _problem) = (Query, null, null);
        var asked = _asked;
        Mine();
        List();
        try
        {
            var results = await Model.SearchAsync(asked, SearchScope.Songs);
            if (asked != _asked) return;
            _found = [.. Unique(results.Tracks)];
        }
        catch (Exception e)
        {
            if (asked != _asked) return;
            _problem = AppModel.Describe(e);
        }
        List();
    }

    protected override void Fill(Stack into)
    {
        (_search.Parent as Panel)?.Children.Remove(_search);
        (_list.Parent as Panel)?.Children.Remove(_list);
        into.Children.Add(_search);
        into.Children.Add(_list);
        List();
    }

    private void List()
    {
        _list.Children.Clear();
        if (Query.Length == 0)
        {
            Songs("Recently Played", _recent);
            Songs("Liked Songs", _liked);
            Songs("Your Files", [.. Model.Own.Library.Shown.OrderByDescending(s => s.Added).Take(30).Select(s => s.Track)]);
            if (_recent.Count == 0 && _liked.Count == 0 && !Model.Own.Library.Shown.Any()) Hint(L.T("Search for songs to add them to this playlist."));
            return;
        }
        Songs("Your Music", _mine);
        Header("Search Results");
        if (_asked != Query) _list.Children.Add(Forms.Button(L.F("Search for “%@” on your services", Query), Services, "magnifyingglass").Pad(-16, 0, -16, 0));
        else if (_problem is not null)
        {
            Hint(_problem);
            _list.Children.Add(Parts.TextButton(L.T("Try Again"), Services).Leading().Pad(0, 6, 0, 0));
        }
        else if (_found is null) _list.Children.Add(new Spinner { Width = 24, Height = 24 }.Center().Pad(0, 16, 0, 16));
        else if (_found.Count == 0) Hint(L.T("No songs found."));
        else Rows(_found);
    }

    private void Header(string title) => _list.Children.Add(Ui.Text(L.T(title), Style.Headline, Design.Look.Secondary).Pad(0, 10, 0, 4));
    private void Hint(string text) => _list.Children.Add(Ui.Text(text, Style.Body, Design.Look.Secondary, lines: 6).Pad(0, 8, 0, 8));

    private void Songs(string title, IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 0) return;
        Header(title);
        Rows(tracks);
    }

    private void Rows(IReadOnlyList<Track> tracks) => _list.Children.Add(new Views.Lazy(tracks.Count, i => Row(tracks[i])) { Extent = Forms.SongHeight });

    private bool IsIn(Track track) => Model.Mixes.Get(_mix)?.Tracks.Any(t => t.Id == track.Id) == true;

    private Control Row(Track track)
    {
        var mark = Ui.Icon("plus.circle", 24);
        void Show()
        {
            var isIn = IsIn(track);
            mark.Icon = isIn ? "checkmark.circle.fill" : "plus.circle";
            mark.Foreground = isIn ? Design.Look.Accent : Design.Look.Secondary;
        }
        Show();
        return new Press
        {
            Shrink = 1, Dim = 0.7, Height = Forms.SongHeight, Child = Forms.Song(track, mark.Pad(0, 0, 6, 0), gutter: 0),
            OnTap = () =>
            {
                if (!IsIn(track))
                {
                    Model.AddQuietly(track, _mix);
                    _added.Add(track.Id);
                }
                else if (_added.Remove(track.Id)) Model.Mixes.Remove(track, _mix);
                else return;
                Haptics.Impact();
                Show();
            },
        }.Named(track.DisplayTitle);
    }
}
