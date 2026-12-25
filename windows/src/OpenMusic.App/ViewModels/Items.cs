using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using OpenMusic.Core;
using OpenMusic.App.Services;

namespace OpenMusic.App.ViewModels;

/// <summary>Formatting helpers for x:Bind function bindings and view models.</summary>
public static class Format
{
    /// <summary>"3:07", "1:02:03"; "" for unknown.</summary>
    public static string Time(double? seconds)
    {
        if (seconds is not { } s || !double.IsFinite(s) || s < 0) return "";
        var t = TimeSpan.FromSeconds(Math.Floor(s));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : t.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }

    /// <summary>"-1:23" remaining.</summary>
    public static string Remaining(double position, double? duration) =>
        duration is { } d && d > 0 ? "-" + Time(Math.Max(0, d - position)) : "";

    public static string AlbumKind(AlbumKind kind) => kind switch
    {
        Core.AlbumKind.Single => "Single",
        Core.AlbumKind.Ep => "EP",
        Core.AlbumKind.Compilation => Strings.T("Compilation"),
        _ => Strings.T("Album"),
    };

    public static string SongCount(int count) => count == 1 ? Strings.T("1 song") : Strings.F("{0} songs", count);

    public static string Songs(int count, double totalSeconds)
    {
        var minutes = (int)(totalSeconds / 60);
        // From an hour on in hours, as albums and the iPhone have it ("207 minutes" was hard to read).
        return SongCount(count) + ", " + (minutes >= 60 ? Strings.F("{0} hr {1} min", minutes / 60, minutes % 60) : Strings.F("{0} minutes", minutes));
    }
}

/// <summary>A card in a shelf or grid: an album, playlist, artist, mix or mood.</summary>
public sealed class CardItem
{
    /// <summary>A card with its own second line (radio stations).</summary>
    public CardItem(MediaItem item, string subtitle) : this(item) => Subtitle = subtitle;

    /// <summary>A station played before (Radio › Your Stations).</summary>
    public Services.AppSettings.RecentStation? Station { get; init; }

    public CardItem(MediaItem item)
    {
        Item = item;
        Title = item.DisplayTitle;
        Subtitle = item switch
        {
            MediaItem.AlbumItem a => a.Album.Kind == AlbumKind.Album
                ? a.Album.ArtistLine
                : $"{Format.AlbumKind(a.Album.Kind)} · {a.Album.ArtistLine}",
            MediaItem.PlaylistItem p => p.Playlist.Summary ?? p.Playlist.Owner ?? "",
            // Spotify's artists carry just "Artist" there. "27.4M subscribers" in the app's language, as on the artist's
            // page (win-7); a text it doesn't know stays as the service wrote it.
            MediaItem.ArtistItem a => a.Artist.Subtitle is { } about and not "Artist"
                ? OpenMusic.Core.Library.ArtistStats.Number(about) is not null && OpenMusic.Core.Library.ArtistStats.For(a.Artist) is { } stat ? ArtistViewModel.StatText(stat) : about
                : Strings.T("Artist"),
            MediaItem.TrackItem t => t.Track.ArtistLine,
            _ => "",
        };
        // Cards are 172 px (a hero card 360): the smallest rendition that covers them at 2x, not a 600 px file.
        Artwork = item.Artwork?.Url(360);
        IsArtist = item is MediaItem.ArtistItem;
        if (item is MediaItem.PlaylistItem { Playlist: var pl } && pl.Extra.TryGetValue("category", out var cat) && cat == "1")
        {
            IsCategory = true;
            CategoryColor = pl.Extra.GetValueOrDefault("color") ?? "#808080";
        }
    }

    public MediaItem Item { get; }
    public string Title { get; }
    public string Subtitle { get; private set; }
    /// <summary>The list item's accessible name (UI Automation reads ToString when the template sets none).</summary>
    public override string ToString() => Subtitle.Length > 0 ? $"{Title}, {Subtitle}" : Title;
    public Uri? Artwork { get; }
    public bool IsArtist { get; }
    /// <summary>A list mixing services: the services the card names with small marks (its own, and the others that
    /// have the same release); empty: none.</summary>
    public IReadOnlyList<ProviderId> Marks { get; init; } = [];
    public bool IsCategory { get; }
    public string CategoryColor { get; } = "#808080";
}

