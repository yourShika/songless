using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>One line of the command palette.</summary>
/// <param name="Kind">What it is, at the line's end ("Page", "Playlist"), already translated.</param>
/// <param name="Also">Further words it's found by: the English name, an artist.</param>
public sealed record PaletteItem(string Title, string Detail, string Kind, string Glyph, Action Run)
{
    public string Also { get; init; } = "";
    /// <summary>What is on a page of Settings, in English: the one that fits what is typed stands under the page's name.</summary>
    public IReadOnlyList<string> Parts { get; init; } = [];
    /// <summary>Opens a page of Settings where one of its <see cref="Parts"/> is.</summary>
    public Action<string>? RunAt { get; init; }
    /// <summary>The shortcut that does the same, as people read it ("Strg+L").</summary>
    public string Keys { get; init; } = "";
    public Uri? Artwork { get; init; }
    /// <summary>A song: Ctrl+Enter plays it next, Alt+Enter adds it to the queue.</summary>
    public Track? Song { get; init; }
    /// <summary>Added to how well it fits: what the app does comes before a song of the same name.</summary>
    public double Bonus { get; init; }
}

/// <summary>What the command palette (Ctrl+K) offers: what the app can do, its pages and settings, the playlists of every
/// service, songs heard lately, and the search. Everything is at hand already; nothing is asked of a service.</summary>
public static class PaletteItems
{
    /// <summary>So many lines are shown while something is typed.</summary>
    private const int Limit = 30;
    private const int RecentSongs = 300;

    private static AppServices S => App.Services;
    private static ShellPage Shell => ShellPage.Current;
    private static string T(string english) => Strings.T(english);

    /// <summary>Everything, gathered once when the palette opens.</summary>
    public static IReadOnlyList<PaletteItem> Gather() => [.. Pages(), .. Actions(), .. Songs(), .. Playlists(), .. Settings()];

    /// <summary>The lines for what is typed, best first, with the search at the end.</summary>
    public static IReadOnlyList<PaletteItem> Find(IReadOnlyList<PaletteItem> all, string typed)
    {
        typed = typed.Trim();
        if (typed.Length == 0)
        {
            // Before anything is typed: where one can go, what one can do, and the last songs.
            var songs = 0;
            return all.Where(i => i.Bonus > 0 || (i.Song is not null && songs++ < 8)).ToList();
        }
        var found = all.Select((item, order) => (item, order, score: FuzzyMatch.Score(typed, item.Title, $"{item.Detail} {item.Also}")))
            .Where(x => x.score is not null)
            .OrderByDescending(x => x.score + x.item.Bonus).ThenBy(x => x.order)
            .Take(Limit).Select(x => Named(x.item, typed)).ToList();
        found.Add(new PaletteItem(Strings.F("Search for “{0}”", typed), "", T("Search"), "\uE721", () => Shell.SearchFor(typed)));
        return found;
    }

    /// <summary>A page of Settings says which of its settings was found, unless its own name was.</summary>
    private static PaletteItem Named(PaletteItem item, string typed)
    {
        if (item.Parts.Count == 0 || FuzzyMatch.Score(typed, item.Title, "") is not null) return item;
        var best = item.Parts.Select(p => (Part: p, Score: Math.Max(FuzzyMatch.Score(typed, T(p), "") ?? -1, FuzzyMatch.Score(typed, p, "") ?? -1))).MaxBy(p => p.Score);
        return best.Score < 0 ? item : item with { Detail = T(best.Part), Run = item.RunAt is { } at ? () => at(best.Part) : item.Run };
    }

    private static PaletteItem Page(string english, string glyph, string tag, string? shortcut = null) =>
        new(T(english), "", T("Page"), glyph, () => Shell.Navigate(tag)) { Also = english, Keys = shortcut is null ? "" : Shortcuts.KeysFor(shortcut), Bonus = 6 };

