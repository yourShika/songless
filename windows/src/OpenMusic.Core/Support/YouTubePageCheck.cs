using System.Text.Json.Nodes;

namespace OpenMusic.Core;

/// <summary>
/// YouTube's pages change without notice, and what the parsers don't know they skip. This tells a page that is empty from
/// one whose songs, albums or playlists came in blocks Songless can't read, and a playlist that ended from one whose next
/// page wasn't found. Logs the blocks' names (never what is in them), each once per run. Same rules as the iPhone's
/// YouTubePageCheck (Sources/SonglessLogic).
/// </summary>
public static class YouTubePageCheck
{
    /// <summary>Blocks that only hold others; their contents are looked at.</summary>
    static readonly HashSet<string> Containers =
    [
        "singleColumnBrowseResultsRenderer", "twoColumnBrowseResultsRenderer", "tabRenderer", "sectionListRenderer",
        "itemSectionRenderer", "musicShelfRenderer", "musicPlaylistShelfRenderer", "musicCarouselShelfRenderer",
        "musicImmersiveCarouselShelfRenderer", "gridRenderer", "musicCardShelfRenderer", "tabbedSearchResultsRenderer",
    ];

    /// <summary>Entries the parsers read. Named only when a page full of them gave nothing.</summary>
    static readonly HashSet<string> Entries =
    [
        "musicResponsiveListItemRenderer", "musicTwoRowItemRenderer", "musicNavigationButtonRenderer",
        "playlistPanelVideoRenderer", "playlistPanelVideoWrapperRenderer",
    ];

    /// <summary>Not looked at: parts of an answer beside the list (a playlist's owner, an entry's menu), which say nothing
    /// about it, and podcast episodes, which the parsers skip on purpose.</summary>
    static readonly HashSet<string> Aside =
    [
        "responseContext", "header", "microformat", "frameworkUpdates", "background", "menu", "musicResponsiveHeaderRenderer",
        "musicDetailHeaderRenderer", "musicEditablePlaylistDetailHeaderRenderer", "musicMultiRowListItemRenderer",
    ];

    /// <summary>Where blocks keep their entries.</summary>
    static readonly string[] Lists = ["contents", "items", "continuationItems"];

    static readonly string[] SpokenPages = ["PODCAST", "AUDIOBOOK", "NON_MUSIC_AUDIO"];

    /// <summary>So many entries make content. Fewer can be odd ones on an otherwise empty page.</summary>
    const int ContentMinimum = 3;

    /// <summary>Takes the log lines; set by the app.</summary>
    public static Action<string>? Log { get; set; }

    /// <summary>Called once per run when YouTube changed something and no page says so itself. Set by the app.</summary>
    public static Action? OnChange { get; set; }

    static readonly Lock Gate = new();
    static bool _told;
    static readonly HashSet<string> Logged = [];

    /// <summary>The entries in a page that lead to songs, albums, artists or playlists, and how many of them are in each
    /// block the parsers don't go into, by the block's name.</summary>
    internal static (int Entries, Dictionary<string, int> Blocks) Contents(JsonObject root)
    {
        var entries = 0;
        var blocks = new Dictionary<string, int>(StringComparer.Ordinal);
        void Visit(JsonNode? node, string? block)
        {
            if (node is JsonArray list)
            {
                foreach (var item in list) Visit(item, block);
            }
            else if (node is JsonObject obj)
            {
                foreach (var (key, value) in obj)
                {
                    if (Aside.Contains(key)) continue;
                    if (value is JsonArray inner && Lists.Contains(key)) VisitEntries(inner, block);
                    else Visit(value, block);
                }
            }
        }
        void VisitEntries(JsonArray list, string? block)
        {
            foreach (var wrapper in list.OfType<JsonObject>())
            {
                foreach (var (key, value) in wrapper)
                {
                    if (Aside.Contains(key)) continue;
                    if (Containers.Contains(key)) Visit(value, block);
                    else if (!Entries.Contains(key) && HasList(value)) Visit(value, block ?? key);
                    else if (IsMusic(value))
                    {
                        entries++;
                        blocks[block ?? key] = blocks.GetValueOrDefault(block ?? key) + 1;
                    }
                }
            }
        }
        Visit(root, null);
        return (entries, blocks);
    }

    /// <summary>Whether a block holds a list of its own, directly or in the block it wraps.</summary>
    static bool HasList(JsonNode? node) =>
        node is JsonObject block && (Lists.Any(l => block[l] is JsonArray) || (block["content"] is JsonObject content && content.Any(c => HasList(c.Value))));

    /// <summary>Whether an entry leads to a song, an album, an artist or a playlist. Podcasts, audiobooks and people's own
    /// channels don't count: the parsers skip them on purpose.</summary>
    static bool IsMusic(JsonNode? entry)
    {
        bool leads = false, spoken = false;
        void Scan(JsonNode? node)
        {
            if (node is JsonArray list)
            {
                foreach (var item in list) Scan(item);
            }
            else if (node is JsonObject obj)
            {
                foreach (var (key, value) in obj)
                {
                    if (Aside.Contains(key)) continue;
                    if (value is not JsonValue v || !v.TryGetValue<string>(out var text))
                    {
                        Scan(value);
                        continue;
                    }
                    switch (key)
                    {
                        case "videoId" or "playlistId":
                            leads |= text.Length > 0;
                            break;
                        case "browseId":
                            var page = PageType(obj);
                            if (text.StartsWith("MPED", StringComparison.Ordinal) || text.StartsWith("MPSP", StringComparison.Ordinal) ||
                                SpokenPages.Any(s => page.Contains(s, StringComparison.Ordinal))) spoken = true;
                            // Not the app's own pages (FEmusic_…) either: tabs and filters.
                            else if (text.Length > 0 && !text.StartsWith("FEmusic", StringComparison.Ordinal) && !page.Contains("USER_CHANNEL", StringComparison.Ordinal)) leads = true;
                            break;
                        case "musicVideoType":
                            spoken |= text == "MUSIC_VIDEO_TYPE_PODCAST_EPISODE";
                            break;
                        case "text":
                            spoken |= text == "Episode";
                            break;
                    }
                }
            }
        }
        Scan(entry);
        return leads && !spoken;
    }

