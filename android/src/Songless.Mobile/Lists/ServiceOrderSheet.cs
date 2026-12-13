using Avalonia.Controls;
using OpenMusic.Core;

namespace Songless.Mobile.Lists;

/// <summary>Edit Order of one of the listener's playlists on a service: the whole list as it is there now, each move saved
/// right away (ServicePlaylistOrder.swift).</summary>
/// <param name="done">The order when the sheet closes, after at least one move went through.</param>
public sealed class ServiceOrderSheet(Playlist playlist, Action<IReadOnlyList<Track>> done) : FormSheet
{
    /// <summary>Every entry of the service: what it lists that is no song here keeps its place (null).</summary>
    private List<Track?>? _entries;
    private string? _problem;
    private bool _moved;
    private DragList? _list;

    protected override string Title => L.T("Edit Order");

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_entries is null) Load();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_moved) done([.. _entries!.OfType<Track>()]);
        _moved = false;
    }

    private async void Load()
    {
        _problem = null;
        try { _entries = (await Model.EntriesAsync(playlist)).Entries; }
        catch (Exception e) { _problem = AppModel.Describe(e); }
        Write();
    }

    protected override void Fill(Stack into)
    {
        if (_problem is not null)
        {
            into.Children.Add(Parts.Unavailable(L.T("Couldn’t Load the Playlist"), "exclamationmark.triangle.fill", _problem, null, Parts.Button(L.T("Try Again"), () => { _problem = null; Write(); Load(); })).Pad(20, 90, 20, 0));
            return;
        }
        if (_entries is null)
        {
            into.Children.Add(new Spinner { Width = 30, Height = 30 }.Center().Pad(0, 120, 0, 0));
            return;
        }
        List<Track> tracks = [.. _entries.OfType<Track>()];
        into.Children.Add(Ui.Text(L.F("Drag a song by its handle. Each move is saved on %@ right away.", playlist.Provider.DisplayName()), Style.Footnote, Design.Look.Secondary, lines: 4).Pad(0, 0, 0, 10));
        into.Children.Add(_list = new DragList(tracks.Count, Forms.SongHeight, i => Forms.Song(tracks[i], gutter: 0), Move));
    }

    /// <summary>From a row's place to the one it stands at after that.</summary>
    private async void Move(int from, int to)
    {
        var entries = _entries!;
        List<int> places = [.. Enumerable.Range(0, entries.Count).Where(i => entries[i] is not null)];
        var (old, now) = (places[from], places[to]);
        var track = entries[old]!;
        Shift(old, now);
        _list!.IsEnabled = false;
        if (await Model.MoveAsync(track, playlist, old, now)) _moved = true;
        else Shift(now, old);
        _list!.IsEnabled = true;

        void Shift(int at, int target)
        {
            entries.RemoveAt(at);
            entries.Insert(target, track);
            Write();
        }
    }
}
