using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OpenMusic.Core;
using Songless.Mobile.Lists;

namespace Songless.Mobile.Pages;

/// <summary>A service's playlist: Edit Order, songs taken out with Undo, and a rest that didn't load
/// (DetailPages.swift).</summary>
public sealed partial class PlaylistPage
{
    /// <summary>Each song's place as the service counts, when it lists entries that are no songs here. Otherwise the places
    /// are the rows.</summary>
    private readonly Dictionary<string, int> _places = [];
    private readonly Stack _rest = new();
    private bool _restFailed;

    private void Place(IReadOnlyList<Track> tracks, IReadOnlyList<int>? positions, bool first = false)
    {
        if (first) { _places.Clear(); _restFailed = false; _rest.Children.Clear(); }
        for (var i = 0; positions is not null && i < Math.Min(tracks.Count, positions.Count); i++) _places[tracks[i].Id] = positions[i];
    }

    /// <summary>The page with Edit Order over its songs and room under them.</summary>
    private Control WithOrder(Control page)
    {
        if (page is not Stack column || _list is null) return page;
        (_rest.Parent as Panel)?.Children.Remove(_rest);
        column.Children.Add(_rest);
        if (_tracks.Count == 0) return column;
        var buttons = Ui.Row(22);
        if (Model.CanReorder(_playlist))
            buttons.Children.Add(new Press
            {
                Shrink = 1, Dim = 0.6, Height = 44, OnTap = () => Model.ShowSheet(new ServiceOrderSheet(_playlist, Reordered)),
                Child = Ui.Row(6, Ui.Icon("arrow.up.arrow.down", 16, Tint.Accent), Ui.Text(L.T("Edit Order"), Style.Subheadline, Tint.Accent, FontWeight.SemiBold)).Center(),
            }.Named(L.T("Edit Order")));
        buttons.Children.Add(new PlayerViews.FlowPlaylistToggle(PlaybackContext.ForPlaylist(_playlist), Tint.Accent));
        column.Children.Insert(2, buttons.Center().Pad(0, -14, 0, 10));
        return column;
    }

    private void Reordered(IReadOnlyList<Track> order)
    {
        _tracks.Clear();
        _tracks.AddRange(order);
        _places.Clear();
        (_next, _restFailed) = (null, false);
        _rest.Children.Clear();
        _list?.Refresh(_tracks.Count);
    }

    /// <summary>The next page didn't load: the page's end says so and offers Try Again.</summary>
    private void RestFailed(Exception e)
    {
        Log.Error("a playlist's next page", e);
        _restFailed = true;
        _rest.Children.Clear();
        _rest.Children.Add(Ui.Column(10, Ui.Text(L.T("The rest couldn't be loaded."), Style.Subheadline, Look.Secondary).Center(), Parts.Button(L.T("Try Again"), () =>
        {
            _restFailed = false;
            _rest.Children.Clear();
            LoadMore();
        }).Center()).Pad(Ui.Gutter, 16, Ui.Gutter, 16));
    }

    private async void Remove(Track track)
    {
        var at = _tracks.IndexOf(track);
        if (at < 0) return;
        int? place = _places.Count == 0 ? at : _places.TryGetValue(track.Id, out var known) ? known : null;
        _tracks.RemoveAt(at);
        _list?.Refresh(_tracks.Count);
        Shift(-1);
        if (!await Model.RemoveAsync(track, _playlist, place, Back)) Back();

        void Back()
        {
            if (_tracks.Any(t => t.Id == track.Id)) return;
            Shift(1);
            _tracks.Insert(Math.Min(at, _tracks.Count), track);
            _list?.Refresh(_tracks.Count);
        }

        void Shift(int by)
        {
            if (_places.Count == 0 || place is not { } gone) return;
            foreach (var (id, p) in _places.ToList())
                if (id != track.Id && p + (by > 0 ? 1 : 0) > gone) _places[id] = p + by;
        }
    }
}
