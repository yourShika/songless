using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Songless.Mobile.PlayerViews;

namespace Songless.Mobile.Pages;

/// <summary>One of the listener's own playlists, with songs of every service: cover, what it says about itself, Play and
/// Shuffle, and its songs, which can be put in order and taken out (MixViews.swift).</summary>
public sealed partial class MixPage : CoverPage
{
    private bool _editing, _flow;
    private (Mix? Mix, bool Editing) _shown;

    public Guid Id { get; }

    public MixPage(Guid id)
    {
        Id = id;
        void Changed() { if (!Equals(_shown, (Model.Mixes.Get(Id), _editing))) Reload(); }
        void Said() => Status();
        // The songs' rows are taller with Flow.
        void Flow() { if (Mix is { } mix && _flow != Model.Flow.IsFlowOn(mix.Context)) Reload(); }
        this.While(() =>
        {
            Model.Mixes.Changed += Changed;
            Model.Smart.Changed += Said;
            Model.Links.Changed += Said;
            Model.FlowChanged += Flow;
            Changed();
            Model.ListOpened(Id);
        }, () =>
        {
            Model.Mixes.Changed -= Changed;
            Model.Smart.Changed -= Said;
            Model.Links.Changed -= Said;
            Model.FlowChanged -= Flow;
        });
    }

    /// <summary>The page follows its playlist by itself.</summary>
    public MixPage Watched() => this;

    public void Edit(bool on)
    {
        _editing = on;
        Reload();
    }

    private Mix? Mix => Model.Mixes.Get(Id);

    protected override string Title => Mix?.Title ?? "";

    protected override IEnumerable<Control> Actions()
    {
        if (Mix is not { } mix) yield break;
        if (mix.Tracks.Count > 0)
            yield return new Press
            {
                Shrink = 0.94, Height = 44, OnTap = () => { Haptics.Selection(); Edit(!_editing); },
                Child = Ui.Text(L.T(_editing ? "Done" : "Edit"), Style.Body, weight: _editing ? FontWeight.SemiBold : FontWeight.Medium).Center().Pad(16, 0, 8, 0),
            };
        yield return Glassy.Item("ellipsis", from => { if (Mix is { } now) Menus.Show(from, now, () => Stack?.Pop()); }, L.T("More"));
    }

    protected override void Build()
    {
        _shown = (Mix, _editing);
        if (Mix is not { } mix)
        {
            Body.Children.Add(Parts.Unavailable(L.T("Playlist Deleted"), "music.note.list", color: Look.Tint("indigo")));
            return;
        }
        if (mix.Tracks.Count == 0) _editing = false;
        var host = new Panel();
        Body.Children.Add(host);
        ColorFrom(mix.Tracks.FirstOrDefault(t => t.Artwork is not null)?.Artwork, () => { host.Children.Clear(); host.Children.Add(Write(mix)); });
    }

    private readonly Stack _status = new() { Spacing = 2 };

