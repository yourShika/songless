using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Suggestions;

namespace OpenMusic.App.Services;

/// <summary>Finds: songs Songless picked and the listener heard to the end, until they keep them or let them go.</summary>
public sealed partial class SuggestionCenter
{
    private SharedCollection<FindRecord> _found = null!;
    /// <summary>The list's songs by title and artist, so another service's copy isn't found again.</summary>
    private HashSet<string>? _foundKeys;

    public event Action? FindsChanged;

    private void StartFinds()
    {
        _found = S.SharedRecords.Get(SuggestionSpecs.Find);
        _found.Changed += _ => OnUI(() =>
        {
            _foundKeys = null;
            FindsChanged?.Invoke();
        });
        BlocksChanged += () => FindsChanged?.Invoke();
        LikedSongs.Changed += () => FindsChanged?.Invoke();
        S.Player.OnHeardMost = Heard;
    }

    /// <summary>The songs to decide about, newest first. One liked or blocked since is decided.</summary>
    public IReadOnlyList<Track> Found => [.. _found.All.Where(f => f.Value is { State: FindState.New, Track: not null })
        .OrderByDescending(f => f.Value.At).ThenBy(f => f.Key, StringComparer.Ordinal).Select(f => f.Value.Track!)
        .Where(t => !LikedSongs.IsLiked(t) && !Blocks.Blocks(t)).Take(Finds.Shown)];

    private void Heard(QueueEntry entry)
    {
        if (!S.Settings.Values.Finds || !WasSuggested(entry)) return;
        var track = entry.Track;
        var key = ShuffleDiscovery.Key(track);
        _foundKeys ??= _found.All.Values.Select(f => f.Track).OfType<Track>().Select(ShuffleDiscovery.Key).ToHashSet(StringComparer.Ordinal);
        var known = new Finds.Known(
            IsListed: _found.Contains(SongKey.Of(track)) || _foundKeys.Contains(key),
            IsLiked: LikedSongs.IsLiked(track),
            IsInPlaylist: S.Mixes.All.Any(m => m.Tracks.Any(t => t.Id == track.Id || ShuffleDiscovery.Key(t) == key)),
            IsBlocked: Blocks.Blocks(track));
        if (Finds.IsFind(suggested: true, known)) _found.Set(SongKey.Of(track), new FindRecord { Track = track, At = Now });
    }

    private bool WasSuggested(QueueEntry entry) => entry switch
    {
        { IsUserQueued: true } => false,
        { IsAutoplay: true } or { IsDiscovery: true } => true,
        // A radio's own song is the listener's choice.
        { Context: { Kind: PlaybackContextKind.Radio } radio } => radio.Id != entry.Track.ProviderID,
        { Context: { Kind: PlaybackContextKind.Other, Id: { } id } } when IsYourMix(id) =>
            _daily.Get(id[DailyPrefix.Length..]) is { } mix && mix.Fresh.Contains(entry.Track.Id),
        _ => false,
    };

    /// <summary>Says what became of finds; returns how they were, for Undo.</summary>
    public IReadOnlyDictionary<string, FindRecord> Decide(IEnumerable<Track> songs, FindState state)
    {
        var before = songs.Select(SongKey.Of).Distinct().Select(id => (Id: id, Record: _found.Get(id))).Where(f => f.Record is not null)
            .ToDictionary(f => f.Id, f => f.Record!, StringComparer.Ordinal);
        _found.Set(before.Select(f => KeyValuePair.Create(f.Key, f.Value with { State = state })), byHand: true);
        return before;
    }

    /// <summary>Songs the listener put into a playlist: a find among them is kept.</summary>
    public void Added(IEnumerable<Track> songs)
    {
        var finds = songs.Where(t => _found.Get(SongKey.Of(t)) is { State: FindState.New }).ToList();
        if (finds.Count > 0) Decide(finds, FindState.Kept);
    }

    public void PutBack(IReadOnlyDictionary<string, FindRecord> finds) => _found.Set(finds, byHand: true);
}
