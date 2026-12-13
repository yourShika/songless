using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Suggestions;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>
/// What Songless suggests, and what it shouldn't: Don't Suggest Again (here), Your Mix, Finds and Release Radar (the
/// other parts). The rules are in OpenMusic.Core/Suggestions, the records in <see cref="SharedRecordStore"/>. UI thread.
/// iOS: AppModel+Suggestions.swift.
/// </summary>
public sealed partial class SuggestionCenter
{
    private readonly AppServices _services;
    private readonly SharedCollection<BlockRecord> _blocked;
    private SuggestionBlocks? _blocks;

    /// <summary>Something isn't suggested any more, or may be again (also when another device said so).</summary>
    public event Action? BlocksChanged;

    internal SuggestionCenter(AppServices services)
    {
        _services = services;
        _blocked = services.SharedRecords.Get(SuggestionSpecs.Block);
        _blocked.Changed += change => OnUI(() =>
        {
            _blocks = null;
            // Blocked on another device: what waits in Up Next goes here too.
            if (change.IsRemote) services.Player.RemoveBlockedSuggestions();
            BlocksChanged?.Invoke();
        });
        services.Player.IsBlocked = track => Blocks.Blocks(track);
        StartParts();
    }

    private AppServices S => _services;

    /// <summary>The Songless playlists the listener fills. What a smart playlist found is no choice of theirs: a song in one
    /// can still be a find, and isn't known better for it.</summary>
    private IEnumerable<Mix> OwnPlaylists => S.Mixes.All.Where(m => !S.Smart.IsSmart(m.Id));

    private void OnUI(Action run)
    {
        if (S.Dispatcher.HasThreadAccess) run();
        else S.Dispatcher.TryEnqueue(() => run());
    }

    public SuggestionBlocks Blocks => _blocks ??= new SuggestionBlocks(_blocked.All.Select(b => (b.Key, b.Value.Track)));

    public bool IsBlocked(Track song) => _blocked.Contains(SuggestionBlocks.IdOf(song));

    public bool IsBlocked(string artist) => SuggestionBlocks.IdOfArtist(artist) is { } id && _blocked.Contains(id);

    /// <summary>The songs not suggested any more, newest first. A record this version can't show (its song belongs to a
    /// later version's service) is left out; it blocks all the same.</summary>
    public IReadOnlyList<(string Id, Track Song)> BlockedSongs => [.. _blocked.All.Where(b => b.Value.Track is not null)
        .OrderByDescending(b => b.Value.At).ThenBy(b => b.Key, StringComparer.Ordinal).Select(b => (b.Key, b.Value.Track!))];

    public IReadOnlyList<(string Id, string Name)> BlockedArtists => [.. _blocked.All.Where(b => b.Value.Track is null && b.Value.Name is { Length: > 0 })
        .OrderByDescending(b => b.Value.At).ThenBy(b => b.Key, StringComparer.Ordinal).Select(b => (b.Key, b.Value.Name!))];

    /// <summary>Returns what went out of Up Next, for Undo; null when it couldn't be kept (the list is full).</summary>
    public Blocked? Block(Track song) => Block(SuggestionBlocks.IdOf(song), new BlockRecord { Track = song.Chosen(), At = Now });

    public Blocked? BlockArtist(string name) => SuggestionBlocks.IdOfArtist(name) is { } id ? Block(id, new BlockRecord { Name = name, At = Now }) : null;

    /// <param name="Cleared">The suggestions taken out of Up Next with it.</param>
    public sealed record Blocked(string Id, PlayerController.ClearedUpNext? Cleared);

    private Blocked? Block(string id, BlockRecord record) =>
        _blocked.Set(id, record, byHand: true).IsDone() ? new Blocked(id, S.Player.RemoveBlockedSuggestions()) : null;

    /// <summary>It may be suggested again.</summary>
    public void Unblock(Blocked what)
    {
        _blocked.Remove(what.Id);
        if (what.Cleared is { } cleared) S.Player.RestoreUpNext(cleared);
    }

    public void Unblock(Track song) => _blocked.Remove(SuggestionBlocks.IdOf(song));

    public void UnblockArtist(string name)
    {
        if (SuggestionBlocks.IdOfArtist(name) is { } id) _blocked.Remove(id);
    }

    public void UnblockAll() => _blocked.Remove([.. _blocked.All.Keys]);

    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    partial void StartParts();
}
