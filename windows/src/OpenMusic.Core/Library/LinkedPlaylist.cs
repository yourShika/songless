using System.Text.Json.Serialization;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessLogic/LinkedPlaylist.swift; both run Fixtures/linked-playlists.json. Keep Linked: a Songless
// playlist that follows a playlist on a service (collection "link", hub/PROTOCOL.md 7a). One way only: new songs there
// come in, nothing is ever written to the service.

/// <summary>What happens here to a song that was removed there.</summary>
public enum LinkRemoval
{
    /// <summary>Songless shows them, and the listener chooses.</summary>
    Ask,
    Keep,
    Remove,
}

public sealed record LinkSource
{
    public required string Provider { get; init; }
    public required string Id { get; init; }
    public required string Title { get; init; }
}

/// <summary>What a linked playlist follows and how far it got, as the hub and the backup carry it. The id is the
/// playlist's.</summary>
public sealed record PlaylistLink
{
    public required LinkSource Source { get; init; }
    /// <summary>A <see cref="LinkRemoval"/> in lower case, or one of a later version (which counts as ask).</summary>
    public string Removed { get; init; } = "ask";
    /// <summary>Also look by itself, at most once a day. Off until the listener turns it on.</summary>
    [JsonConverter(typeof(YesNo))] public bool? Daily { get; init; }
    /// <summary>When the playlist there was last compared, Unix ms.</summary>
    [JsonConverter(typeof(SharedTimeOrNull))] public long? Checked { get; init; }
    /// <summary>What the service calls that version of the playlist, when it says: the same one needs no second look.</summary>
    [JsonConverter(typeof(TextOrNull))] public string? Version { get; init; }
    /// <summary>The songs that were there then. What isn't among them and is in the playlist is the listener's own.</summary>
    [JsonConverter(typeof(IdsOrNull))] public IReadOnlyList<string>? Songs { get; init; }
    /// <summary>Songs that were there too, but the playlist here had them already when they appeared there: they stay the
    /// listener's own, and are never asked about nor removed.</summary>
    [JsonConverter(typeof(IdsOrNull))] public IReadOnlyList<string>? Own { get; init; }
    /// <summary>Songs that are no longer there and wait for the listener's choice.</summary>
    [JsonConverter(typeof(IdsOrNull))] public IReadOnlyList<string>? Gone { get; init; }

    /// <summary>The collection; its ids are the playlists'. Each holds the ids of all its songs.</summary>
    [JsonIgnore] public static SharedSpec<PlaylistLink> Shared { get; } = new("link", PlaylistRecordsJson.Default.PlaylistLink, Cap: 200, WhenFull.Refuse);

    [JsonIgnore] public LinkRemoval Removal => Removed switch { "keep" => LinkRemoval.Keep, "remove" => LinkRemoval.Remove, _ => LinkRemoval.Ask };

    public static string NameOf(LinkRemoval removal) => removal.ToString().ToLowerInvariant();

    /// <summary>More songs than that a link doesn't follow: its record has to fit the hub's.</summary>
    public const int MostSongs = 10_000;
    /// <summary>Opening the playlist looks again after this long (ms), and by itself after a day.</summary>
    public const long OpenedAgain = 30 * 60_000;
    public const long DailyAgain = 24 * 3_600_000;

    /// <summary>Whether it is time to look (Unix ms). A time in the future (a clock that was wrong) counts as long
    /// ago.</summary>
    /// <param name="tried">When this device last looked by itself, with or without success: once a day is once a
    /// day.</param>
    public bool IsDue(long now, bool opened, long? tried = null)
    {
        return opened ? IsOver(Checked, OpenedAgain) : Daily == true && IsOver(Checked, DailyAgain) && IsOver(tried, DailyAgain);
        bool IsOver(long? last, long after) => last is not { } at || at > now || now - at >= after;
    }