    private Control Write(Mix mix)
    {
        var tracks = mix.Tracks;
        var marks = Ui.Row(6, [.. mix.Services.Select(s => Parts.ServiceMark(s))]);
        var header = Header(Cover(mix, 14), mix.Title, null, null, SongsLine(tracks), marks);
        if (mix.Pinned is not null && marks.Parent is Stack line) line.Children.Add(Ui.Icon("pin.fill", 12, Look.Secondary).Named(L.T("Pinned")));
        if (_status.Parent is Panel before) before.Children.Remove(_status);
        Status();
        var about = string.IsNullOrWhiteSpace(mix.About) ? null : Ui.Text(mix.About, Style.Subheadline, Look.Secondary, lines: 12).Centered().Pad(44, -6, 44, 14);
        var takes = Model.TakesSongs(Id);
        _flow = Model.Flow.IsFlowOn(mix.Context);
        if (tracks.Count == 0)
            return Ui.Column(0, header, about, _status, !takes ? Ui.Text(L.T("No song fits right now."), Style.Body, Look.Secondary).Centered().Pad(24, 20, 24, 20)
                : Parts.Unavailable(L.T("No Songs Yet"), "text.badge.plus", L.T("Add songs from YouTube Music, Spotify or SoundCloud with “Add to Playlist” in any song's menu."), Look.Tint("indigo"),
                    Parts.Button(L.T("Add Songs"), AddSongs, prominent: true, icon: "plus", accent: Tint.Accent)).Pad(24, 20, 24, 20));
        return Ui.Column(0, header, about, _status,
            Parts.PlayButtons(Tint, () => Model.Player.CurrentContext == mix.Context, () => Model.Play(mix), () => Model.Play(mix, shuffled: true)),
            Extras(mix, takes) is { Children.Count: > 0 } extras ? extras.Center().Pad(0, 6, 0, 10) : new Border { Height = 18 },
            _editing ? Editing(mix, takes) : new Lazy(tracks.Count, i =>
            {
                var row = new SwipeRow(Parts.SongRow(tracks[i], () => Model.Play(mix, i), subtitle: tracks[i].ArtistLine, service: tracks[i].Provider,
                    duration: true, accent: Tint.Accent, remove: () => Model.Remove([tracks[i]], Id)), () => Model.Remove([tracks[i]], Id));
                return _flow ? FlowSongLine.Under(row, tracks[i], i + 1 < tracks.Count ? tracks[i + 1] : null, Tint.Accent) : row;
            }) { Extent = Parts.SongRowHeight + (_flow ? FlowSongLine.Tall : 0) });
    }

    /// <summary>The small buttons under Play and Shuffle.</summary>
    private Stack Extras(Mix mix, bool takes)
    {
        var row = Ui.Row(22);
        if (takes)
            row.Children.Add(new Press
            {
                Shrink = 1, Dim = 0.6, Height = 44, OnTap = AddSongs, Child = Ui.Row(6, Ui.Icon("plus", 16, Tint.Accent), Ui.Text(L.T("Add Songs"), Style.Subheadline, Tint.Accent, FontWeight.SemiBold)).Center(),
            }.Named(L.T("Add Songs")));
        row.Children.Add(new FlowPlaylistToggle(mix.Context, Tint.Accent));
        return row;
    }

    private void AddSongs() => Model.ShowSheet(new AddSongsSheet(Id));

    /// <summary>The songs with a minus in front and a handle behind. A smart playlist has the order its rules say.</summary>
    private Control Editing(Mix mix, bool takes)
    {
        Control Row(int i) => Ui.Row(0, Ui.IconButton("minus.circle.fill", 23, () => Model.Remove([mix.Tracks[i]], Id), Look.Red, 48, L.F("Remove “%@”", mix.Tracks[i].DisplayTitle)),
            Forms.Song(mix.Tracks[i], gutter: 0).Grow()).Pad(8, 0, takes ? 0 : 16, 0);
        return takes ? new DragList(mix.Tracks.Count, Parts.SongRowHeight, Row, (from, to) => Model.Mixes.Move(Id, from, to))
            : new Lazy(mix.Tracks.Count, Row) { Extent = Parts.SongRowHeight };
    }

    // MARK: What it says about itself

    private static Control Note(string text) => Ui.Text(text, Style.Footnote, Look.Secondary, lines: 8).Centered().PadX(40);

    private Control Button(string text, Action tapped, bool enabled = true) => new Press
    {
        Shrink = 1, Dim = 0.6, Height = 40, OnTap = tapped, IsEnabled = enabled, Child = Ui.Text(text, Style.Subheadline, Tint.Accent, FontWeight.SemiBold).Center(),
    }.PadX(8);

