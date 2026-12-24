using System.Text.Json;
using System.Text.Json.Serialization;
using OpenMusic.Core.Suggestions;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessHubKit/OwnRecords.swift; both run Fixtures/shared-records.json, own (hub/PROTOCOL.md 7a).

/// <summary>Which service's song a file of the listener's is, on every device the same.</summary>
public sealed record OwnLink
{
    [JsonConverter(typeof(SuggestedTrack))] public Track? Song { get; init; }
    /// <summary><c>hand</c>: the listener chose it. Everything else was found.</summary>
    public string? By { get; init; }
    /// <summary>No match, on purpose.</summary>
    public bool? None { get; init; }
    /// <summary>Unix ms.</summary>
    [JsonConverter(typeof(SharedTime))] public long At { get; init; }

    /// <summary>Records Songless writes by itself, so not in a Private Session. <c>own-files.json</c> has each match too: what the
    /// cap pushes out here still counts there.</summary>
    public static SharedSpec<OwnLink> Shared { get; } = new("own", OwnLinkJson.Default.OwnLink, Cap: 5000, IsAutomatic: true);

    public static OwnLink Of(OwnMatch match, long at) =>
        new() { Song = match.Song, By = match.ByHand ? "hand" : "auto", None = match.Song is null ? true : null, At = at };

    /// <summary>The match in a record; null: it has none this version knows.</summary>
    /// <param name="changedAt">When the record changed (Unix ms).</param>
    public OwnMatch? Match(long changedAt) =>
        None == true ? new OwnMatch(null, By == "hand", changedAt / 1000) : Song is { IsOwn: false } song ? new OwnMatch(song, By == "hand", changedAt / 1000) : null;

    /// <summary>The match that counts, of the one here and the shared one.</summary>
    /// <param name="shared">The record as it is now, null: none.</param>
    /// <param name="removedAt">When the record was removed (Unix ms). Null: never, or only the cap pushed it out.</param>
    /// <returns>Null: none, so the song may be looked for. <c>Writes</c>: the one here goes into the collection again, as made by
    /// hand, so that it is the later one.</returns>
    public static (OwnMatch? Match, bool Writes) Settled(OwnMatch? here, OwnMatch? shared, long? removedAt)
    {
        if (shared is null) return (here is not null && removedAt / 1000 is { } removed && here.At <= removed ? null : here, false);
        // The collection only knows "the later one wins"; a chosen match goes before one that was found, however late that comes.
        if (here is { ByHand: true } && (!shared.ByHand || here.At > shared.At)) return (here, true);
        return (shared, false);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(OwnLink))]
internal sealed partial class OwnLinkJson : JsonSerializerContext;

/// <summary>The matches of the listener's files: kept on this device (<see cref="OwnLibrary"/>) and shared
/// (<see cref="OwnLink.Shared"/>), always the same on both.
/// Single-threaded: use from the UI thread, like the stores.</summary>
public sealed class OwnLinks
{
    private readonly OwnLibrary _library;
    private readonly SharedRecordStore _store;
    private readonly SharedCollection<OwnLink> _shared;

    public OwnLinks(OwnLibrary library, SharedRecordStore store)
    {
        _library = library;
        _store = store;
        _shared = store.Get(OwnLink.Shared);
        _shared.Changed += change =>
        {
            foreach (var id in change.Ids) Settle(id);
        };
        foreach (var song in library.All.ToList()) Settle(song.Id);
    }

    /// <summary>The match of a song of <see cref="ProviderId.Local"/>, also of one this device never had the file of: the shared
    /// one, else the one here, else what the song brought along.</summary>
    public OwnMatch? Of(Track song) =>
        song.IsOwn ? Shared(song.Id) ?? _library.Song(song.Id)?.Link ?? (_shared.RemovedAt(song.Id) is null ? OwnShare.Brought(song) : null) : null;

    /// <summary>The listener chose another match, or took it away: what was looked up with the one before goes. The song's
    /// id.</summary>
    public event Action<string>? Changed;

    /// <summary>No match, on purpose (Remove Match): nothing is looked for by itself any more.</summary>
    public bool HasNone(Track song) => Of(song) is { Song: null };

    /// <summary>Of a song that <see cref="HasNone"/> only the file's own lyrics count, unless Get Covers and Lyrics found some
    /// since.</summary>
    public bool HasOnlyItsWords(Track song) => HasNone(song) && _library.Song(song.Id)?.Text is (null or OwnSong.Embedded or OwnSong.Beside);

    /// <summary>A sure answer. It is shared only where nothing is, and not in a Private Session.</summary>
    public void Found(string id, Track song)
    {
        if (Shared(id) is not null || _library.Song(id)?.Link is not null) return;
        var now = _store.Now();
        var match = new OwnMatch(song, ByHand: false, now / 1000);
        _library.SetLink(id, match);
        _shared.Set(id, OwnLink.Of(match, now));
    }

    /// <summary>The listener chose a match, or none (null): then the names taken from it and the lyrics that were looked up go
    /// too, and the file's own stay.</summary>
    public void Choose(string id, Track? song)
    {
        var now = _store.Now();
        var match = new OwnMatch(song, ByHand: true, now / 1000);
        _library.SetLink(id, match);
        if (song is null)
        {
            _library.SetNames(id, null);
            if (_library.Song(id)?.Text is not (null or OwnSong.Embedded or OwnSong.Beside)) _library.SetText(id, null);
        }
        _shared.Set(id, OwnLink.Of(match, now), byHand: true);
        Changed?.Invoke(id);
    }

    /// <summary>Match Automatically: the match goes, here and on every device, and the song may be looked for again.</summary>
    public void Forget(string id)
    {
        _library.SetLink(id, null);
        _shared.Remove(id);
        Changed?.Invoke(id);
    }

    /// <summary>A song that was just added: what other devices know of it counts at once.</summary>
    public void Settle(string id)
    {
        if (_library.Song(id) is not { } song) return;
        var (match, writes) = OwnLink.Settled(song.Link, Shared(id), _shared.RemovedAt(id));
        if (!Same(match, song.Link)) _library.SetLink(id, match);
        if (writes) _shared.Set(id, OwnLink.Of(match!, _store.Now()), byHand: true);
    }

    private OwnMatch? Shared(string id) => _shared.Get(id)?.Match(_shared.ChangedAt(id) ?? 0);

    /// <summary>Later alone is a change too: the next removal is compared with it.</summary>
    private static bool Same(OwnMatch? a, OwnMatch? b) => a is null ? b is null : b is not null && a.ByHand == b.ByHand && a.At == b.At && a.Song?.Id == b.Song?.Id;
}