    private static IEnumerable<PaletteItem> Pages() =>
    [
        .. S.Sync.IsAvailable ? [Page("Play in Sync", SyncService.Glyph, "sync")] : Array.Empty<PaletteItem>(),
        Page("Home", "\uE80F", "home", "home"),
        Page("Search", "\uE721", "search", "browse"),
        Page("Library", "\uE8F1", "library", "library"),
        Page("History", "\uE81C", "history", "history"),
        Page("Stats", "\uE9D2", "stats"),
        Page("Downloads", "\uE896", "downloads"),
        Page("Your Files", Controls.BrandMarks.YourFilesGlyph, "own"),
        new(T("Smart Downloads"), T("Downloads"), T("Settings"), "\uE945", () => Shell.Navigate("settings", "downloads")) { Also = "Smart Downloads", Bonus = 4 },
        Page("Liked Songs", "\uEB51", "liked"),
        Page("Songs", "\uEC4F", "songs"),
        Page("Albums", "\uE93C", "albums"),
        Page("Artists", "\uE77B", "artists"),
        Page("Recently Added", "\uE823", "recent"),
        Page("Radio", "\uEC05", "radio"),
        Page("Your Mix", "\uE8D6", "yourmix"),
        Page("Finds", "\uE734", "finds"),
        Page("Release Radar", "\uE789", "radar"),
        Page("Recently Deleted", "\uE74D", "deleted"),
        Page("Devices", "\uE772", "devices", "devices"),
        Page("Party", PartyService.Glyph, "party"),
        Page("Settings", "\uE713", "settings", "settings"),
    ];

    /// <summary>The shortcuts that are pages above, or the palette itself.</summary>
    private static readonly HashSet<string> NotActions = ["home", "browse", "library", "history", "devices", "settings", "close", "help2", "palette"];

    private static PaletteItem Act(string english, string glyph, Action run, string also = "") =>
        new(T(english).TrimEnd('…'), "", T("Command"), glyph, run) { Also = $"{english} {also}", Bonus = 6 };

    private static IEnumerable<PaletteItem> Actions()
    {
        foreach (var s in Shortcuts.All)
            if (!NotActions.Contains(s.Id))
                yield return Act(s.Action, GlyphFor(s.Id), s.Run, s.Id == "queue" ? $"queue {T("Add to Queue")}" : "") with { Keys = Shortcuts.KeysText(s.Keys) };
        if (S.Player.Current is { } song)
        {
            yield return Act("Add to Playlist", MediaMenus.AddToPlaylistGlyph, () => _ = MediaMenus.AddToPlaylistAsync([song])) with { Detail = song.DisplayTitle };
            yield return Act("Go to Artist", MediaMenus.ArtistGlyph, () => _ = MediaMenus.GoToArtistAsync(song)) with { Detail = song.ArtistLine };
            if (song.Album is { } album)
                yield return Act("Go to Album", MediaMenus.AlbumGlyph, () => _ = MediaMenus.GoToAlbumAsync(song)) with { Detail = album.Title };
            yield return Act("Choose Lyrics…", "\uE90A", () => _ = Controls.LyricsVersionsDialog.ShowAsync(Shell.XamlRoot, song)) with { Detail = song.DisplayTitle };
            yield return Act("Translate Lyrics", "\uF2B7", () => S.Lyrics.SetTranslates(!S.Settings.Values.LyricsTranslate)) with { Detail = T(S.Settings.Values.LyricsTranslate ? "On" : "Off") };
            yield return Act("Start Radio", "\uEC05", () => _ = MediaMenus.StartTrackRadioAsync(song)) with { Detail = song.DisplayTitle };
            // The panel opens on the bar, so only while that shows this PC's song.
            if (Shell.ShowsOwnSong && S.Player.CanSetTempo)
                yield return Act("Tempo & Pitch", MediaMenus.TempoGlyph, () => Shell.ShowTempo(), "speed") with { Detail = song.DisplayTitle };
            yield return Act("Share as Picture…", "\uE91B", () => _ = Controls.NowPlayingCardDialog.ShowAsync(song)) with { Detail = song.DisplayTitle };
        }
        if (S.Suggestions.CanContinue) yield return Act("Continue Listening", "\uE768", () => S.Suggestions.ContinueNewest());
        if (OpenMusic.Core.Library.ListeningStats.RecapYears(S.PlayLog.Plays) is [var year, ..])
        {
            var title = year.ToString(System.Globalization.CultureInfo.InvariantCulture);
            yield return new PaletteItem(Strings.F("Recap {0}", title), "", T("Command"), "\uE735", () => Shell.ShowRecap(year)) { Also = "recap", Bonus = 4 };
        }
        yield return Act("Import Playlist File…", "\uE8B5", () => _ = PlaylistTransfer.ImportAsync());
        yield return Act("Playlist from Text or Picture…", "\uE8C8", () => _ = SongListImport.ShowAsync());
        yield return Act("Import Listening History…", "\uE8B5", () => _ = HistoryImport.ShowAsync());
        yield return Act("New Smart Playlist…", MediaMenus.SmartGlyph, () => Shell.Navigate("smart"));
        yield return Act("New Folder…", MediaMenus.NewFolderGlyph, () => _ = MediaMenus.NewFolderAsync());
    }