/// <summary>A song row in a list (album, playlist, search, library, shelf).</summary>
public sealed partial class TrackRow : ObservableObject
{
    public TrackRow(Track track, int index, bool showNumber = false)
    {
        Track = track;
        Index = index;
        Number = showNumber ? (track.TrackNumber ?? index + 1).ToString(CultureInfo.InvariantCulture) : "";
        Title = track.DisplayTitle;
        Artist = track.ArtistLine;
        Album = track.Album?.Title ?? "";
        DurationText = Format.Time(track.Duration);
        Artwork = track.Artwork?.Url(120);
        IsExplicit = track.IsExplicit;
    }

    /// <summary>The length the row shows: the listing's, or the stream's once one said otherwise
    /// (<see cref="KnownLengths"/>); <see cref="NowPlayingMarker"/> keeps it current.</summary>
    [ObservableProperty]
    public partial string DurationText { get; set; }

    internal void ApplyKnownLength(KnownLengths lengths) => DurationText = Format.Time(lengths.DisplayDuration(Track));

    public Track Track { get; }
    public int Index { get; }
    public string Number { get; }
    public string Title { get; }
    public string Artist { get; }
    /// <summary>The list item's accessible name (UI Automation reads ToString when the template sets none).</summary>
    public override string ToString() => Artist.Length > 0 ? $"{Title}, {Artist}" : Title;
    public string Album { get; init; }
    public Uri? Artwork { get; }
    public bool IsExplicit { get; }
    /// <summary>On album pages: the song's artists differ from the album's (a feature), so the row names them.</summary>
    public bool ShowArtist { get; init; }
    /// <summary>A list mixing services: the service the song plays from, a small mark before the artist.</summary>
    public ProviderId? Service { get; init; }

    /// <summary>One of the listener's files that doesn't play from its file (<see cref="SongMarks"/> keeps it current).</summary>
    [ObservableProperty]
    public partial Services.OwnFiles.Mark OwnMark { get; set; } = Services.OwnFiles.Mark.None;

    /// <summary>win-flow: the song's tempo, on a playlist with Flow on ("124 BPM"; empty until measured).</summary>
    [ObservableProperty]
    public partial string FlowLine { get; set; } = "";

    /// <summary>win-flow: the transition made for this song into the next one in the list ("Your Transition · Echo Out · 8 beats").</summary>
    [ObservableProperty]
    public partial string PairLine { get; set; } = "";
    /// <summary>The same for a narrow row (<see cref="Services.FlowText.Lines"/>), and the least it says.</summary>
    [ObservableProperty]
    public partial string PairBrief { get; set; } = "";
    [ObservableProperty]
    public partial string PairLeast { get; set; } = "";

    /// <summary>win-flow: a song follows this one in the list (it has a transition to edit).</summary>
    [ObservableProperty]
    public partial bool HasNext { get; set; }

    /// <summary>True while this row's song is the current one (the row's title is semibold, with an indicator).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IndicatorGlyph))]
    public partial bool IsCurrent { get; set; }

    /// <summary>The current song is playing here (a speaker), not paused (a play mark: playing the row goes on).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IndicatorGlyph))]
    public partial bool IsPlaying { get; set; }

    /// <summary>The song is saved on this PC: a small arrow before the artist (<see cref="SongMarks"/> keeps it and the next
    /// two current).</summary>
    [ObservableProperty]
    public partial bool IsDownloaded { get; set; }

    /// <summary>The PC is offline and the song isn't saved: the row is dimmed.</summary>
    [ObservableProperty]
    public partial bool IsOutOfReach { get; set; }

    /// <summary>The song is known to be liked: a small heart before the artist. Not in Liked Songs itself.</summary>
    [ObservableProperty]
    public partial bool IsLiked { get; set; }

