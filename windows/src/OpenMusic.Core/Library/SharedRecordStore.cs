using System.Text;
using System.Text.Json.Nodes;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessHubKit/SharedRecordStore.swift: the same rules, the same files.

/// <summary>A page of the hub's library (<c>library.sync</c>).</summary>
public sealed record SharedPage(long Revision, bool More, IReadOnlyList<SharedRecord> Records);

/// <summary>
/// Everything small that is the same on every device and has no store of its own: one collection of records each (a song, a
/// playlist or a folder by its id, with a little data), kept in <c>&lt;directory&gt;\&lt;collection&gt;.json</c>, shared
/// through the Songless Hub (hub/PROTOCOL.md 7a, "Further collections") and in the backup file (<c>shared</c>,
/// docs/backup.md).
/// <para>A feature declares its collection (<see cref="SharedSpec{T}"/>, in <see cref="Declared"/>) and reads and writes
/// <see cref="Get{T}"/>; everything else happens here: the time of each change, removals, "the newest wins", the caps, saving
/// (a moment later, off the UI thread, never half a file), catching up with a hub, and Private Session.
/// <see cref="LibrarySync"/> carries the records.</para>
/// Single-threaded: use from the UI thread, like the other stores.
/// </summary>
public sealed class SharedRecordStore
{
    /// <summary>Every collection this version knows. A name never gets another meaning.</summary>
    public static IReadOnlyList<SharedSpec> Declared { get; } =
    [
        // shared-collections:begin
        PlaylistFolders.Folders,
        PlaylistFolders.Places,
        Suggestions.SuggestionSpecs.Block,
        Suggestions.SuggestionSpecs.Find,
        Suggestions.SuggestionSpecs.Daily,
        SmartRules.Shared,
        PlaylistLink.Shared,
        LyricsCollections.Lyrics, LyricsCollections.Translations,
        SongSettings.Trim,
        SongSettings.Speed,
        SongSettings.Canvas,
        SongSettings.Setting,
        MeasurementSharing.Beats,
        MeasurementSharing.Silences,
        OwnLink.Shared,
        // shared-collections:end
    ];

    /// <summary>Records in one message to the hub, fewer when they are big (<see cref="LibrarySync.BytesPerPut"/>).</summary>
    public const int RecordsPerPut = 400;

    /// <summary>The hub closes the connection over a message of more than 1 MiB.</summary>
    private const int MaxMessage = 1024 * 1024 - 1024;
    /// <summary>About the bytes of a record as it is sent, beside its id and its data (its times, its collection).</summary>
    internal const int AroundData = 120;

    private readonly List<SharedCollection> _collections = [];
    private readonly Dictionary<string, SharedCollection> _byName = new(StringComparer.Ordinal);
    private readonly Func<int, TimeSpan> _saveDelay;
    private readonly TimeSpan _retryDelay;
    private readonly HashSet<string> _unsaved = new(StringComparer.Ordinal);
    private CancellationTokenSource? _saveScheduled;
    /// <summary>Wait for the next write.</summary>
    private List<Action> _waiting = [];
    /// <summary>The writes on their way (they end with the errors, by collection), in their order, and what waits for each.</summary>
    private readonly List<(Task<List<(string Name, string Error)>> Write, List<Action> Done)> _writing = [];
    private Task _lastWrite = Task.CompletedTask;

    /// <param name="directory">Null keeps everything in memory (demo runs).</param>
    /// <param name="now">This PC's clock, Unix ms.</param>
    /// <param name="saveDelay">How long after a change its file is written, by the number of records in it. Changes meanwhile
    /// go into the same write.</param>
    /// <param name="retryDelay">How long until a file that couldn't be written is tried again (half a minute).</param>
    public SharedRecordStore(string? directory, IEnumerable<SharedSpec>? specs = null, Func<long>? now = null, Func<int, TimeSpan>? saveDelay = null,
        TimeSpan? retryDelay = null)
    {
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(30);
        Now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        _saveDelay = saveDelay ?? (records => TimeSpan.FromSeconds(records > 1000 ? 5 : 1));
        foreach (var spec in specs ?? Declared)
        {
            var collection = spec.Make(this, directory is null ? null : Path.Combine(directory, spec.Name + ".json"));
            _collections.Add(collection);
            _byName[spec.Name] = collection;
        }
    }

    internal Func<long> Now { get; }

    /// <summary>A Private Session is on (<see cref="SharedSpec.IsAutomatic"/>).</summary>
    public Func<bool> IsPrivate { get; set; } = () => false;

    /// <summary>Something changed here that the hub should get.</summary>
    public event Action? LocalChanged;

    /// <summary>A file couldn't be written (it is tried again).</summary>
    public event Action<string>? SaveError;