    /// <summary>Its rules in words; or what it follows, when that was looked at, and what waits for an answer.</summary>
    private void Status()
    {
        _status.Children.Clear();
        _status.Margin = default;
        if (Mix is not { } mix) return;
        if (Model.Smart.Get(Id) is { } rules)
        {
            if (!rules.IsUnderstood) _status.Children.Add(Note(L.T("A newer version of Songless fills this playlist. Here it keeps the songs last found.")));
            else
            {
                _status.Children.Add(Note(SmartText.Describe(rules)));
                _status.Children.Add(Button(L.T("Edit Rules…"), () => Model.ShowSheet(new SmartEditor(Id))).Center());
                if (Model.Smart.IsFilledElsewhere(Id))
                {
                    _status.Children.Add(Note(L.T("Another device fills this playlist: downloads, measured tempos and new songs aren't the same on every device.")));
                    _status.Children.Add(Button(L.T("Fill on This Device"), () => _ = Model.Smart.FillHereAsync(Id)).Center());
                }
            }
        }
        if (Model.Links.Get(Id) is { } link)
        {
            var looking = Model.Links.IsLooking(Id);
            _status.Children.Add(Note(L.F("Linked with “%@” on %@", link.Source.Title, PlaylistLinks.ServiceName(link))));
            if (looking) _status.Children.Add(Note(L.T("checking…")));
            else if (Model.Links.ErrorOf(Id) is { } error) _status.Children.Add(Note(error));
            else if (link.Checked is { } at) _status.Children.Add(Note(L.F("checked %@", Time(at))));
            _status.Children.Add(Ui.Row(12, Button(L.T("Check Now"), () => Model.CheckLink(mix), !looking), Button(L.T("Options…"), () => Model.ShowSheet(new LinkOptionsSheet(Id)))).Center());
            if (link.Gone is { Count: > 0 } gone)
            {
                _status.Children.Add(Ui.Text(L.F("%lld songs are no longer there.", gone.Count), Style.Subheadline, weight: FontWeight.SemiBold, lines: 2).Centered().PadX(40));
                _status.Children.Add(Button(L.T("Keep or Remove…"), () => Model.ShowSheet(new GoneSheet(Id))).Center());
            }
        }
        if (_status.Children.Count > 0) _status.Margin = new Thickness(0, -6, 0, 10);
    }

    private static string Time(long ms)
    {
        var at = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
        var time = at.ToString("t", L.Culture);
        return at.Date == DateTime.Today ? time : at.ToString("d", L.Culture) + ", " + time;
    }

    // MARK: Its picture

    /// <summary>"12 songs, 48 min".</summary>
    public static string SummaryOf(Mix mix) => SongsLine(mix.Tracks);

    private static readonly ConditionalWeakTable<byte[], Bitmap> Photos = [];

    /// <summary>The photo the listener chose; null when there is none, or it can't be read.</summary>
    private static Bitmap? Photo(Mix mix)
    {
        if (mix.Cover is not { Length: > 0 } data) return null;
        if (Photos.TryGetValue(data, out var known)) return known;
        try
        {
            using var stream = new MemoryStream(data);
            var photo = Bitmap.DecodeToWidth(stream, 600);
            Photos.AddOrUpdate(data, photo);
            return photo;
        }
        catch (Exception e)
        {
            Log.Error("playlist photo", e);
            return null;
        }
    }

    /// <summary>The photo; else four of its songs' covers, or one.</summary>
    public static Control Cover(Mix mix, double radius)
    {
        if (Photo(mix) is { } photo) return new Border { CornerRadius = new CornerRadius(radius), ClipToBounds = true, Child = new Image { Source = photo, Stretch = Stretch.UniformToFill } };
        var covers = mix.Tracks.Where(t => t.Artwork is not null).DistinctBy(t => ArtworkLoader.AddressOf(t.Artwork, 200) ?? t.Artwork!.Url(200)).Take(4).Select(t => t.Artwork).ToList();
        if (covers.Count < 4) return new ArtworkView(covers.FirstOrDefault()) { CornerRadius = radius, HasBorder = true, Placeholder = "music.note.list" };
        var grid = new Avalonia.Controls.Primitives.UniformGrid { Rows = 2, Columns = 2 };
        foreach (var cover in covers) grid.Children.Add(new ArtworkView(cover) { CornerRadius = 0 });
        return new Border { CornerRadius = new CornerRadius(radius), ClipToBounds = true, Child = grid };
    }
}
