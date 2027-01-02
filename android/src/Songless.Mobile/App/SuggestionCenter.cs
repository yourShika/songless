using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Suggestions;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

/// <summary>What Songless suggests, and what it shouldn't: Don't Suggest Again (here), Continue Listening, Your Mix, Finds
/// and Release Radar (the other parts). The rules are in OpenMusic.Core/Suggestions, the records in
/// <see cref="SharedRecordStore"/>. UI thread. iOS: SuggestionCenter.swift, Windows: SuggestionCenter.cs.</summary>
public sealed partial class SuggestionCenter
{
    private readonly SharedCollection<BlockRecord> _blocked;
    private SuggestionBlocks? _blocks;

    /// <summary>Something isn't suggested any more, or may be again.</summary>
    public event Action? BlocksChanged;

    internal SuggestionCenter(AppModel model)
    {
        M = model;
        _blocked = model.SharedRecords.Get(SuggestionSpecs.Block);
        _blocked.Changed += change =>
        {
            _blocks = null;
            // Blocked on another device: what waits in Up Next goes here too.
            if (change.IsRemote) model.Player.RemoveBlockedSuggestions();
            BlocksChanged?.Invoke();
        };
        model.Player.IsBlocked = track => Blocks.Blocks(track);
        _daily = model.SharedRecords.Get(SuggestionSpecs.Daily);
        _daily.Changed += _ => DailyChanged?.Invoke();
        BlocksChanged += () => _ = LookAtYearMixAsync();
        _found = model.SharedRecords.Get(SuggestionSpecs.Find);
        StartFinds();
        StartRadar();
    }

    private AppModel M { get; }
    private MobileSettings Settings => M.Settings;

    public SuggestionBlocks Blocks => _blocks ??= new SuggestionBlocks(_blocked.All.Select(b => (b.Key, b.Value.Track)));

    public bool IsBlocked(Track song) => _blocked.Contains(SuggestionBlocks.IdOf(song));
    public bool IsBlocked(string artist) => SuggestionBlocks.IdOfArtist(artist) is { } id && _blocked.Contains(id);

    /// <summary>The songs not suggested any more, newest first. A record this version can't show is left out; it blocks all
    /// the same.</summary>
    public IReadOnlyList<(string Id, Track Song)> BlockedSongs => [.. _blocked.All.Where(b => b.Value.Track is not null)
        .OrderByDescending(b => b.Value.At).ThenBy(b => b.Key, StringComparer.Ordinal).Select(b => (b.Key, b.Value.Track!))];

    public IReadOnlyList<(string Id, string Name)> BlockedArtists => [.. _blocked.All.Where(b => b.Value.Track is null && b.Value.Name is { Length: > 0 })
        .OrderByDescending(b => b.Value.At).ThenBy(b => b.Key, StringComparer.Ordinal).Select(b => (b.Key, b.Value.Name!))];

    /// <param name="Cleared">The suggestions taken out of Up Next with it.</param>
    public sealed record Blocked(string Id, PlayerController.ClearedUpNext? Cleared);

    /// <summary>Returns what went out of Up Next, for Undo; null when it couldn't be kept (the list is full).</summary>
    public Blocked? Block(Track song) => Block(SuggestionBlocks.IdOf(song), new BlockRecord { Track = song.Chosen(), At = Now });
    public Blocked? BlockArtist(string name) => SuggestionBlocks.IdOfArtist(name) is { } id ? Block(id, new BlockRecord { Name = name, At = Now }) : null;

    private Blocked? Block(string id, BlockRecord record) =>
        _blocked.Set(id, record, byHand: true).IsDone() ? new Blocked(id, M.Player.RemoveBlockedSuggestions()) : null;

    /// <summary>It may be suggested again.</summary>
    public void Unblock(Blocked what)
    {
        _blocked.Remove(what.Id);
        if (what.Cleared is { } cleared) M.Player.RestoreUpNext(cleared);
    }

    public void Unblock(string id) => _blocked.Remove(id);
    public void Unblock(Track song) => _blocked.Remove(SuggestionBlocks.IdOf(song));
    public void UnblockArtist(string name) { if (SuggestionBlocks.IdOfArtist(name) is { } id) _blocked.Remove(id); }
    public void UnblockAll() => _blocked.Remove([.. _blocked.All.Keys]);

    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>The services whose songs play here now.</summary>
    private HashSet<ProviderId> PlayingServices() => [.. M.Providers.Where(p => p.IsSignedIn || AppModel.WorksSignedOut(p.Id)).Select(p => p.Id)];

    /// <summary>A switch in Settings changed.</summary>
    public void SettingsChanged()
    {
        Settings.Save();
        PlacesChanged?.Invoke();
        DailyChanged?.Invoke();
        FindsChanged?.Invoke();
        RadarChanged?.Invoke();
        NewDay();
    }
}
