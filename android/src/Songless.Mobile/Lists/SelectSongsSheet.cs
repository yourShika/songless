using Avalonia.Controls;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Lists;

/// <summary>Several songs of a list at once: into a playlist, next, into the queue or out of the list (SongPicking.swift).</summary>
public sealed partial class SelectSongsSheet : FormSheet
{
    private readonly string _title;
    private readonly Guid? _mix;
    private readonly Func<Task<AppModel.TrackList?>> _load;
    private IReadOnlyList<Track>? _tracks;
    private bool _failed;
    /// <summary>Part of the list didn't load: the sheet says so, and asks before all of it is kept somewhere.</summary>
    private AppModel.TrackList? _partial;
    private readonly HashSet<string> _picked = [];
    private Views.Lazy? _list;
    private TextBlock? _all;
    private readonly Stack _actions = Ui.Row(4);

    public SelectSongsSheet(Mix mix) : this(mix.Title, () => Task.FromResult<AppModel.TrackList?>(new(Model.Mixes.Get(mix.Id)?.Tracks ?? []))) => _mix = mix.Id;

    public SelectSongsSheet(MediaItem item) : this(item.DisplayTitle, () => Model.AllTracksAsync(item)) { }

    /// <param name="load">The list with its later pages; null when it couldn't be loaded.</param>
    public SelectSongsSheet(string title, Func<Task<AppModel.TrackList?>> load)
    {
        (_title, _load) = (title, load);
        Float(Forms.Pill(_actions));
        this.While(() => { if (_tracks is null) Load(); }, () => { });
    }

    /// <summary>All of them are picked to begin with.</summary>
    public bool PicksAll { get; init; }

    protected override string Title => _picked.Count == 0 ? L.T("Select Songs") : L.F("%lld selected", _picked.Count);
    protected override string DoneText => "";
    protected override double BottomRoom => 110;

    private async void Load()
    {
        _failed = false;
        var list = await _load();
        _failed = list is null;
        if (list is not null)
        {
            _tracks = [.. list.Tracks.DistinctBy(t => t.Id)];
            _partial = list.IsPartial ? list : null;
            if (PicksAll) _picked.UnionWith(_tracks.Select(t => t.Id));
        }
        Write();
    }

    protected override void Fill(Stack into)
    {
        Actions();
        if (_tracks is not { } tracks)
        {
            if (_failed) into.Children.Add(Parts.Unavailable(L.T("Couldn't load the songs."), "exclamationmark.triangle.fill", null, null, Parts.Button(L.T("Try Again"), () => { _failed = false; Write(); Load(); })).Pad(20, 90, 20, 0));
            else into.Children.Add(new Spinner { Width = 30, Height = 30 }.Center().Pad(0, 120, 0, 0));
            return;
        }
        _all = Ui.Text("", Style.Subheadline, Design.Look.Accent, FontWeight.SemiBold);
        into.Children.Add(Ui.Row(12, Ui.Text(_title, Style.Headline, Design.Look.Secondary).Grow(), tracks.Count == 0 ? null : new Press { Shrink = 1, Dim = 0.6, Height = 40, Child = _all, OnTap = All }));
        if (_partial is not null)
            into.Children.Add(Ui.Row(6, Ui.Icon("exclamationmark.triangle.fill", 14, Design.Look.Secondary), Ui.Text(_partial.Note, Style.Footnote, Design.Look.Secondary, lines: 3).Grow()).Pad(0, 0, 0, 8));
        into.Children.Add(_list = new Views.Lazy(tracks.Count, i => Forms.CheckedSong(tracks[i], _picked.Contains(tracks[i].Id), on =>
        {
            if (on) _picked.Add(tracks[i].Id);
            else _picked.Remove(tracks[i].Id);
            Tell();
        }, gutter: 0)) { Extent = Forms.SongHeight });
        Tell();
    }

    private void Tell()
    {
        TitleChanged();
        if (_all is not null) _all.Text = L.T(_picked.Count == _tracks?.Count ? "Select None" : "Select All");
        _actions.IsEnabled = _picked.Count > 0;
    }

    private void All()
    {
        Haptics.Selection();
        if (_picked.Count == _tracks!.Count) _picked.Clear();
        else _picked.UnionWith(_tracks.Select(t => t.Id));
        _list!.Refresh(_tracks.Count);
        Tell();
    }

    private IReadOnlyList<Track> Picked => [.. _tracks!.Where(t => _picked.Contains(t.Id))];

    // MARK: What to do with them

    private static Control Action(string symbol, string name, Action<Control> tapped, IBrush? color = null)
    {
        Press? press = null;
        press = new Press { Shrink = 0.86, Width = 58, Height = 40, Child = Ui.Icon(symbol, 23, color).Center(), OnTap = () => tapped(press!) };
        return press.Named(L.T(name));
    }

    private void Actions()
    {
        _actions.Children.Clear();
        _actions.Children.Add(Action("text.badge.plus", "Add to Playlist", ToPlaylist));
        _actions.Children.Add(Action("text.line.first.and.arrowtriangle.forward", "Play Next", _ => Queue(Model.Player.PlayNext(Picked), "Playing Next", "text.line.first.and.arrowtriangle.forward")));
        _actions.Children.Add(Action("text.line.last.and.arrowtriangle.forward", "Add to Queue", _ => Queue(Model.Player.AddToQueue(Picked), "Added to Queue", "text.append")));
        if (_mix is { } id) _actions.Children.Add(Action("trash", "Remove from This Playlist", _ => { var gone = Picked; Close(); Model.Remove(gone, id); }, Design.Look.Red));
        else if (_tracks?.All(t => t.IsOwn) == true && _tracks.Count > 0) _actions.Children.Add(Action("minus.circle", "Remove from Songless", _ => { var gone = Picked; Close(); Model.Own.Hide(gone); }, Design.Look.Red));
        _actions.IsEnabled = _picked.Count > 0;
    }

    private void Queue(IReadOnlyList<Guid> added, string said, string symbol)
    {
        Close();
        Model.Show(L.T(said), symbol, () => Model.Player.Unqueue(added));
    }

    private async void ToPlaylist(Control from)
    {
        var tracks = Picked;
        var service = tracks.Select(t => t.Provider).Distinct().Count() == 1 ? tracks[0].Provider : (ProviderId?)null;
        Menus.Show(from, await Menus.PlaylistLines(name => Keep(() => Model.NewMix(name, tracks)), mix => Keep(() => Model.Add(tracks, mix.Id)), playlist => Keep(() => _ = Model.AddAsync(tracks, playlist)), service));
    }

    /// <summary>For a playlist or a download: all songs of a list that didn't load in full are taken only after the
    /// question.</summary>
    private async void Keep(Action act)
    {
        if (_partial is not null && _picked.Count == _tracks!.Count && !await AppModel.ConfirmedAsync(_partial)) return;
        Close();
        act();
    }
}