    private static string GlyphFor(string shortcut) => shortcut switch
    {
        "playpause" => "\uE768",
        "next" => "\uE893",
        "previous" => "\uE892",
        "forward" => "\uEB9D",
        "back" => "\uEB9E",
        "volumeup" => "\uE995",
        "volumedown" => "\uE993",
        "mute" => "\uE74F",
        "like" => "\uEB51",
        "shuffle" => "\uE8B1",
        "repeat" => "\uE8EE",
        "newplaylist" => "\uE710",
        "undo" => "\uE7A7",
        "search" => "\uE721",
        "refresh" => "\uE72C",
        "nowplaying" => "\uE8D6",
        "lyrics" => "\uE90A",
        "queue" => "\uE90B",
        "mini" => "\uE8A7",
        "fullscreenlyrics" => "\uE740",
        "goback" => "\uE72B",
        "goforward" => "\uE72A",
        "help" => "\uE765",
        "streaminfo" => "\uE946",
        _ => "\uE756",
    };

    private static IEnumerable<PaletteItem> Settings() =>
        OpenMusic.App.Pages.SettingsPage.Sections().Select(s => new PaletteItem(s.Title, s.Caption, T("Settings"), s.Glyph, () => Shell.Navigate("settings", s.Key)) { Also = string.Join(' ', s.Also.SelectMany(p => new[] { T(p), p }).Prepend(s.Key).Distinct()), Parts = s.Also, Bonus = 4,
            RunAt = part => Shell.Navigate("settings", OpenMusic.App.Pages.SettingsPage.PlaceOf(s.Key, part)) });

    private static IEnumerable<PaletteItem> Playlists()
    {
        foreach (var mix in S.Mixes.Sorted)
            yield return new PaletteItem(mix.Title, MediaMenus.KindOf(mix), T("Playlist"), "\uE8D6", () => Shell.Navigate("mix", mix.Id.ToString()))
            {
                Artwork = mix.Covers(120).FirstOrDefault(), Bonus = 2,
            };
        foreach (var service in LibraryPlaylists.Services)
            foreach (var playlist in LibraryPlaylists.Known(service.Id))
                yield return new PaletteItem(playlist.Title, service.Id.DisplayName(), T("Playlist"), "\uE142", () => Shell.Open(new MediaItem.PlaylistItem(playlist)))
                {
                    Artwork = playlist.Artwork?.Url(120), Bonus = 2,
                };
    }

    private static IEnumerable<PaletteItem> Songs()
    {
        var seen = new HashSet<string>();
        foreach (var played in S.Player.ListeningHistory)
        {
            if (seen.Count >= RecentSongs) yield break;
            var song = played.Track;
            if (!seen.Add(AppServices.PageId(song.Provider, song.Id))) continue;
            yield return new PaletteItem(song.DisplayTitle, song.ArtistLine, T("Song"), "\uEC4F", () => S.Player.Play(song))
            {
                Artwork = song.Artwork?.Url(120), Song = song, Also = song.Album?.Title ?? "",
            };
        }
    }
}
