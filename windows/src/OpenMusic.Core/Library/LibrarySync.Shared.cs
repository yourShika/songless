namespace OpenMusic.Core.Library;

// The collections of SharedRecordStore on this hub (HubLibrarySync+Shared.swift on the iPhone). Playlists, plays and
// transitions keep their own code in LibrarySync.cs.

public sealed partial class LibrarySync
{
    private readonly SharedRecordStore? _shared;
    private readonly string _hubId = "";
    /// <summary>The revision in the state file: the records up to it are on disk too.</summary>
    private long _keptRevision;
    private bool _closed;

    /// <summary>The revision is written once the records that came with it are, so closing Songless in between loses
    /// nothing: they are fetched again.</summary>
    private void KeepRevision()
    {
        var revision = Revision;
        if (_shared is null)
        {
            if (_hubHas is null) _keptRevision = revision;
            Save();
        }
        // Started over and not sent again yet: the old revision stays in the file, so the next start finds out once more.
        else if (_hubHas is null) _shared.WhenSaved(() =>
        {
            if (_closed || _hubHas is not null) return;
            _keptRevision = revision;
            Save();
        });
    }

    /// <summary>This connection is over; another <see cref="LibrarySync"/> may write the state file now.</summary>
    public void Close() => _closed = true;

    /// <summary>On every welcome, before the catch-up from <see cref="Revision"/>. True: the hub may have records from before
    /// this PC took part in these collections, for <see cref="ReadSharedAsync"/> after the catch-up.</summary>
    public bool AdoptShared() => _shared?.Adopt(_hubId, Revision) == true;

    /// <summary>Reads them (<see cref="SharedRecordStore.CatchUpAsync"/>).</summary>
    public Task ReadSharedAsync(Func<long, Task<SharedPage>> fetch) => _shared?.CatchUpAsync(_hubId, fetch) ?? Task.CompletedTask;

    /// <summary>The hub answered <c>library.sync</c> from <paramref name="since"/> with this revision. A lower one: its
    /// library was started again, so it gets everything once more: these collections, and after the catch-up
    /// (<see cref="CaughtUp"/>) the playlists, plays and transitions it doesn't have.</summary>
    /// <param name="library">The library's id, when the hub says so: another one than before was started again too, however
    /// far it has come since.</param>
    /// <returns>True: this page left out what is older in the new library; read it from the start.</returns>
    public bool Answered(long since, long revision, string? library = null)
    {
        if (_hubHas is null && IsFirst(Revision, _libraryId)) Compare();
        var other = library is not null && _libraryId is not null && library != _libraryId;
        var lower = revision < since;
        // From the start, or on from a page that was read from the start.
        _readsAll = since == 0 || lower || _readsAll && since == _readUpTo;
        _readUpTo = revision;
        _libraryId = library ?? _libraryId;
        if (!other && !lower)
        {
            if (_hubHas is null && _keptLibraryId != _libraryId)
            {
                _keptLibraryId = _libraryId;
                Save();
            }
            return false;
        }
        StartedOver();
        if (lower || since == 0) return false;
        // The connection may end before it is read: the next one finds its id known already and has to start there too.
        Revision = 0;
        return true;
    }

    /// <summary>This device never synced with this hub: what counts as sent went to another one (a play has one mark for all
    /// hubs), so the hub gets whatever it doesn't have, as one whose library was started again does. The other collections know what each
    /// hub has (<see cref="SharedRecordStore.Adopt"/>). The cases are shared (server-sign-in.json, <c>firstSync</c>).</summary>
    internal static bool IsFirst(long revision, string? library) => revision == 0 && library is null;

    /// <summary>Whether what is known of the hub was read whole by an app that knows a transition's places, its exact length,
    /// its way and the next song's tempo. One that doesn't takes the record without them and goes on past its revision, so after its update they would
    /// never come: everything is read once more then. In the state file only once such a pass is through
    /// (<see cref="CaughtUp"/>); one that broke off is made again. It counts only while the transitions themselves were kept by
    /// such an app all along (<see cref="TransitionSyncState.HasPlaces"/>, <see cref="TransitionSyncState.HasTempo"/>).</summary>
    private bool _hasPlaces;
    /// <summary>This catch-up reads the hub's library from the start; up to where it has.</summary>
    private bool _readsAll;
    private long _readUpTo;