    /// <summary>A feature couldn't take another device's records (its collection, and why).</summary>
    public event Action<string, Exception>? ListenerFailed;
    internal void RaiseListenerFailed(string collection, Exception error) => ListenerFailed?.Invoke(collection, error);

    /// <summary>The collection a spec declares.</summary>
    public SharedCollection<T> Get<T>(SharedSpec<T> spec) where T : class =>
        _byName.GetValueOrDefault(spec.Name) as SharedCollection<T> ?? throw new InvalidOperationException($"{spec.Name} isn't in SharedRecordStore.Declared");

    /// <summary>Files that couldn't be read in full at launch.</summary>
    public IReadOnlyList<JsonFileProblem> Problems => [.. _collections.Select(c => c.Problem).OfType<JsonFileProblem>()];

    internal void RaiseLocalChanged() => LocalChanged?.Invoke();

    // MARK: Backup

    /// <summary>The collections that go into a backup and have records: data (JSON) by id, by collection.</summary>
    public Dictionary<string, IReadOnlyDictionary<string, string>> Backup() => _collections.Where(c => c.IsInBackup && c.Count > 0)
        .ToDictionary(c => c.Name, c => (IReadOnlyDictionary<string, string>)c.Backup(), StringComparer.Ordinal);

    /// <summary>A backup's records join the ones here, the backup's wins for the same id. Returns how many changed.</summary>
    public int Restore(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> backup) =>
        backup.Sum(p => _byName.GetValueOrDefault(p.Key) is { IsInBackup: true } collection ? collection.Restore(p.Value) : 0);

    /// <summary>The backup file's <c>shared</c>: <c>{ collection: { id: data } }</c>, keys sorted as the iPhone writes them.</summary>
    internal static JsonObject BackupNode(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> shared)
    {
        var node = new JsonObject();
        foreach (var (name, records) in shared.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var collection = new JsonObject();
            foreach (var (id, json) in records.OrderBy(p => p.Key, StringComparer.Ordinal)) collection[id] = JsonNode.Parse(json);
            node[name] = collection;
        }
        return node;
    }

