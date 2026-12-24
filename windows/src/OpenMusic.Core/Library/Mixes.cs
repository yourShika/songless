using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

// Port of iOS/OpenMusic/Mixes/MixStore.swift (the playlist itself: Sources/SonglessLogic/Mix.swift). The JSON is what
// the iPhone writes (JSONEncoder, dates as ISO 8601), so a mixes.json from the phone opens here and one written here
// opens there. The backup file is in Backup.cs.

/// <summary>A playlist kept by Songless itself. Unlike a service's playlist it holds songs from every service side by
/// side; each song still plays through its own service.</summary>
public sealed record Mix
{
    public required Guid Id { get; init; }
    public required string Title { get; init; }
    public IReadOnlyList<Track> Tracks { get; init; } = [];
    public DateTimeOffset Created { get; init; }
    public DateTimeOffset Updated { get; init; }
    /// <summary>The listener's own words about it, under the title (iOS <c>about</c>).</summary>
    public string? About { get; init; }
    /// <summary>A cover the listener picked: a square JPEG of at most 600 px, shared with the other devices (iOS
    /// <c>cover</c>, base64 in JSON as Swift writes <c>Data</c>). Null: the songs' covers.</summary>
    public byte[]? Cover { get; init; }
    /// <summary>Pinned to the top of Library, in the order pinned (whole seconds). Null: not pinned.</summary>
    public DateTimeOffset? Pinned { get; init; }

    /// <summary>What "Playing from …" shows and what marks the mix as the one playing.</summary>
    public PlaybackContext Context => new(PlaybackContextKind.Playlist, Title, "mix:" + Id.ToString().ToUpperInvariant());

    /// <summary>Where its songs come from (the services, the listener's own files), in Swift's order.</summary>
    public IReadOnlyList<ProviderId> Services => ProviderIdExtensions.EverySource.Where(id => Tracks.Any(t => t.Provider == id)).ToList();

    /// <summary>The first covers, for a mosaic.</summary>
    public IReadOnlyList<Uri> Covers(int pixels) =>
        Tracks.Select(t => t.Artwork?.Url(pixels)).OfType<Uri>().Distinct().Take(4).ToList();
}

/// <summary>
/// The listener's own playlists, saved as JSON (<c>mixes.json</c>, the iPhone's format). A null path keeps everything in
/// memory (demo runs, tests). Single-threaded: use from the UI thread.
/// <para>Deleted playlists are remembered for a month (<see cref="Removed"/>, in <c>mixes-removed.json</c> next to
/// <c>mixes.json</c>) so the Songless Hub can pass the removal on. <see cref="ApplyRemote"/> and
/// <see cref="RemoveRemote"/> take other devices' changes; the newest change of a playlist wins, and one changed on two
/// devices is merged (<see cref="MergeRemote"/>).</para>
/// <para>What was deleted or replaced stays for a month in <c>mixes-kept.json</c> (<see cref="RecentlyDeleted"/>,
/// <see cref="Versions"/>), on this PC only.</para>
/// <para>The listener's own songs are kept a second time, in <c>mixes-own.json</c> (<see cref="OwnPlaylists"/>), also on this PC
/// only: that is how they come back after a version of Songless that doesn't know them, and what says that one was taken out.</para>
/// </summary>
public sealed class MixStore
{
    /// <summary>A month is enough for every device to hear of a removal.</summary>
    public static readonly TimeSpan KeepRemovals = TimeSpan.FromDays(30);

    private readonly JsonFileStore<List<Mix>>? _file;
    private readonly string? _removedPath;
    /// <summary>mixes-kept.json; one that couldn't be opened is left as it is until the next start.</summary>
    private readonly JsonFileStore<List<KeptMix>>? _keptFile;
    private readonly Func<DateTimeOffset> _clock;
    private List<Mix> _mixes = [];
    private Dictionary<Guid, DateTimeOffset> _removed = [];
    private List<KeptMix> _kept = [];
    /// <summary>mixes-own.json, and what was written to it last.</summary>
    private readonly JsonFileStore<Dictionary<Guid, OwnMix>>? _ownFile;
    private Dictionary<Guid, OwnMix> _own = [];
    private string? _ownWritten;