    /// <summary>What looking found.</summary>
    /// <param name="Add">New there: they come in at the end, in their order.</param>
    /// <param name="Remove">Removed there, and to be removed here.</param>
    /// <param name="Link">The link as it is after that.</param>
    public sealed record Change(IReadOnlyList<Track> Add, IReadOnlyList<string> Remove, PlaylistLink Link)
    {
        public bool IsEmpty => Add.Count == 0 && Remove.Count == 0;
    }

    /// <summary>Compares what is there now with what was there last time.</summary>
    /// <param name="there">The playlist's songs on the service.</param>
    /// <param name="isWhole">All of them were loaded. With a part, songs come in, but none counts as removed.</param>
    /// <param name="here">The ids of the songs in the Songless playlist.</param>
    public Change Compare(IEnumerable<Track> there, bool isWhole, IEnumerable<string> here, string? version, long now)
    {
        var songs = there.Where(t => !t.IsNameOnly).DistinctBy(t => t.Id).ToList();
        var ids = songs.Select(t => t.Id).ToList();
        var last = Songs ?? [];
        var wasOwn = (Own ?? []).ToHashSet(StringComparer.Ordinal);
        var known = last.Concat(wasOwn).ToHashSet(StringComparer.Ordinal);
        var mine = here.ToHashSet(StringComparer.Ordinal);
        var current = ids.ToHashSet(StringComparer.Ordinal);
        // A playlist that is empty all of a sudden was made private, or the service said nothing: no reason to lose songs.
        isWhole = isWhole && !(ids.Count == 0 && known.Count > 0);
        var add = songs.Where(t => !known.Contains(t.Id) && !mine.Contains(t.Id)).ToList();
        // One that waited and is back came from there.
        var asked = (Gone ?? []).ToHashSet(StringComparer.Ordinal);
        bool IsOwn(string id) => wasOwn.Contains(id) || !known.Contains(id) && mine.Contains(id) && !asked.Contains(id);
        if (!isWhole)
        {
            List<string> all = [.. last.Concat(wasOwn).Concat(ids.Where(id => !known.Contains(id))).Take(MostSongs)];
            return new Change(add, [], this with { Checked = now, Version = null, Songs = [.. all.Where(id => !IsOwn(id))], Own = OrNull(all.Where(IsOwn)) });
        }
        var waiting = (Gone ?? []).Where(id => mine.Contains(id) && !current.Contains(id)).ToList();
        List<string> gone = [.. waiting, .. last.Where(id => mine.Contains(id) && !current.Contains(id) && !waiting.Contains(id))];
        var kept = ids.Take(MostSongs).ToList();
        return new Change(add, Removal == LinkRemoval.Remove ? gone : [], this with
        {
            Checked = now, Version = version, Songs = [.. kept.Where(id => !IsOwn(id))], Own = OrNull(kept.Where(IsOwn)), Gone = Removal == LinkRemoval.Ask ? OrNull(gone) : null,
        });
    }

    private static IReadOnlyList<string>? OrNull(IEnumerable<string> ids) => ids.ToList() is { Count: > 0 } list ? list : null;

    /// <summary>The listener's choice for songs that are removed there. "Remove" also takes the ones that were
    /// waiting, "keep" lets them stay.</summary>
    /// <returns>The link, and the songs to take out now.</returns>
    public (PlaylistLink Link, IReadOnlyList<string> Remove) With(LinkRemoval removal)
    {
        var next = this with { Removed = NameOf(removal) };
        return removal == LinkRemoval.Ask ? (next, []) : (next with { Gone = null }, removal == LinkRemoval.Remove ? Gone ?? [] : []);
    }

    /// <summary>The listener chose for songs that are no longer there (kept or removed): they aren't asked about
    /// again.</summary>
    public PlaylistLink Settle(IEnumerable<string> ids)
    {
        return this with { Gone = OrNull((Gone ?? []).Except(ids)) };
    }
}