    static string PageType(JsonObject endpoint) =>
        endpoint["browseEndpointContextSupportedConfigs"] is JsonObject context && context["browseEndpointContextMusicConfig"] is JsonObject config &&
        config["pageType"] is JsonValue v && v.TryGetValue<string>(out var type) ? type : "";

    /// <summary>
    /// After reading a page: whether it came with content and nothing of it could be read (<paramref name="read"/>: how
    /// many entries were). Then, or when only single blocks were skipped, their names go to the log.
    /// </summary>
    public static bool IsUnreadable(JsonObject root, int read, string page)
    {
        var (entries, blocks) = Contents(root);
        if (read > 0)
        {
            foreach (var (block, count) in blocks.OrderBy(b => b.Key, StringComparer.Ordinal))
            {
                if (!Entries.Contains(block) && count >= ContentMinimum) LogOnce($"{page}: skipped a block Songless doesn't know: {block}");
            }
            return false;
        }
        if (entries < ContentMinimum) return false;
        LogOnce($"{page}: {entries} entries, none readable; blocks: {string.Join(", ", blocks.Keys.Order(StringComparer.Ordinal).Take(12))}");
        return true;
    }

    // Long playlists

    /// <summary>Playlists come about 100 entries a page.</summary>
    const int FullPage = 90;
    const int MissingMinimum = 50;

    /// <summary>The first page and the first one after it come in different forms. Once both led on, Songless reads both, and
    /// a later page without a next one is the end YouTube gives.</summary>
    const int LastUnprovenPage = 2;

    /// <summary>Whether a playlist that has no next page stopped too early: it ended on page 1 or 2 (<paramref name="page"/>
    /// counts from 1), that page was a full one, and a fifth of the songs its header counts (at least 50) are missing. Fewer
    /// are normal: removed and private videos count too.</summary>
    public static bool EndedEarly(int page, int onPage, int loaded, int total)
    {
        var missing = total - loaded;
        return page <= LastUnprovenPage && onPage >= FullPage && missing >= MissingMinimum && missing * 5 >= total;
    }

    /// <summary>A playlist's last page (<paramref name="answer"/>) was read: logs songs that didn't come, and tells the
    /// listener (<see cref="OnChange"/>) when the list ended early.</summary>
    public static void NoteEnd(int page, int onPage, int loaded, int total, JsonObject answer)
    {
        if (loaded >= total) return;
        var unread = Continuations(answer);
        LogOnce($"playlist: {loaded} of {total} songs came; ended on page {page} ({onPage} songs), " +
            (unread.Count == 0 ? "no continuation left" : $"continuation not read: {string.Join(", ", unread.Take(4))}"));
        if (EndedEarly(page, onPage, loaded, total)) Tell();
    }

    /// <summary>Where an answer holds something that leads on: the last five keys on the way there, never a value. A first
    /// page always has the one for the suggestions below the list (sectionListRenderer.continuations).</summary>
    internal static List<string> Continuations(JsonObject answer)
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var path = new List<string>();
        bool Visit(JsonNode? node)
        {
            var any = false;
            if (node is JsonArray list)
            {
                foreach (var item in list) any |= Visit(item);
            }
            else if (node is JsonObject obj)
            {
                foreach (var (key, value) in obj)
                {
                    // A key that isn't a plain name could be an id.
                    path.Add(key.All(char.IsAsciiLetter) ? key : "?");
                    var held = Visit(value);
                    // The entry for the next page counts even when its token has a name Songless doesn't know.
                    var here = !held && (key == "continuationItemRenderer" || (IsTokenKey(key) && value is JsonValue v && v.TryGetValue<string>(out var text) && text.Length > 0));
                    if (here) found.Add(string.Join(".", path.TakeLast(5)));
                    any |= held || here;
                    path.RemoveAt(path.Count - 1);
                }
            }
            return any;
        }
        Visit(answer);
        return [.. found];
    }

    static bool IsTokenKey(string key) => key == "token" || key.Contains("continuation", StringComparison.OrdinalIgnoreCase);

    /// <summary>Tells the listener (<see cref="OnChange"/>), once per run: something of YouTube's is missing where the page
    /// itself can't say so, because another service or another page filled it.</summary>
    public static void Tell()
    {
        lock (Gate)
        {
            if (_told) return;
            _told = OnChange != null;
        }
        OnChange?.Invoke();
    }

    /// <summary>For a page merged from several services that shows something: a service that failed is only left out, so this
    /// tells when YouTube's pages were the reason.</summary>
    public static void TellIf(Exception? failure)
    {
        if (failure is YouTubeChangedException) Tell();
    }

    static void LogOnce(string text)
    {
        lock (Gate)
        {
            if (!Logged.Add(text)) return;
        }
        Log?.Invoke("youtube: " + text);
    }

    internal static void Reset()
    {
        lock (Gate)
        {
            _told = false;
            Logged.Clear();
        }
    }
}
