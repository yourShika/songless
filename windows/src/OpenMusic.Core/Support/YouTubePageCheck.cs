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
        "musicMultiRowListItemRenderer", "playlistPanelVideoRenderer", "playlistPanelVideoWrapperRenderer",
    ];

    /// <summary>Parts of an answer that aren't the list: what they link to (a playlist's owner, its radio) says nothing
    /// about it.</summary>
    static readonly HashSet<string> Aside =
    [
        "responseContext", "header", "microformat", "frameworkUpdates", "background", "musicResponsiveHeaderRenderer",
        "musicDetailHeaderRenderer", "musicEditablePlaylistDetailHeaderRenderer",
    ];

    /// <summary>So many different songs, albums or playlists make content; an empty page links to one or two at most.</summary>
    const int ContentMinimum = 3;

    /// <summary>Takes the log lines; set by the app.</summary>
    public static Action<string>? Log { get; set; }

    /// <summary>Called once per run when YouTube changed something and no page says so itself. Set by the app.</summary>
    public static Action? OnChange { get; set; }

    static readonly Lock Gate = new();
    static bool _told;
    static readonly HashSet<string> Logged = [];

    /// <summary>The ids in a page, and those in each block the parsers don't go into, by the block's name.</summary>
    internal static (HashSet<string> Ids, Dictionary<string, HashSet<string>> Blocks) Contents(JsonObject root)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var blocks = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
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
                    if (key is "videoId" or "browseId" or "playlistId" && value is JsonValue v && v.TryGetValue<string>(out var id))
                    {
                        // The app's own pages (FEmusic_…): tabs and filters, not entries.
                        if (id.Length == 0 || id.StartsWith("FEmusic", StringComparison.Ordinal)) continue;
                        ids.Add(id);
                        if (block != null) blocks[block].Add(id);
                    }
                    else if (block == null && !Containers.Contains(key) &&
                             (key.EndsWith("Renderer", StringComparison.Ordinal) || key.EndsWith("ViewModel", StringComparison.Ordinal)))
                    {
                        blocks.TryAdd(key, new HashSet<string>(StringComparer.Ordinal));
                        Visit(value, key);
                    }
                    else
                    {
                        Visit(value, block);
                    }
                }
            }
        }
        Visit(root, null);
        return (ids, blocks);
    }

    /// <summary>
    /// After reading a page: whether it came with content and nothing of it could be read (<paramref name="read"/>: how
    /// many entries were). Then, or when only single blocks were skipped, their names go to the log.
    /// </summary>
    public static bool IsUnreadable(JsonObject root, int read, string page)
    {
        var (ids, blocks) = Contents(root);
        if (read > 0)
        {
            foreach (var (block, inBlock) in blocks.OrderBy(b => b.Key, StringComparer.Ordinal))
            {
                if (!Entries.Contains(block) && inBlock.Count >= ContentMinimum) LogOnce($"{page}: skipped a block Songless doesn't know: {block}");
            }
            return false;
        }
        if (ids.Count < ContentMinimum) return false;
        var names = blocks.Where(b => b.Value.Count > 0).Select(b => b.Key).Order(StringComparer.Ordinal).Take(12).ToList();
        LogOnce($"{page}: {ids.Count} entries, none readable; blocks: {(names.Count == 0 ? "none" : string.Join(", ", names))}");
        return true;
    }

    // Long playlists

    /// <summary>Playlists come about 100 entries a page.</summary>
    const int FullPage = 90;
    const int MissingMinimum = 50;

    /// <summary>Whether a playlist that has no next page stopped too early: its last page was a full one, and a fifth of the
    /// songs its header counts (at least 50) are missing. Fewer are normal: removed and private videos count too.</summary>
    public static bool EndedEarly(int onPage, int loaded, int total)
    {
        var missing = total - loaded;
        return onPage >= FullPage && missing >= MissingMinimum && missing * 5 >= total;
    }

    /// <summary>A playlist's last page was read: logs songs that didn't come, and tells the listener
    /// (<see cref="OnChange"/>) when the list ended early.</summary>
    public static void NoteEnd(int onPage, int loaded, int total)
    {
        if (loaded >= total) return;
        LogOnce($"playlist: {loaded} of {total} songs came");
        if (!EndedEarly(onPage, loaded, total)) return;
        lock (Gate)
        {
            if (_told) return;
            _told = OnChange != null;
        }
        OnChange?.Invoke();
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