    /// <summary>Entries that can't be read are left out.</summary>
    internal static Dictionary<string, IReadOnlyDictionary<string, string>> FromBackupNode(JsonNode? node)
    {
        var shared = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        if (node is not JsonObject collections) return shared;
        foreach (var (name, value) in collections)
        {
            if (value is not JsonObject entries) continue;
            var records = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (id, data) in entries)
                if (SharedLedger.Canonical(data) is { } json) records[id] = json;
            shared[name] = records;
        }
        return shared;
    }

    // MARK: The hub

    /// <summary>Whether records of this collection belong here.</summary>
    public bool Takes(string collection) => _byName.ContainsKey(collection);

    /// <summary>On every connection, before records go to or come from this hub. True: the hub may have records from before
    /// <paramref name="seen"/> in collections this PC didn't take part in then; <see cref="CatchUpAsync"/> gets them, after the
    /// usual catch-up.</summary>
    /// <param name="seen">The hub's revision this PC has seen, where the usual catch-up starts.</param>
    public bool Adopt(string hub, long seen)
    {
        var behind = false;
        foreach (var collection in _collections)
        {
            if (collection.Ledger.Adopt(hub, seen)) Touched(collection);
            behind |= collection.Ledger.Missing is not null;
        }
        return behind;
    }

    /// <summary>Reads what <see cref="Adopt"/> found missing. The records may be spread over the whole library, so it is
    /// fetched once from the start, and only these collections are applied. That can take a while, so it comes after the usual
    /// catch-up and nothing else waits for it; broken off, the next call goes on from the last page that came.</summary>
    /// <param name="fetch"><c>library.sync</c> from a revision. It throws when this hub isn't the one to sync with any more.</param>
    public async Task CatchUpAsync(string hub, Func<long, Task<SharedPage>> fetch)
    {
        List<SharedCollection> Behind() => [.. _collections.Where(c => c.Ledger.Hub == hub && c.Ledger.Missing is not null)];
        while (Behind() is { Count: > 0 } behind)
        {
            var from = behind.Min(c => c.Ledger.Missing!.Value.From);
            var page = await fetch(from);
            Apply(page.Records);
            var read = page.More && page.Revision > from ? page.Revision : long.MaxValue;
            foreach (var collection in Behind())
            {
                collection.Ledger.Read(read);
                Touched(collection);
            }
        }
    }

    /// <summary>The hub answered with a lower revision than the one asked for: its library was started again.</summary>
    public void HubStartedOver()
    {
        foreach (var collection in _collections)
        {
            collection.Ledger.HubStartedOver();
            Touched(collection);
        }
    }

    /// <summary>Records from the hub, the newer ones win. Collections this version doesn't know are skipped.</summary>
    public void Apply(IEnumerable<SharedRecord> records)
    {
        foreach (var group in records.Where(r => Takes(r.Collection)).GroupBy(r => r.Collection).ToList()) _byName[group.Key].Receive(group);
    }

    /// <summary>The next records the hub doesn't have, as many as fit into a message: collection by collection in the order of
    /// <see cref="Declared"/>, the oldest change first. Call <see cref="Sent"/> with what it took.</summary>
    /// <param name="hubNow">The hub's clock, Unix ms.</param>
    /// <param name="except">What it refused.</param>
    /// <param name="bulk">The collections that wait for the local network (<see cref="SharedSpec.IsBulk"/>) instead of the
    /// others.</param>
    /// <param name="maxBytes">Less than usual on a slow line.</param>
    internal List<SharedRecord> Pending(long hubNow, IReadOnlySet<(string, string)>? except = null, int limit = RecordsPerPut, bool bulk = false,
        int maxBytes = LibrarySync.BytesPerPut)
    {
        var records = new List<SharedRecord>();
        var bytes = 0;
        foreach (var collection in _collections)
        {
            var ledger = collection.Ledger;
            if (ledger.Pending.Count == 0 || collection.IsBulk != bulk) continue;
            ledger.CorrectDates(hubNow);
            Touched(collection);
            foreach (var (id, at, json) in ledger.ToSend())
            {
                if (except?.Contains((collection.Name, id)) == true) continue;
                // In bytes, as it is sent.
                var size = AroundData + Encoding.UTF8.GetByteCount(id) + (json is null ? 0 : Encoding.UTF8.GetByteCount(json));
                // One that fills a message by itself (another app's, written differently here) would only cut the connection.
                if (size > MaxMessage) continue;
                if (records.Count >= limit || (records.Count > 0 && bytes + size > maxBytes)) return records;
                records.Add(new SharedRecord(collection.Name, id, at, Deleted: json is null, Data: json is null ? null : JsonNode.Parse(json)));
                bytes += size;
            }
        }
        return records;
    }

    /// <summary>The hub took these (or has them already, or newer ones).</summary>
    internal void Sent(IEnumerable<SharedRecord> records)
    {
        foreach (var group in records.GroupBy(r => r.Collection))
        {
            if (_byName.GetValueOrDefault(group.Key) is not { } collection) continue;
            foreach (var record in group) collection.Ledger.Sent(record.Id, record.UpdatedAt);
            Touched(collection);
        }
    }

    /// <summary>Sends what the hub doesn't have. Returns how many records it took.</summary>
    /// <param name="hubNow">The hub's clock, Unix ms.</param>
    /// <param name="put"><c>library.put</c>; returns the records the hub took. The rest is left for the next time.</param>
    /// <param name="putBytes">What the line carries in one put (<c>HubClient.PutBytes</c>).</param>
    public async Task<int> SendAsync(Func<long> hubNow, Func<IReadOnlyList<SharedRecord>, Task<IReadOnlyList<SharedRecord>>> put, Func<int>? putBytes = null)
    {
        var refused = new HashSet<(string, string)>();
        var count = 0;
        while (Pending(hubNow(), refused, maxBytes: putBytes?.Invoke() ?? LibrarySync.BytesPerPut) is { Count: > 0 } records)
        {
            var taken = await put(records);
            Sent(taken);
            count += taken.Count;
            refused.UnionWith(records.Select(r => (r.Collection, r.Id)).Except(taken.Select(r => (r.Collection, r.Id))));
        }
        return count;
    }

    /// <summary>So many measurements go at once, with a pause in between (<see cref="BulkPause"/>): a hub on a small
    /// computer takes them beside everything else.</summary>
    public const int BulkPerPut = 100;
    public static readonly TimeSpan BulkPause = TimeSpan.FromSeconds(10);

    /// <summary>Whether measurements wait to be sent.</summary>
    public bool HasBulk => _collections.Any(c => c.IsBulk && c.Ledger.Pending.Count > 0);

    /// <summary>Sends the next few measurements the hub doesn't have. True when more wait: call it again after
    /// <see cref="BulkPause"/>. Ones the hub refuses wait for the next connection.</summary>
    public async Task<bool> SendBulkAsync(Func<long> hubNow, Func<IReadOnlyList<SharedRecord>, Task<IReadOnlyList<SharedRecord>>> put, Func<int>? putBytes = null)
    {
        var records = Pending(hubNow(), limit: BulkPerPut, bulk: true, maxBytes: putBytes?.Invoke() ?? LibrarySync.BytesPerPut);
        if (records.Count == 0) return false;
        var taken = await put(records);
        Sent(taken);
        return taken.Count > 0 && HasBulk;
    }

    // MARK: Saving

    /// <summary>Runs <paramref name="body"/> once everything applied so far is on disk: the hub's revision is only kept then,
    /// so closing Songless in between loses nothing. While a file is left alone because it couldn't be opened, it doesn't run
    /// in this run of the app.</summary>
    public void WhenSaved(Action body)
    {
        if (_unsaved.Count == 0 && _writing.Count == 0) body();
        else _waiting.Add(body);
    }

    internal void Touched(SharedCollection collection)
    {
        if (collection.File is null) return;
        _unsaved.Add(collection.Name);
        _ = SaveLaterAsync(_saveDelay(collection.Ledger.Records.Count));
    }

    /// <summary>Nobody waits for this one, so it says itself when something goes wrong.</summary>
    private async Task SaveLaterAsync(TimeSpan delay)
    {
        if (_saveScheduled is not null) return;
        var scheduled = new CancellationTokenSource();
        _saveScheduled = scheduled;
        try
        {
            // Back on the caller's context (the UI thread).
            await Task.Delay(delay, scheduled.Token);
            _saveScheduled = null;
            await SaveAsync();
        }
        catch (OperationCanceledException)
        {
            // Flushed meanwhile.
        }
        catch (Exception e)
        {
            SaveError?.Invoke($"couldn't save the shared records: {e.Message}");
        }
    }

    private sealed record Job(SharedCollection Collection, SharedLedger.Snapshot Snapshot);

    /// <summary>What is to be written now. A file that couldn't be opened at launch stays as it is (and unsaved).</summary>
    private List<Job> TakeJobs()
    {
        var jobs = _collections.Where(c => _unsaved.Contains(c.Name) && c.Problem is not { SavesBlocked: true }).Select(c => new Job(c, c.Ledger.Copy())).ToList();
        _unsaved.ExceptWith(jobs.Select(j => j.Collection.Name));
        return jobs;
    }

    private static List<(string Name, string Error)> Write(List<Job> jobs)
    {
        var failed = new List<(string, string)>();
        foreach (var (collection, snapshot) in jobs)
        {
            try
            {
                collection.File!.Save(snapshot.Encode());
            }
            catch (Exception e)
            {
                // Whatever it was: the later writes still run, and this one is tried again.
                failed.Add((collection.Name, e.Message));
            }
        }
        return failed;
    }

    internal async Task SaveAsync()
    {
        var jobs = TakeJobs();
        if (jobs.Count == 0) return;
        List<Action> done = [];
        if (_unsaved.Count == 0) (done, _waiting) = (_waiting, []);
        // One after the other, so an older version never replaces a newer one.
        var before = _lastWrite;
        var write = Task.Run(async () =>
        {
            await before.ConfigureAwait(false);
            return Write(jobs);
        });
        _lastWrite = write;
        _writing.Add((write, done));
        var failed = await write;
        var i = _writing.FindIndex(w => w.Write == write);
        if (i < 0) return; // Flush was faster
        if (failed.Count == 0)
        {
            _writing.RemoveAt(i);
            // What waits for this one waits for the ones before it too.
            if (i > 0) _writing[i - 1].Done.AddRange(done);
            else foreach (var body in done) body();
            return;
        }
        // What waits for a later one needs this one's records as well.
        _waiting.InsertRange(0, _writing.Skip(i).SelectMany(w => w.Done).ToList());
        foreach (var later in _writing.Skip(i)) later.Done.Clear();
        _writing.RemoveAt(i);
        Retry(failed);
    }

    /// <summary>These couldn't be written: once more in a while.</summary>
    private void Retry(List<(string Name, string Error)> failed)
    {
        foreach (var (name, error) in failed) SaveError?.Invoke($"couldn't save {name}.json: {error}");
        _unsaved.UnionWith(failed.Select(f => f.Name));
        _ = SaveLaterAsync(_retryDelay);
    }

    /// <summary>Writes what is waiting at once (the app closes).</summary>
    public void Flush()
    {
        if (_unsaved.Count == 0 && _writing.Count == 0) return;
        var scheduled = _saveScheduled;
        _saveScheduled = null;
        scheduled?.Cancel();
        // The ones on their way first: what they couldn't write is written again here.
        foreach (var (write, _) in _writing) _unsaved.UnionWith(write.GetAwaiter().GetResult().Select(f => f.Name));
        _waiting.InsertRange(0, _writing.SelectMany(w => w.Done).ToList());
        _writing.Clear();
        if (Write(TakeJobs()) is { Count: > 0 } failed) Retry(failed);
        if (_unsaved.Count > 0) return;
        var done = _waiting;
        _waiting = [];
        foreach (var body in done) body();
    }
}