    /// <param name="clock">Now (tests); the store keeps whole seconds of it.</param>
    public MixStore(string? path, Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        if (path is null) return;
        _removedPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "mixes-removed.json");
        _removed = LoadRemoved(_removedPath);
        _keptFile = new(Path.Combine(Path.GetDirectoryName(_removedPath)!, "mixes-kept.json"),
            bytes => KeptMix.FromNode(JsonNode.Parse(bytes) as JsonArray ?? throw new JsonException("not a list of playlists")), () => _clock().ToLocalTime());
        _kept = KeptMix.Current(_keptFile.Load() ?? [], _clock());
        // A playlist that can't be read is left out and the others load; a file that can't be read at all is set aside
        // and the last good version (mixes.json.bak) used instead. Nothing is written over unseen (JsonFileStore).
        _file = JsonFileStore<List<Mix>>.Lenient(path, bytes =>
        {
            var list = DecodeLenient(System.Text.Encoding.UTF8.GetString(bytes), out var skipped);
            return ([.. list], skipped);
        }, () => _clock().ToLocalTime());
        _mixes = _file.Load() ?? [];
        _ownFile = JsonFileStore<Dictionary<Guid, OwnMix>>.Lenient(Path.Combine(Path.GetDirectoryName(_removedPath)!, "mixes-own.json"), OwnPlaylists.Decode, () => _clock().ToLocalTime());
        _own = _ownFile.Load() ?? [];
        if (_ownFile.Problem is null) _ownWritten = OwnPlaylists.Encode(_own);
        if (BringOwnBack()) WriteFile();
        // Partly read: what was read is written back at once (the file as it was is kept aside), so the next start reads
        // a clean file instead of copying it aside and telling again.
        if (Problem is { PartlyRead: true, SavesBlocked: false }) WriteFile();
        WriteOwn();
    }

    /// <summary>Own songs that got lost since the last run go in again (<see cref="OwnPlaylists.Restored"/>), and their playlists count
    /// as changed. Whether there were any.</summary>
    private bool BringOwnBack()
    {
        var any = false;
        for (var i = 0; i < _mixes.Count; i++)
        {
            if (!_own.TryGetValue(_mixes[i].Id, out var own)) continue;
            var songs = OwnPlaylists.Restored(_mixes[i].Tracks, own);
            if (ReferenceEquals(songs, _mixes[i].Tracks)) continue;
            _mixes[i] = _mixes[i] with { Tracks = songs, Updated = Later(_mixes[i].Updated) };
            any = true;
        }
        NoteOwn(byListener: false);
        return any;
    }

    /// <summary>What went wrong reading mixes-own.json, for the log: the playlists themselves are all there.</summary>
    public JsonFileProblem? OwnProblem => _ownFile?.Problem;

    /// <summary>What is remembered of a playlist's own songs. It stays while the playlist isn't here: one that was deleted, or whose
    /// file was damaged, may come back from a version of Songless that left them out.</summary>
    private OwnMix OwnOf(Guid id) => _own.GetValueOrDefault(id) ?? OwnMix.Empty;

    /// <summary>The own songs taken out of a playlist here or on another device, with the time (Unix seconds).</summary>
    public IReadOnlyDictionary<string, long> GoneFrom(Guid id) => OwnOf(id).Gone;

    /// <summary>The one place that says what the own songs of the playlists are now. Only what the listener did here takes one out
    /// for good; loading and other devices' versions never do.</summary>
    private void NoteOwn(bool byListener)
    {
        foreach (var mix in _mixes)
        {
            var known = _own.GetValueOrDefault(mix.Id);
            if (known is null && !mix.Tracks.Any(t => t.IsOwn)) continue;
            var own = byListener && known is not null ? OwnPlaylists.Changed(known.Songs.Select(s => s.Track.Id), mix.Tracks, known.Gone, _clock()) : OwnPlaylists.Of(mix.Tracks, known?.Gone);
            if (own.IsEmpty) _own.Remove(mix.Id);
            else _own[mix.Id] = own;
        }
    }

    private void WriteOwn()
    {
        if (_ownFile is null) return;
        var text = OwnPlaylists.Encode(_own);
        if (text == _ownWritten || (_ownWritten is null && _own.Count == 0)) return;
        try
        {
            if (_ownFile.Save(System.Text.Encoding.UTF8.GetBytes(text))) _ownWritten = text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SaveError?.Invoke(e.Message);
        }
    }

    /// <summary>What went wrong reading mixes.json at launch (damaged, partly read, set aside, taken from the .bak), for
    /// a notice. Null when it read fine or there was none.</summary>
    public JsonFileProblem? Problem => _file?.Problem;

    /// <summary>Why the saved file couldn't be read in full, for the log.</summary>
    public string? LoadError => Problem?.Error;

    /// <summary>Raised after every change, here or from another device.</summary>
    public event Action? Changed;

    /// <summary>Raised after a change made here (not one from another device): the hub sends it on.</summary>
    public event Action? LocalChanged;

    public IReadOnlyList<Mix> All => _mixes;

    /// <summary>Playlists deleted (here or elsewhere) in the last month, and when (whole seconds).</summary>
    public IReadOnlyDictionary<Guid, DateTimeOffset> Removed => _removed;

    /// <summary>Pinned first (in the order pinned), then newest first, as Library lists them.</summary>
    public IReadOnlyList<Mix> Sorted =>
    [
        .. _mixes.Where(m => m.Pinned is not null).OrderBy(m => m.Pinned),
        .. _mixes.Where(m => m.Pinned is null).OrderByDescending(m => FillsItself(m.Id) ? m.Created : m.Updated),
    ];

    /// <summary>Smart and linked playlists, which change without the listener: Library lists them by when they were made. They
    /// would come to the top with every look.</summary>
    public Func<Guid, bool> FillsItself { get; set; } = _ => false;

    public Mix? Get(Guid id) => _mixes.FirstOrDefault(m => m.Id == id);

    public Mix Create(string title, IEnumerable<Track>? tracks = null)
    {
        var name = title.Trim();
        var now = Now();
        var mix = new Mix { Id = Guid.NewGuid(), Title = name.Length == 0 ? "New Playlist" : name, Tracks = Unique(Songs(tracks ?? [])), Created = now, Updated = now };
        _mixes.Add(mix);
        Save();
        return mix;
    }

    /// <summary>Adds songs the mix doesn't have yet, at the end. Returns how many were added.</summary>
    public int Add(IEnumerable<Track> tracks, Guid id)
    {
        var i = Index(id);
        if (i < 0) return 0;
        var seen = _mixes[i].Tracks.Select(t => t.Id).ToHashSet();
        var fresh = Songs(tracks).Where(t => seen.Add(t.Id)).ToList();
        if (fresh.Count == 0) return 0;
        Touch(i, _mixes[i] with { Tracks = [.. _mixes[i].Tracks, .. fresh] });
        return fresh.Count;
    }

    public void Remove(Track track, Guid id)
    {
        var i = Index(id);
        if (i < 0) return;
        Touch(i, _mixes[i] with { Tracks = _mixes[i].Tracks.Where(t => t.Id != track.Id).ToList() });
    }

    /// <summary>Moves the song at <paramref name="from"/> to <paramref name="to"/> (both indexes in the current list).</summary>
    public void Move(Guid id, int from, int to)
    {
        var i = Index(id);
        if (i < 0) return;
        var list = _mixes[i].Tracks.ToList();
        if (from < 0 || from >= list.Count) return;
        var item = list[from];
        list.RemoveAt(from);
        list.Insert(Math.Clamp(to, 0, list.Count), item);
        Touch(i, _mixes[i] with { Tracks = list });
    }

    /// <summary>All of its songs at once, in this order: what a smart playlist found, an order made for Flow, Clean Up.
    /// Nothing happens when they are the same songs in the same order.</summary>
    /// <param name="keep">What is replaced stays as an earlier version.</param>
    public bool SetTracks(Guid id, IEnumerable<Track> tracks, bool keep = false)
    {
        var i = Index(id);
        if (i < 0) return false;
        var list = Unique(Songs(tracks));
        if (list.Select(t => t.Id).SequenceEqual(_mixes[i].Tracks.Select(t => t.Id))) return false;
        var mix = _mixes[i] with { Tracks = list };
        if (keep) Keep(KeptMix.Replacing(_mixes[i], mix, _kept, _clock(), fromHub: false));
        Touch(i, mix);
        return true;
    }

    public void Rename(Guid id, string title)
    {
        var name = title.Trim();
        var i = Index(id);
        if (i < 0 || name.Length == 0) return;
        Touch(i, _mixes[i] with { Title = name });
    }

    /// <summary>Title, description and cover from Edit Details. <paramref name="cover"/>: null keeps the cover, an empty
    /// array removes it (back to the songs' covers), anything else is the new JPEG.</summary>
    public void Edit(Guid id, string title, string about, byte[]? cover)
    {
        var i = Index(id);
        if (i < 0) return;
        var mix = _mixes[i];
        var name = title.Trim();
        var words = about.Trim();
        mix = mix with
        {
            Title = name.Length == 0 ? mix.Title : name,
            About = words.Length == 0 ? null : words,
            Cover = cover is null ? mix.Cover : cover.Length == 0 ? null : cover,
        };
        Touch(i, mix);
    }

    /// <summary>Pin to Top / Unpin: pinned playlists come first in Library, in the order they were pinned.</summary>
    public void SetPinned(Guid id, bool pinned)
    {
        var i = Index(id);
        if (i < 0 || (_mixes[i].Pinned is not null) == pinned) return;
        // After every other pin, so a playlist pinned in the same second still goes last.
        var at = Now();
        if (pinned && _mixes.Where(m => m.Pinned is not null).Select(m => m.Pinned!.Value).DefaultIfEmpty(DateTimeOffset.MinValue).Max() is var last && last >= at)
            at = last.AddSeconds(1);
        Touch(i, _mixes[i] with { Pinned = pinned ? at : null });
    }

    /// <summary>The order of the pinned playlists, moved by hand: each one's pin gets this time (whole seconds). Ones that
    /// aren't pinned are left alone.</summary>
    public void SetPinTimes(IReadOnlyDictionary<Guid, DateTimeOffset> times)
    {
        for (var i = 0; i < _mixes.Count; i++)
            if (_mixes[i].Pinned is { } pinned && times.TryGetValue(_mixes[i].Id, out var at) && WholeSeconds(at) != pinned)
                Touch(i, _mixes[i] with { Pinned = WholeSeconds(at) });
    }

    /// <summary>Removes the playlist; returns it and where it was, for Undo (<see cref="Reinsert"/>).</summary>
    public (Mix Mix, int Index)? Delete(Guid id)
    {
        var i = Index(id);
        if (i < 0) return null;
        var mix = _mixes[i];
        _mixes.RemoveAt(i);
        // After its last change, so the removal wins over it everywhere and counts as newer than the version the hub has.
        _removed[id] = Later(mix.Updated);
        SaveRemoved();
        Keep(KeptMix.Deleting(mix, _kept, _clock()));
        Save();
        return (mix, i);
    }

    /// <summary>Undo of <see cref="Delete"/>: the playlist back where it was, newer than its removal, so the other
    /// devices get it back too.</summary>
    public void Reinsert(Mix mix, int index)
    {
        if (Index(mix.Id) >= 0) return;
        var updated = Later(mix.Updated);
        if (_removed.Remove(mix.Id, out var gone) && updated <= gone) updated = gone.AddSeconds(1);
        SaveRemoved();
        // A version from before may have deleted it, and kept it without its own songs.
        _mixes.Insert(Math.Clamp(index, 0, _mixes.Count), mix with { Tracks = OwnPlaylists.Restored(mix.Tracks, OwnOf(mix.Id)), Updated = updated });
        ForgetDeleted(mix.Id);
        Save();
    }

    // MARK: Recently Deleted, earlier versions

    /// <summary>Deleted playlists that can still come back, the last deleted first.</summary>
    public IReadOnlyList<KeptMix> RecentlyDeleted =>
        [.. KeptMix.DeletedIn(KeptMix.Current(_kept, _clock())).Where(k => Index(k.Mix.Id) < 0)];

    /// <summary>Room for another record about a playlist (its rules, its link): when <paramref name="records"/> are full, the
    /// ones of playlists that are gone for good make it.</summary>
    public bool MakeRoom(SharedCollection records) => records.Count < records.Cap || records.MakeRoom(
        _mixes.Select(m => m.Id).Concat(RecentlyDeleted.Select(k => k.Mix.Id)).Select(SharedRecords.MixId).ToHashSet(StringComparer.Ordinal),
        _removed.Keys.Select(SharedRecords.MixId).ToHashSet(StringComparer.Ordinal));

    /// <summary>Earlier versions of a playlist (replaced by another device's change or a backup), the newest first.</summary>
    public IReadOnlyList<KeptMix> Versions(Guid id) => KeptMix.VersionsOf(id, KeptMix.Current(_kept, _clock()));

    /// <summary>Recently Deleted › Restore: the playlist with its songs, on the other devices too.</summary>
    public void RestoreDeleted(KeptMix entry) => Reinsert(entry.Mix, _mixes.Count);

    /// <summary>Recently Deleted › Delete Now: gone for good, with its earlier versions.</summary>
    public void DeleteForGood(IEnumerable<KeptMix> entries)
    {
        var ids = entries.Select(e => e.Mix.Id).ToHashSet();
        Keep([.. _kept.Where(k => !ids.Contains(k.Mix.Id) || Index(k.Mix.Id) >= 0)]);
        Changed?.Invoke();
    }

    /// <summary>Restore Earlier Version: name, description, cover and songs as they were then. What they replace is kept as
    /// an earlier version itself.</summary>
    public void RestoreVersion(KeptMix entry)
    {
        var i = Index(entry.Mix.Id);
        if (i < 0) return;
        var mix = _mixes[i] with { Title = entry.Mix.Title, About = entry.Mix.About, Cover = entry.Mix.Cover, Tracks = entry.Mix.Tracks };
        Keep(KeptMix.Replacing(_mixes[i], mix, _kept.Where(k => k.Id != entry.Id), _clock(), fromHub: false));
        Touch(i, mix);
    }

    private void ForgetDeleted(Guid id)
    {
        if (_kept.Any(k => k.Reason == KeptReason.Deleted && k.Mix.Id == id))
            Keep([.. _kept.Where(k => k.Reason != KeptReason.Deleted || k.Mix.Id != id)]);
    }

    private void Keep(List<KeptMix> list)
    {
        if (list.SequenceEqual(_kept)) return;
        _kept = list;
        if (_keptFile is null) return;
        try
        {
            _keptFile.Save(System.Text.Encoding.UTF8.GetBytes(KeptMix.ToNode(list).ToJsonString(Indented)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SaveError?.Invoke(e.Message);
        }
    }

    // MARK: From another device (the hub)

    /// <summary>Another device's version of a playlist: taken when it is newer than this one and than its removal here.
    /// Not a change made here (<see cref="LocalChanged"/> isn't raised, unless own songs it lacks went in again). Returns whether it
    /// was taken.</summary>
    /// <param name="gone">The own songs it says a listener took out: remembered also when it isn't taken.</param>
    public bool ApplyRemote(Mix mix, IReadOnlyList<string>? gone = null)
    {
        if (_removed.TryGetValue(mix.Id, out var removed) && removed >= mix.Updated) return false;
        var i = Index(mix.Id);
        var remote = mix;
        if (i >= 0)
        {
            if (mix.Updated <= _mixes[i].Updated)
            {
                if (gone is { Count: > 0 }) Arrived(mix, _mixes[i].Tracks, gone);
                WriteOwn();
                return false;
            }
            mix = WithOwnFrom(_mixes[i], mix);
            Keep(KeptMix.Replacing(_mixes[i], mix, _kept, _clock(), fromHub: true));
            _mixes[i] = mix;
        }
        else
        {
            var songs = OwnPlaylists.Returned(mix.Tracks, OwnOf(mix.Id), gone ?? []);
            if (!ReferenceEquals(songs, mix.Tracks)) mix = mix with { Tracks = songs, Updated = Later(mix.Updated) };
            _mixes.Add(mix);
            ForgetDeleted(mix.Id);
        }
        Arrived(remote, mix.Tracks, gone ?? []);
        if (_removed.Remove(mix.Id)) SaveRemoved();
        // With own songs it didn't have, it goes back to the hub.
        Save(local: mix.Updated != remote.Updated, arrived: true);
        return true;
    }

    /// <summary>A version from another device, its own songs as this one has them: their files are here.</summary>
    private static Mix WithOwnFrom(Mix local, Mix remote)
    {
        if (!remote.Tracks.Any(t => t.IsOwn)) return remote;
        var here = local.Tracks.Where(t => t.IsOwn).DistinctBy(t => t.Id).ToDictionary(t => t.Id);
        return here.Count == 0 ? remote : remote with { Tracks = [.. remote.Tracks.Select(t => t.IsOwn ? here.GetValueOrDefault(t.Id, t) : t)] };
    }

    /// <summary>A version from the hub was taken, merged or left: what is remembered of the playlist's own songs, before
    /// <see cref="Save"/> looks.</summary>
    private void Arrived(Mix remote, IReadOnlyList<Track> result, IReadOnlyList<string> gone) =>
        _own[remote.Id] = OwnPlaylists.Arrived(GoneFrom(remote.Id), gone, SharedRecords.Version(remote), result);

    /// <summary>Another device's version that isn't taken has own songs that were lost here (a version of Songless that doesn't know
    /// them, a damaged file): they go in again, and the playlist goes back to the hub with them. Without any it only goes back: the
    /// hub has this very version without its own songs.</summary>
    /// <param name="back"><see cref="MixMerge.OwnArrival.Back"/>.</param>
    public void InsertOwn(Mix remote, IReadOnlyList<string> back)
    {
        var i = Index(remote.Id);
        if (i < 0) return;
        _mixes[i] = _mixes[i] with { Tracks = OwnPlaylists.Inserted(_mixes[i].Tracks, remote.Tracks, back), Updated = Later(_mixes[i].Updated) };
        Save(arrived: true);
    }

    /// <summary>Another device's version that lost to a newer one here when both first met on a hub.</summary>
    public void KeepEarlier(Mix mix)
    {
        var i = Index(mix.Id);
        if (i >= 0 && SharedRecords.Version(mix) < SharedRecords.Version(_mixes[i]))
            Keep(KeptMix.Replacing(mix, _mixes[i], _kept, _clock(), fromHub: false));
    }

    /// <summary>Another device changed a playlist that was also changed here since <paramref name="common"/>, the version
    /// both had: one playlist from both (<see cref="MixMerge"/>), newer than either, which goes back to the hub. The version
    /// here is kept.</summary>
    /// <param name="gone">The own songs <paramref name="remote"/> says a listener took out.</param>
    public void MergeRemote(Mix remote, MixSnapshot? common, IReadOnlyList<string>? gone = null)
    {
        var i = Index(remote.Id);
        if (i < 0) return;
        var merged = MixMerge.Merge(common, _mixes[i], remote, _clock());
        // Nothing of this PC's to add (nor an own song taken out here that it doesn't tell of): just the other device's version.
        var same = MixMerge.SameContent(merged, remote) && merged.Pinned == remote.Pinned && remote.Updated > _mixes[i].Updated
            && (OwnPlaylists.ToSend(GoneFrom(remote.Id), merged.Tracks) ?? []).All(id => gone?.Contains(id) == true);
        var next = same ? WithOwnFrom(_mixes[i], remote) : merged;
        Keep(KeptMix.Replacing(_mixes[i], next, _kept, _clock(), fromHub: true));
        _mixes[i] = next;
        Arrived(remote, next.Tracks, gone ?? []);
        Save(local: !same, arrived: true);
    }

    /// <summary>Changes made here that are dated ahead of the hub's clock (this PC's is wrong) get the hub's time before they
    /// are sent (<see cref="MixMerge.VersionToSend"/>).</summary>
    /// <param name="known">The version of each playlist the hub has, by uppercase id.</param>
    /// <param name="hubNow">The hub's clock, Unix seconds.</param>
    public void CorrectDates(IReadOnlyDictionary<string, long> known, long hubNow)
    {
        var changed = false;
        for (var i = 0; i < _mixes.Count; i++)
        {
            var version = SharedRecords.Version(_mixes[i]);
            var last = known.GetValueOrDefault(SharedRecords.MixId(_mixes[i].Id));
            var corrected = MixMerge.VersionToSend(version, last, hubNow);
            if (version <= last || corrected == version) continue;
            _mixes[i] = _mixes[i] with { Updated = DateTimeOffset.FromUnixTimeSeconds(corrected) };
            changed = true;
        }
        if (changed) Save(local: false);
    }

    /// <summary>Another device deleted the playlist at <paramref name="at"/>: it goes here too, unless it was changed
    /// here after that. Returns whether it went (or was gone already).</summary>
    public bool RemoveRemote(Guid id, DateTimeOffset at)
    {
        var i = Index(id);
        if (i >= 0)
        {
            if (_mixes[i].Updated > at) return false;
            Keep(KeptMix.Deleting(_mixes[i], _kept, _clock()));
            _mixes.RemoveAt(i);
        }
        if (!_removed.TryGetValue(id, out var known) || known < at) _removed[id] = at;
        SaveRemoved();
        if (i >= 0) Save(local: false);
        return true;
    }

    /// <summary>A restored backup: its playlists join these; one with the same id replaces the one here (which is kept as an
    /// earlier version). What that changes counts as changed now, like an Undo, so the other devices get it too instead of
    /// their version coming back.</summary>
    public void Restore(IEnumerable<Mix> list)
    {
        foreach (var mix in list)
        {
            var i = Index(mix.Id);
            if (i >= 0 && MixMerge.SameContent(_mixes[i], mix) && _mixes[i].Pinned == mix.Pinned) continue;
            var after = mix.Updated;
            if (i >= 0 && _mixes[i].Updated > after) after = _mixes[i].Updated;
            if (_removed.Remove(mix.Id, out var gone) && gone > after) after = gone;
            var restored = mix with { Updated = Later(after) };
            if (i >= 0)
            {
                Keep(KeptMix.Replacing(_mixes[i], restored, _kept, _clock(), fromHub: false));
                _mixes[i] = restored;
            }
            else
            {
                _mixes.Add(restored);
                // It wasn't here, so nobody took out what the backup's version lacks.
                if (_own.TryGetValue(mix.Id, out var own)) _own[mix.Id] = own with { Songs = [] };
                ForgetDeleted(mix.Id);
            }
        }
        SaveRemoved();
        Save();
    }

    /// <summary>A restored backup's removals: they join these (the later date wins), so the hub doesn't bring those
    /// playlists back. A playlist that is here is left alone.</summary>
    public void MergeRemoved(IReadOnlyDictionary<Guid, DateTimeOffset> removed)
    {
        var changed = false;
        foreach (var (id, at) in removed)
        {
            if (Index(id) >= 0 || (_removed.TryGetValue(id, out var known) && known >= at)) continue;
            _removed[id] = at;
            changed = true;
        }
        if (changed) SaveRemoved();
    }

    /// <summary>Demo runs: replace everything without touching disk.</summary>
    public void Seed(IEnumerable<Mix> list)
    {
        _mixes = [.. list];
        NoteOwn(byListener: false);
        Changed?.Invoke();
    }

    private int Index(Guid id) => _mixes.FindIndex(m => m.Id == id);

    private void Touch(int i, Mix updated)
    {
        _mixes[i] = updated with { Updated = Later(_mixes[i].Updated) };
        Save();
    }

    /// <summary>Whole seconds: Swift's ISO 8601 decoder refuses fractions.</summary>
    private DateTimeOffset Now() => WholeSeconds(_clock());

    internal static DateTimeOffset WholeSeconds(DateTimeOffset date) =>
        DateTimeOffset.FromUnixTimeSeconds(date.ToUnixTimeSeconds());

    /// <summary>Now, but at least a second after <paramref name="previous"/>: the hub compares whole seconds, and an
    /// edit in the same second as the version it has would not count as newer.</summary>
    private DateTimeOffset Later(DateTimeOffset previous) => MixMerge.Later(previous, _clock());

    /// <summary>What may go into a playlist: none that is only a name still to be looked up.</summary>
    private static IEnumerable<Track> Songs(IEnumerable<Track> tracks) => tracks.Where(t => !t.IsNameOnly);

    private static List<Track> Unique(IEnumerable<Track> tracks)
    {
        var seen = new HashSet<string>();
        return tracks.Where(t => seen.Add(t.Id)).ToList();
    }

    /// <param name="local">The hub should get it.</param>
    /// <param name="arrived">It came with another device's version, nobody did it here.</param>
    private void Save(bool local = true, bool arrived = false)
    {
        NoteOwn(byListener: local && !arrived);
        Changed?.Invoke();
        if (local) LocalChanged?.Invoke();
        WriteFile();
    }

    private void WriteFile()
    {
        if (_file is null) return;
        // First: stopped in between, a song that was taken out is only still there.
        WriteOwn();
        try
        {
            _file.Save(System.Text.Encoding.UTF8.GetBytes(Encode(_mixes)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SaveError?.Invoke(e.Message);
        }
    }

    /// <summary>A save failed (disk full, no access): the message, for a notice.</summary>
    public event Action<string>? SaveError;

    private void SaveRemoved()
    {
        var cutoff = _clock() - KeepRemovals;
        foreach (var id in _removed.Where(p => p.Value <= cutoff && Index(p.Key) < 0).Select(p => p.Key)) _own.Remove(id);
        _removed = _removed.Where(p => p.Value > cutoff).ToDictionary();
        if (_removedPath is null) return;
        try
        {
            var node = new JsonObject();
            foreach (var (id, at) in _removed.OrderBy(p => p.Value)) node[id.ToString().ToUpperInvariant()] = at.ToUnixTimeSeconds();
            JsonFileStore<JsonObject>.Write(_removedPath, System.Text.Encoding.UTF8.GetBytes(node.ToJsonString(Indented)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SaveError?.Invoke(e.Message);
        }
    }

    /// <summary><c>{ "UUID": unix seconds }</c>.</summary>
    private static Dictionary<Guid, DateTimeOffset> LoadRemoved(string path)
    {
        var removed = new Dictionary<Guid, DateTimeOffset>();
        try
        {
            if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject node) return removed;
            foreach (var (key, value) in node)
            {
                if (Guid.TryParse(key, out var id) && value is JsonValue v && v.TryGetValue<long>(out var seconds))
                    removed[id] = DateTimeOffset.FromUnixTimeSeconds(seconds);
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // Lost removals only mean another device may send a deleted playlist back once.
        }
        return removed;
    }

    // MARK: JSON (the iPhone's shape)

    public static string Encode(IEnumerable<Mix> mixes) => ToNode(mixes).ToJsonString(Indented);

    public static IReadOnlyList<Mix> Decode(string json) => FromNode(JsonNode.Parse(json) as JsonArray ?? throw new JsonException("not a list of playlists"));

    /// <summary><see cref="Decode"/>, but a playlist that can't be read is left out (<paramref name="skipped"/> counts
    /// them) instead of failing the whole file. Throws only when the file isn't a list at all.</summary>
    public static IReadOnlyList<Mix> DecodeLenient(string json, out int skipped) =>
        FromNodeLenient(JsonNode.Parse(json) as JsonArray ?? throw new JsonException("not a list of playlists"), out skipped);

    internal static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static JsonArray ToNode(IEnumerable<Mix> mixes)
    {
        var array = new JsonArray();
        foreach (var m in mixes)
        {
            // Keys sorted; the optional ones left out when unset, as Swift's synthesized Codable does.
            var node = new JsonObject();
            if (m.About is { } about) node["about"] = about;
            if (m.Cover is { Length: > 0 } cover) node["cover"] = Convert.ToBase64String(cover);
            node["created"] = Iso(m.Created);
            node["id"] = m.Id.ToString().ToUpperInvariant();
            if (m.Pinned is { } pinned) node["pinned"] = Iso(pinned);
            node["title"] = m.Title;
            node["tracks"] = JsonNode.Parse(OpenMusicJson.Serialize(m.Tracks.ToList(), OpenMusicJsonContext.Default.ListTrack));
            node["updated"] = Iso(m.Updated);
            array.Add((JsonNode)node);
        }
        return array;
    }

    public static IReadOnlyList<Mix> FromNode(JsonArray array) => [.. array.OfType<JsonObject>().Select(node =>
        MixFrom(node, out var bad) is var mix && bad == 0 ? mix : throw new JsonException("a song in the playlist can't be read"))];

    /// <summary><see cref="FromNode"/>, leaving out (and counting) entries that aren't a readable playlist, and songs
    /// that can't be read (a newer app's service, a damaged entry) from playlists that otherwise read.</summary>
    public static IReadOnlyList<Mix> FromNodeLenient(JsonArray array, out int skipped)
    {
        var list = FromNodeLenient(array, out var playlists, out var songs);
        skipped = playlists + songs;
        return list;
    }

    /// <param name="skippedPlaylists">Entries that aren't a playlist at all.</param>
    /// <param name="skippedSongs">Songs left out of the playlists that came (audit 2026-12-20, BUG-27): one such song no
    /// longer costs its whole playlist.</param>
    public static IReadOnlyList<Mix> FromNodeLenient(JsonArray array, out int skippedPlaylists, out int skippedSongs)
    {
        var list = new List<Mix>();
        skippedPlaylists = 0;
        skippedSongs = 0;
        foreach (var entry in array)
        {
            try
            {
                if (entry is not JsonObject node) throw new JsonException("not a playlist");
                var mix = MixFrom(node, out var bad);
                skippedSongs += bad;
                list.Add(mix);
            }
            catch (Exception e) when (Unreadable(e))
            {
                skippedPlaylists++;
            }
        }
        return list;
    }

    /// <summary>What reading a damaged or foreign entry throws.</summary>
    internal static bool Unreadable(Exception e) => e is JsonException or FormatException or InvalidOperationException
        or NullReferenceException or ArgumentException or OverflowException or KeyNotFoundException or NotSupportedException;

    /// <summary>The songs of a list one by one: one that can't be read is left out and counted. Swift refuses a song with
    /// a null where it needs a value; so does this, instead of failing later.</summary>
    internal static List<Track> TracksFrom(JsonArray array, out int bad)
    {
        var tracks = new List<Track>(array.Count);
        bad = 0;
        foreach (var node in array)
        {
            if (TrackFrom(node) is { } track) tracks.Add(track);
            else bad++;
        }
        return tracks;
    }

    /// <summary>One song, or null when it can't be read.</summary>
    internal static Track? TrackFrom(JsonNode? node)
    {
        if (node is not JsonObject) return null;
        try
        {
            return OpenMusicJson.Deserialize(node.ToJsonString(), OpenMusicJsonContext.Default.Track) is { } track && QueueStore.IsWellFormed(track) ? track : null;
        }
        catch (Exception e) when (Unreadable(e))
        {
            return null;
        }
    }

    private static Mix MixFrom(JsonObject node, out int badSongs)
    {
        badSongs = 0;
        var tracks = node["tracks"] is JsonArray t ? TracksFrom(t, out badSongs) : [];
        return new Mix
        {
            Id = Guid.Parse(node["id"]!.GetValue<string>()),
            Title = node["title"]?.GetValue<string>() ?? "Playlist",
            Tracks = tracks,
            Created = ParseIso(node["created"]),
            Updated = ParseIso(node["updated"] ?? node["created"]),
            About = node["about"] is JsonValue a && a.TryGetValue<string>(out var about) && about.Length > 0 ? about : null,
            Cover = Base64(node["cover"]),
            Pinned = node["pinned"] is { } pinned && pinned.GetValueKind() is JsonValueKind.String or JsonValueKind.Number ? ParseIso(pinned) : null,
        };
    }

    /// <summary>Swift's <c>Data</c> in JSON: base64 text. Null when missing, empty or not base64.</summary>
    internal static byte[]? Base64(JsonNode? node)
    {
        if (node is not JsonValue v || !v.TryGetValue<string>(out var text) || text.Length == 0) return null;
        try
        {
            var bytes = Convert.FromBase64String(text);
            return bytes.Length == 0 ? null : bytes;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    internal static string Iso(DateTimeOffset date) => date.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    internal static DateTimeOffset ParseIso(JsonNode? node)
    {
        if (node is null) return DateTimeOffset.UtcNow;
        // Swift writes ISO 8601 text; an older file written with the default strategy has seconds since 2001.
        if (node.GetValueKind() == JsonValueKind.Number) return new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(node.GetValue<double>());
        return DateTimeOffset.Parse(node.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
    }
}