    /// <summary>In Downloads every row would have the arrow: none has.</summary>
    public bool HidesDownloaded { get; init; }

    /// <summary>In Liked Songs every row would have the heart: none has.</summary>
    public bool HidesLiked { get; init; }

    /// <summary>The pointer is on the row: a Play button covers the cover or the number.</summary>
    [ObservableProperty]
    public partial bool IsHovered { get; set; }

    /// <summary>The album's column holds the album's name (Downloads and History put a size or a time there): a link.</summary>
    public bool HasAlbumLink => Album.Length > 0 && Album == Track.Album?.Title;

    public string IndicatorGlyph => IsPlaying ? "\uE995" : "\uE768";
}

/// <summary>One shelf on Home, New, an artist page or search results.</summary>
public sealed class ShelfModel
{
    /// <param name="card">Makes each card (a release with its services' marks); a plain card by default.</param>
    public ShelfModel(Shelf shelf, Func<MediaItem, CardItem>? card = null)
    {
        Shelf = shelf;
        Title = shelf.Title;
        Subtitle = shelf.Subtitle;
        Style = shelf.Style;
        Cards = shelf.Style == ShelfStyle.TrackList ? [] : shelf.Items.Select(card ?? (i => new CardItem(i))).ToList();
        Tracks = shelf.Style == ShelfStyle.TrackList
            ? shelf.Items.OfType<MediaItem.TrackItem>().Select((t, i) => new TrackRow(t.Track, i)).ToList()
            : [];
    }

    public static ShelfModel Of(string id, string title, ShelfStyle style, IEnumerable<MediaItem> items, string? subtitle = null) =>
        new(new Shelf(id, title, style, items.ToList()) { Subtitle = subtitle });

    public Shelf Shelf { get; }
    public string Title { get; }
    public string? Subtitle { get; }
    public override string ToString() => Title;
    public ShelfStyle Style { get; }
    public IReadOnlyList<CardItem> Cards { get; }
    public IReadOnlyList<TrackRow> Tracks { get; }
}

/// <summary>A lyric line in the lyrics pane or Now Playing.</summary>
public sealed partial class LyricRow : ObservableObject
{
    public LyricRow(LyricLine line, int index)
    {
        Line = line;
        Index = index;
        Text = line.Text.Length == 0 ? "♪" : line.Text;
    }

    /// <summary>At the times the listener set.</summary>
    public LyricLine Line { get; set; }
    public int Index { get; }
    /// <summary>The line in the listener's language, smaller below it.</summary>
    [ObservableProperty]
    public partial string? Below { get; set; }
    /// <summary>Whose lyrics the line belongs to; null: this PC's song.</summary>
    public ILyricsSource? Source { get; init; }
    public string Text { get; }
    public override string ToString() => Below is { } below ? $"{Text}, {below}" : Text;

    [ObservableProperty]
    public partial bool IsCurrent { get; set; }

    [ObservableProperty]
    public partial bool IsPast { get; set; }
}

/// <summary>An Up Next or History row.</summary>
public sealed partial class QueueRow : ObservableObject
{
    public QueueRow(QueueEntry entry)
    {
        Entry = entry;
        Title = entry.Track.DisplayTitle;
        Artist = entry.Track.ArtistLine;
        Artwork = entry.Track.Artwork?.Url(120);
        DurationText = Format.Time(entry.Track.Duration);
        Wish = App.Services.Party?.WishLabel(entry.Uid) ?? "";
    }

    /// <summary>Changes when a copy takes the song's place and the row reads the same (<see cref="Reads"/>).</summary>
    public QueueEntry Entry { get; set; }
    public string Title { get; }
    public string Artist { get; }

    /// <summary>Whether another state of the same entry reads as this row does: it stays then, instead of a new one coming in.</summary>
    public bool Reads(QueueEntry entry) => entry.Uid == Entry.Uid && entry.IsDiscovery == Entry.IsDiscovery && entry.Track.DisplayTitle == Title
        && entry.Track.ArtistLine == Artist && entry.Track.Artwork?.Url(120) == Artwork && Format.Time(entry.Track.Duration) == DurationText;

