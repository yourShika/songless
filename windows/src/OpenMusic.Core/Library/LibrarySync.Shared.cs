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
        if (_shared is null) Save();
        else _shared.WhenSaved(() =>
        {
            if (_closed) return;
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
    /// library was started again, so it gets these collections once more.</summary>
    public void Answered(long since, long revision)
    {
        if (revision < since) _shared?.HubStartedOver();
    }

    /// <summary>Sends what the hub doesn't have of them (<see cref="SharedRecordStore.SendAsync"/>).</summary>
    public Task<int> SendSharedAsync(Func<long> hubNow, Func<IReadOnlyList<SharedRecord>, Task<IReadOnlyList<SharedRecord>>> put) =>
        _shared?.SendAsync(hubNow, put) ?? Task.FromResult(0);
}
