using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Suggestions;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

/// <summary>Finds: songs Songless picked and the listener heard to the end, until they keep them or let them go.</summary>
public sealed partial class SuggestionCenter
{
    private readonly SharedCollection<FindRecord> _found;
    /// <summary>The list's songs by title and artist, so another service's copy isn't found again.</summary>
    private HashSet<string>? _foundKeys;

    public event Action? FindsChanged;

    public static PlaybackContext FindsContext => new(PlaybackContextKind.Other, L.T("Finds"), "finds");

    private void StartFinds()
    {
        _found.Changed += _ =>
        {
            _foundKeys = null;
            FindsChanged?.Invoke();
        };
        BlocksChanged += () => FindsChanged?.Invoke();
        M.LikeChanged += _ => { if (_found.Count > 0) FindsChanged?.Invoke(); };
        M.Player.OnHeardMost = entry => _ = HeardAsync(entry);
    }

    /// <summary>The songs to decide about, newest first. One liked or blocked since is decided.</summary>
    public IReadOnlyList<Track> Found => [.. _found.All.Where(f => f.Value is { State: FindState.New, Track: not null })
        .OrderByDescending(f => f.Value.At).ThenBy(f => f.Key, StringComparer.Ordinal).Select(f => f.Value.Track!)
        .Where(t => !M.IsKnownLiked(t) && !Blocks.Blocks(t)).Take(Finds.Shown)];

    private async Task HeardAsync(QueueEntry entry)
    {
        if (!Settings.Finds || !WasSuggested(entry)) return;
        var track = entry.Track.Chosen();
        var key = ShuffleDiscovery.Key(track);
        if (!IsFind()) return;
        // Another service's copy in a playlist: the titles of all of them are too much work for the UI thread. The listener
        // may have liked or blocked the song meanwhile.
        var lists = OwnPlaylists.Select(m => m.Tracks).ToList();
        if (await Task.Run(() => lists.Any(songs => songs.Any(t => ShuffleDiscovery.Key(t) == key))) || !IsFind()) return;
        _found.Set(track.Id, new FindRecord { Track = track, At = Now });

        bool IsFind()
        {
            _foundKeys ??= _found.All.Values.Select(f => f.Track).OfType<Track>().Select(ShuffleDiscovery.Key).ToHashSet(StringComparer.Ordinal);
            return Finds.IsFind(suggested: true, new Finds.Known(
                IsListed: _found.Contains(track.Id) || _foundKeys.Contains(key),
                IsLiked: M.IsKnownLiked(track),
                IsInPlaylist: OwnPlaylists.Any(m => m.Tracks.Any(t => t.Id == track.Id)),
                IsBlocked: Blocks.Blocks(entry.Track)));
        }
    }

    private bool WasSuggested(QueueEntry entry) => entry switch
    {
        { IsUserQueued: true } => false,
        { IsAutoplay: true } or { IsDiscovery: true } => true,
        // A radio's own song is the listener's choice.
        { Context: { Kind: PlaybackContextKind.Radio } radio } => radio.Id is not { } seed || !Finds.IsSeed(entry.Track, seed),
        { Context: { Kind: PlaybackContextKind.Other, Id: { } id } } when IsYourMix(id) =>
            _daily.Get(id[DailyPrefix.Length..]) is { } mix && mix.Fresh.Contains(SongKey.Of(entry.Track)),
        _ => false,
    };

    /// <summary>Says what became of finds; returns how they were, for Undo.</summary>
    private Dictionary<string, FindRecord> Decide(IEnumerable<Track> songs, FindState state)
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

    /// <summary>Takes a find off the list, with Undo.</summary>
    public void LetGo(Track song)
    {
        var before = Decide([song], FindState.Gone);
        M.Show(L.F("“%@” is off the list", song.DisplayTitle), "minus.circle.fill", () => _found.Set(before, byHand: true));
    }

    public void PlayFinds(Track? song = null)
    {
        var songs = Found;
        var at = song is null ? -1 : songs.ToList().FindIndex(t => t.Id == song.Id);
        M.Play(songs, FindsContext, at < 0 ? null : at);
    }

    /// <summary>Demo: these were heard to the end.</summary>
    internal void SeedFinds(IEnumerable<Track> songs)
    {
        var at = Now;
        foreach (var song in songs) _found.Set(song.Id, new FindRecord { Track = song, At = at-- });
    }
}