    /// <summary>All of the hub's library up to <see cref="Revision"/> was read by an app that knows the listener's own songs
    /// (docs/own-files.md). One that doesn't leaves out those songs and their plays and goes on past them; it also writes the state
    /// file without <c>ownReadTo</c>, so going back a version for a while is noticed too. Reading from the start is reading all.</summary>
    private bool _ownRead = true;

    private bool MissesOwn => !_ownRead && !_readsAll && Revision != 0;

    private bool MissesPlaces => _transitions is not null && !_hasPlaces && !_readsAll && Revision != 0;

    /// <summary>The hub's library, as it said last; and as the state file has it (<see cref="KeepRevision"/>).</summary>
    private string? _libraryId, _keptLibraryId;

    private void StartedOver()
    {
        _shared?.HubStartedOver();
        Compare();
    }

    /// <summary>From here on what comes from the hub is noted, for <see cref="CaughtUp"/>.</summary>
    private void Compare()
    {
        _hubHas = new Dictionary<(string, string), long>();
        _parts.Clear();
    }

    /// <summary>Null: the hub has what it is known to have. Else its library was started again or is new to
    /// this device, and these are the playlists, plays and transitions that came from it since, with their times. Until the catch-up is through, the versions known
    /// before stay: a playlist changed on two devices is still merged with them.</summary>
    private Dictionary<(string Collection, string Id), long>? _hubHas;

    /// <summary>Everything the hub has is here, and what is pending can be sent. After its library was started again that is
    /// whatever didn't come from it; it drops what it has already, so nothing is there twice.</summary>
    public void CaughtUp()
    {
        if (_readsAll && !_ownRead)
        {
            _ownRead = true;
            Save();
        }
        if (_readsAll && !_hasPlaces && _transitions is not null)
        {
            _hasPlaces = true;
            Save();
            if (_transitions.State is { HasPlaces: false } or { HasTempo: false })
            {
                _transitions.State.HasPlaces = _transitions.State.HasTempo = true;
                _flow!.Changed?.Invoke();
            }
        }
        if (_hubHas is not { } has) return;
        _hubHas = null;
        foreach (var key in _known.Keys.ToList())
        {
            var version = has.GetValueOrDefault((SharedRecords.MixCollection, key)) / 1000;
            if (version >= _known[key]) continue;
            if (version > 0) _known[key] = version;
            else _known.Remove(key);
            _bases.Remove(key);
        }
        foreach (var id in _knownTransitions.Keys.ToList())
        {
            var at = has.GetValueOrDefault((TransitionLedger.Collection, id));
            if (at >= _knownTransitions[id]) continue;
            if (at > 0) _knownTransitions[id] = at;
            else _knownTransitions.Remove(id);
        }
        _plays.HubStartedOver(id => has.TryGetValue((SharedRecords.PlayCollection, id), out var at) ? at / 1000 : null);
        // On disk before the library counts as known: closed in between, the next start would take them for sent.
        _plays.Flush();
        _keptLibraryId = _libraryId;
        Save();
        KeepRevision();
    }

    /// <summary>Sends what the hub doesn't have of them (<see cref="SharedRecordStore.SendAsync"/>).</summary>
    public Task<int> SendSharedAsync(Func<long> hubNow, Func<IReadOnlyList<SharedRecord>, Task<IReadOnlyList<SharedRecord>>> put, Func<int>? putBytes = null) =>
        _shared?.SendAsync(hubNow, put, putBytes) ?? Task.FromResult(0);

    /// <summary>Whether measurements wait, and the next few of them (<see cref="SharedRecordStore.SendBulkAsync"/>).</summary>
    public bool HasBulk => _shared?.HasBulk == true;
    public Task<bool> SendBulkAsync(Func<long> hubNow, Func<IReadOnlyList<SharedRecord>, Task<IReadOnlyList<SharedRecord>>> put, Func<int>? putBytes = null) =>
        _shared?.SendBulkAsync(hubNow, put, putBytes) ?? Task.FromResult(false);
}