    /// <summary>Why the song will be skipped when its turn comes: it can't play and there is no copy. Null for every other one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSkipped), nameof(SongOpacity), nameof(ArtistOpacity), nameof(SkippedOpacity))]
    public partial string? WhySkipped { get; set; }

    public static string SkippedText => Strings.T("Will be skipped");
    public bool IsSkipped => WhySkipped is not null;
    public double SongOpacity => IsSkipped ? 0.45 : 1;
    /// <summary>"Will be skipped" takes the artist's place.</summary>
    public double ArtistOpacity => IsSkipped ? 0 : 1;
    public double SkippedOpacity => IsSkipped ? 1 : 0;

    /// <summary>"Wish from Anna": a party's guest wished for it. Empty for every other song.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WishVisibility))]
    public partial string Wish { get; set; }

    public Microsoft.UI.Xaml.Visibility WishVisibility => Wish.Length > 0 ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>The next song: when, how and for how long Flow brings it in ("Transition at 3:58 · Blend · 11 s"). Empty for
    /// every other one, and while it isn't known.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FlowVisibility), nameof(Height))]
    public partial string FlowLine { get; set; } = "";

    /// <summary>The same without the way's name, for a narrow pane.</summary>
    [ObservableProperty]
    public partial string FlowBrief { get; set; } = "";

    public Microsoft.UI.Xaml.Visibility FlowVisibility => FlowLine.Length > 0 ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>One line taller with <see cref="FlowLine"/>.</summary>
    public double Height => FlowLine.Length > 0 ? 70 : 52;

    public override string ToString() => WhySkipped is { } why ? $"{Title}, {Artist}, {Strings.F("Will be skipped: {0}", why)}" : Wish.Length > 0 ? $"{Title}, {Artist}, {Wish}" : Artist.Length > 0 ? $"{Title}, {Artist}" : Title;
    public Uri? Artwork { get; }
    public string DurationText { get; }
    /// <summary>Shuffle &amp; Discover's songs carry a sparkle.</summary>
    public Microsoft.UI.Xaml.Visibility DiscoveryVisibility => Entry.IsDiscovery ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
}

/// <summary>A row in the search box's suggestions: a query completion or a direct match.</summary>
public sealed class SearchSuggestion
{
    public string Text { get; private init; } = "";
    public string Detail { get; private init; } = "";
    public MediaItem? Item { get; private init; }
    public Uri? Artwork { get; private init; }
    public bool IsQuery => Item is null;
    public bool HasArtwork => Item is not null;
    public bool HasDetail => Detail.Length > 0;
    public Microsoft.UI.Xaml.CornerRadius Corner => Item is MediaItem.ArtistItem ? new(16) : new(4);

    public static SearchSuggestion ForQuery(string text) => new() { Text = text };

    /// <summary>A recent search (shown with a clock instead of the magnifier).</summary>
    public static SearchSuggestion ForRecent(string text) => new() { Text = text, IsRecent = true };

    public bool IsRecent { get; private init; }
    public string QueryGlyph => IsRecent ? "\uE81C" : "\uE721";

    public static SearchSuggestion ForItem(MediaItem item) => new()
    {
        Item = item,
        Text = item.DisplayTitle,
        Detail = item switch
        {
            MediaItem.ArtistItem => Strings.T("Artist"),
            MediaItem.TrackItem t => $"{Strings.T("Song")} · {t.Track.ArtistLine}",
            MediaItem.AlbumItem a => $"{Format.AlbumKind(a.Album.Kind)} · {a.Album.ArtistLine}",
            MediaItem.PlaylistItem p => p.Playlist.Owner is { Length: > 0 } owner ? $"{Strings.T("Playlist")} · {owner}" : Strings.T("Playlist"),
            _ => "",
        },
        Artwork = item.Artwork?.Url(64),
    };

    public override string ToString() => Text;
}
