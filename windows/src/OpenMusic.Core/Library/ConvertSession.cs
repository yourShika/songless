using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

// Port of iOS/OpenMusic/Convert/ConvertSession.swift, plus ConvertJobs (a conversion that broke off goes on later).

/// <summary>One song of the source and what it becomes on the target (iOS <c>ConvertRow</c>).</summary>
public sealed class ConvertRow(int id, Track source)
{
    /// <summary>Its place in the source (a playlist can hold a song twice).</summary>
    public int Id { get; } = id;
    public Track Source { get; } = source;
    /// <summary>The target's search results, best first.</summary>
    public IReadOnlyList<SongMatching.Candidate> Candidates { get; internal set; } = [];
    /// <summary>How sure the first search was; decides the group the row shows in.</summary>
    public SongMatching.Confidence Confidence { get; internal set; } = SongMatching.Confidence.NotFound;
    /// <summary>The song that goes into the new playlist. May come from another service (only a Songless Playlist holds it).</summary>
    public Track? Choice { get; internal set; }
    public bool Skipped { get; internal set; }
    /// <summary>The choice was made in an earlier conversion.</summary>
    public bool Remembered { get; internal set; }
    /// <summary>The search failed (network), not "nothing found".</summary>
    public bool Failed { get; internal set; }
    /// <summary>The choice is in the new playlist already (a conversion that broke off): it stays as it is.</summary>
    public bool Added { get; internal set; }

    public bool IsIncluded => !Skipped && Choice is not null;
}

/// <summary>
/// Matches a playlist's songs on another service, lets the listener check the unsure ones, and makes the new playlist.
/// Each song is searched by its name, version words and main artist; candidates are scored by <see cref="SongMatching"/>.
/// Choices are remembered per song and target (<see cref="ConvertMemory"/>). When making the playlist breaks off, what is
/// in it already is known (<see cref="Job"/>) and <see cref="CreateAsync"/> goes on from there instead of making a second
/// one. Use from the UI thread; the providers do their network work off it.
/// </summary>
public sealed class ConvertSession
{
    /// <summary>Songs added per request.</summary>
    public const int BatchSize = 50;

    private readonly ConvertMemory _memory;
    private readonly ConvertJobs _jobs;
    private readonly Action<string>? _log;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    /// <summary>The rows behind <see cref="Job"/>'s songs, in its order.</summary>
    private List<ConvertRow> _sent = [];

    /// <param name="source">Where the songs come from ("spotify:…", "mix:…"), so a conversion that broke off is found again.</param>
    /// <param name="delay">Waiting (tests).</param>
    public ConvertSession(string title, string source, IReadOnlyList<Track> tracks, IMusicProvider target, ConvertMemory memory, ConvertJobs jobs,
        Action<string>? log = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        Name = Title = title;
        Source = source;
        Target = target;
        Rows = [.. tracks.Select((t, i) => new ConvertRow(i, t))];
        (_memory, _jobs, _log, _delay) = (memory, jobs, log, delay ?? Task.Delay);
    }

    public string Title { get; }
    public string Source { get; }
    /// <summary>The service the songs are matched on.</summary>
    public IMusicProvider Target { get; }
    public IReadOnlyList<ConvertRow> Rows { get; }
    /// <summary>The new playlist's name; empty means the source's.</summary>
    public string Name { get; set; }
    public string FinalName => Name.Trim() is { Length: > 0 } name ? name : Title;
    /// <summary>Make a Songless Playlist from the matches (it can hold songs from other services too).</summary>
    public bool SaveAsMix { get; set; }
    /// <summary>The playlist on the target once it exists and until every song is in it.</summary>
    public ConvertJob? Job { get; private set; }
    public bool IsCreating { get; private set; }

    /// <summary>A row's choice changed, songs arrived in the new playlist, or creating started or ended.</summary>
    public event Action? Changed;

    public IReadOnlyList<ConvertRow> Group(SongMatching.Confidence confidence) => [.. Rows.Where(r => r.Confidence == confidence)];

    // MARK: Matching

    /// <summary>Looks every song up, a few at a time: enough to be quick, few enough that the services don't refuse.
    /// <paramref name="done"/>: how many are matched so far.</summary>
    public async Task MatchAsync(Action<int>? done = null, CancellationToken ct = default)
    {
        var next = -1;
        var matched = 0;
        async Task Lane()
        {
            while (Interlocked.Increment(ref next) is var i && i < Rows.Count)
            {
                ct.ThrowIfCancellationRequested();
                await MatchAsync(Rows[i], ct).ConfigureAwait(true);
                done?.Invoke(Interlocked.Increment(ref matched));
            }
        }
        // YouTube Music: two at a time (a block of this network costs far more than a slower convert).
        var lanes = Target.Id switch { ProviderId.Spotify => 3, ProviderId.YouTubeMusic => 2, _ => 4 };
        await Task.WhenAll(Enumerable.Range(0, lanes).Select(_ => Lane())).ConfigureAwait(true);
    }

    private async Task MatchAsync(ConvertRow row, CancellationToken ct)
    {
        var song = row.Source;
        // Already on the target: nothing to look for.
        if (song.Provider == Target.Id)
        {
            row.Choice = song;
            row.Confidence = SongMatching.Confidence.Confident;
            return;
        }
        if (_memory.Choice(song, Target.Id) is { } memory)
        {
            row.Choice = memory.Track;
            row.Skipped = memory.Track is null;
            row.Confidence = SongMatching.Confidence.Confident;
            row.Remembered = true;
            return;
        }
        try
        {
            var query = SongMatching.Query(song);
            var results = await SearchAsync(Target, query, ct).ConfigureAwait(true);
            var (ranked, confidence) = SongMatching.Rank(results, song);
            if (confidence != SongMatching.Confidence.Confident)
            {
                // A second, plainer search: the name alone with the main artist (no version words, no extras).
                var plain = string.Join(' ', new[] { SongMatching.Parts(song.Title).Base, SongMatching.Normalize(song.Artists.FirstOrDefault()?.Name ?? "") }.Where(s => s.Length > 0));
                if (plain.Length > 0 && !plain.Equals(query, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var more = await SearchAsync(Target, plain, ct).ConfigureAwait(true);
                        if (more.Count > 0) (ranked, confidence) = SongMatching.Rank(results.Concat(more), song);
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        _log?.Invoke($"a second {Target.Id.RawValue()} search failed: {e.Message}");
                    }
                }
            }
            row.Candidates = [.. ranked.Take(8).Where(c => c.Score.Value >= SongMatching.CandidateScore / 2)];
            row.Confidence = confidence;
            row.Choice = confidence == SongMatching.Confidence.NotFound ? null : ranked[0].Track;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            row.Failed = true;
            row.Confidence = SongMatching.Confidence.NotFound;
            _log?.Invoke($"a {Target.Id.RawValue()} search failed: {e.Message}");
        }
    }

    /// <summary>Songs on <paramref name="service"/> for a query; waits and tries again when it says "too many requests".</summary>
    public async Task<IReadOnlyList<Track>> SearchAsync(IMusicProvider service, string query, CancellationToken ct = default)
    {
        for (var wait = 2; ; wait *= 2)
        {
            try
            {
                return (await service.SearchAsync(query, SearchScope.Songs, ct).ConfigureAwait(true)).Tracks;
            }
            catch (ProviderException e) when (e.Kind == ProviderErrorKind.RateLimited && wait < 16)
            {
                _log?.Invoke($"{service.Id.RawValue()} asks to slow down; waiting {wait} s");
                await _delay(TimeSpan.FromSeconds(wait), ct).ConfigureAwait(true);
            }
        }
    }

    // MARK: Choices

    public void Choose(ConvertRow row, Track track)
    {
        if (row.Added) return;
        row.Choice = track;
        row.Skipped = false;
        row.Remembered = false;
        Changed?.Invoke();
    }

    public void SetSkipped(ConvertRow row, bool skipped)
    {
        if (row.Added || row.Skipped == skipped) return;
        row.Skipped = skipped;
        Changed?.Invoke();
    }

    /// <summary>Chosen songs from a service other than the target: only a Songless Playlist can hold them.</summary>
    public int ForeignCount => Rows.Count(r => r.IsIncluded && r.Choice!.Provider != Target.Id);

    private IEnumerable<ConvertRow> IncludedRows => Rows.Where(r => r.IsIncluded && (SaveAsMix || r.Choice!.Provider == Target.Id));

    /// <summary>What goes into the new playlist, in the source's order.</summary>
    public IReadOnlyList<Track> Included => [.. IncludedRows.Select(r => r.Choice!)];

    /// <summary>The songs that don't: skipped, not found, or from a service the playlist can't hold.</summary>
    public IReadOnlyList<Track> LeftOut => [.. Rows.Except(IncludedRows).Select(r => r.Source)];

    /// <summary>Keeps the choices for the next conversion.</summary>
    public void Remember() => _memory.Remember(
        Rows.Where(r => r.Source.Provider != Target.Id && (r.Skipped || r.Choice is not null)).Select(r => (r.Source, r.Skipped ? null : r.Choice)), Target.Id);

    // MARK: Create

    /// <summary>Makes the playlist on the target and fills it, or goes on filling the one an earlier try left unfinished.
    /// Throws when it breaks off; <see cref="Job"/> then says how far it came (null: no playlist was made).</summary>
    public async Task<ConvertJob> CreateAsync(PlaylistWriteAccount account, string? description, CancellationToken ct = default)
    {
        if (IsCreating) throw new InvalidOperationException("already creating");
        CheckJob();
        IsCreating = true;
        Changed?.Invoke();
        try
        {
            Remember();
            var resumes = Job is not null;
            // What is in the playlist stays first; the rest follows with the choices as they are now.
            _sent = [.. _sent.Where(r => r.Added), .. IncludedRows.Where(r => !r.Added)];
            var tracks = _sent.Select(r => r.Choice!).ToList();
            if (Job is { } job) Job = job with { Tracks = tracks };
            else
            {
                var made = await Target.CreatePlaylistAsync(FinalName, description, account, ct).ConfigureAwait(true);
                Job = new ConvertJob(Guid.NewGuid(), Source, Target.Id, made.ProviderID, FinalName, tracks, 0, DateTimeOffset.UtcNow);
            }
            _jobs.Save(Job);
            var finished = await _jobs.FillAsync(Job, Target, account, resumes, NoteProgress, ct).ConfigureAwait(true);
            Job = null;
            return finished;
        }
        finally
        {
            IsCreating = false;
            Changed?.Invoke();
        }
    }

    private void NoteProgress(ConvertJob job)
    {
        Job = job;
        for (var i = 0; i < job.Done && i < _sent.Count; i++) _sent[i].Added = true;
        Changed?.Invoke();
    }

    /// <summary>Deletes the unfinished playlist on the service; creating then starts from nothing.</summary>
    public async Task DiscardAsync(PlaylistWriteAccount account, CancellationToken ct = default)
    {
        if (Job is not { } job || IsCreating) return;
        await _jobs.DeleteAsync(job, Target, account, ct).ConfigureAwait(true);
        CheckJob();
    }

    /// <summary>The unfinished playlist may have been finished or deleted elsewhere meanwhile (Convert asked for again):
    /// then it isn't this session's to go on with.</summary>
    public void CheckJob()
    {
        if (IsCreating || Job is not { } job || _jobs.All.Any(j => j.Id == job.Id)) return;
        Job = null;
        _sent = [];
        foreach (var row in Rows) row.Added = false;
        Changed?.Invoke();
    }
}

/// <summary>A playlist being filled on a service: the songs it gets, in order, and how many are in it.</summary>
public sealed record ConvertJob(Guid Id, string Source, ProviderId Target, string PlaylistId, string Title, IReadOnlyList<Track> Tracks, int Done, DateTimeOffset Updated)
{
    public int Total => Tracks.Count;
}

/// <summary>
/// Conversions that aren't finished (<c>convert-pending.json</c>), so one that broke off, or that Songless was closed
/// during, goes on where it stopped. Null path: kept in memory (demo runs, tests).
/// </summary>
public sealed class ConvertJobs
{
    /// <summary>After a month nobody goes on with one.</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromDays(30);

    private readonly JsonFileStore<List<ConvertJob>>? _file;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Action<string>? _log;
    private readonly HashSet<Guid> _filling = [];
    private List<ConvertJob> _jobs = [];

    public ConvertJobs(string? path, Action<string>? log = null, Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _log = log;
        if (path is null) return;
        _file = new JsonFileStore<List<ConvertJob>>(path, bytes => Decode(Encoding.UTF8.GetString(bytes)), () => _clock().ToLocalTime());
        _jobs = [.. (_file.Load() ?? []).Where(j => j.Updated > _clock() - Keep)];
    }

    public IReadOnlyList<ConvertJob> All => _jobs;

    /// <summary>The unfinished conversion of this playlist to that service, or null.</summary>
    public ConvertJob? For(string source, ProviderId target) => _jobs.LastOrDefault(j => j.Source == source && j.Target == target);

    /// <summary>Its songs are being added right now.</summary>
    public bool IsFilling(Guid id) => _filling.Contains(id);

    /// <summary>A job was finished or deleted.</summary>
    public event Action? Removed;

    public void Save(ConvertJob job)
    {
        _jobs.RemoveAll(j => j.Id == job.Id);
        _jobs.Add(job with { Updated = _clock() });
        Write();
    }

    public void Remove(Guid id)
    {
        if (_jobs.RemoveAll(j => j.Id == id) == 0) return;
        Write();
        Removed?.Invoke();
    }

    /// <summary>Adds the songs that aren't in the playlist yet, a batch at a time, and forgets the job when all are in.
    /// <paramref name="progress"/> gets the job after each batch. <paramref name="resumes"/>: the playlist is looked at
    /// first, as the batch that broke off may have arrived all the same.</summary>
    public async Task<ConvertJob> FillAsync(ConvertJob job, IMusicProvider service, PlaylistWriteAccount account, bool resumes,
        Action<ConvertJob>? progress = null, CancellationToken ct = default)
    {
        if (!_filling.Add(job.Id)) throw new InvalidOperationException("already adding these songs");
        try
        {
            return await FillOnceAsync(job, service, account, resumes, progress, ct).ConfigureAwait(true);
        }
        finally
        {
            _filling.Remove(job.Id);
        }
    }

    private async Task<ConvertJob> FillOnceAsync(ConvertJob job, IMusicProvider service, PlaylistWriteAccount account, bool resumes,
        Action<ConvertJob>? progress, CancellationToken ct)
    {
        if (resumes && job.Done < job.Total && await CountAsync(job, service, ct).ConfigureAwait(true) is { } count
            && count > job.Done && count <= Math.Min(job.Total, job.Done + ConvertSession.BatchSize))
        {
            _log?.Invoke($"the last batch had arrived: {count} of {job.Total} songs are in the playlist");
            job = job with { Done = count };
            Save(job);
        }
        progress?.Invoke(job);
        while (job.Done < job.Total)
        {
            ct.ThrowIfCancellationRequested();
            var batch = job.Tracks.Skip(job.Done).Take(ConvertSession.BatchSize).ToList();
            await service.AddAsync(batch, job.PlaylistId, account, ct).ConfigureAwait(true);
            job = job with { Done = job.Done + batch.Count };
            Save(job);
            progress?.Invoke(job);
        }
        Remove(job.Id);
        return job;
    }

    private async Task<int?> CountAsync(ConvertJob job, IMusicProvider service, CancellationToken ct)
    {
        try
        {
            return (await service.UncachedPlaylistAsync(job.PlaylistId, ct).ConfigureAwait(true)).Playlist.TrackCount;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log?.Invoke($"couldn't read the unfinished playlist: {e.Message}");
            return null;
        }
    }

    /// <summary>Deletes the unfinished playlist on its service (one that is gone already is fine) and forgets the job.</summary>
    public async Task DeleteAsync(ConvertJob job, IMusicProvider service, PlaylistWriteAccount account, CancellationToken ct = default)
    {
        try
        {
            await service.DeletePlaylistAsync(job.PlaylistId, account, ct).ConfigureAwait(true);
        }
        catch (ProviderException e) when (e.Kind == ProviderErrorKind.NotFound)
        {
        }
        Remove(job.Id);
    }

    private void Write()
    {
        if (_file is null) return;
        try
        {
            _file.Save(Encoding.UTF8.GetBytes(Encode(_jobs)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log?.Invoke($"couldn't save the unfinished conversions: {e.Message}");
        }
    }

    internal static string Encode(IEnumerable<ConvertJob> jobs)
    {
        var array = new JsonArray();
        foreach (var j in jobs)
            array.Add((JsonNode)new JsonObject
            {
                ["done"] = j.Done,
                ["id"] = j.Id.ToString().ToUpperInvariant(),
                ["playlist"] = j.PlaylistId,
                ["source"] = j.Source,
                ["target"] = j.Target.RawValue(),
                ["title"] = j.Title,
                ["tracks"] = JsonNode.Parse(OpenMusicJson.Serialize(j.Tracks.ToList(), OpenMusicJsonContext.Default.ListTrack)),
                ["updated"] = MixStore.Iso(j.Updated),
            });
        return array.ToJsonString(MixStore.Indented);
    }

    internal static List<ConvertJob> Decode(string json) =>
    [
        .. (JsonNode.Parse(json) as JsonArray ?? throw new JsonException("not a list of conversions")).OfType<JsonObject>().Select(o =>
        {
            var tracks = OpenMusicJson.Deserialize(o["tracks"]!.ToJsonString(), OpenMusicJsonContext.Default.ListTrack) ?? [];
            return new ConvertJob(Guid.Parse(o["id"]!.GetValue<string>()), o["source"]!.GetValue<string>(),
                ProviderIdExtensions.Parse(o["target"]!.GetValue<string>()) ?? throw new JsonException("unknown service"),
                o["playlist"]!.GetValue<string>(), o["title"]!.GetValue<string>(), tracks,
                Math.Clamp(o["done"]!.GetValue<int>(), 0, tracks.Count), MixStore.ParseIso(o["updated"]));
        }),
    ];
}

/// <summary>
/// Which song each converted song became on each service (<c>convert-choices.json</c>, the iPhone's format): converting a
/// playlist again, or a longer version of it, starts from these. Null path: kept in memory.
/// </summary>
public sealed class ConvertMemory
{
    /// <summary>The newest are plenty.</summary>
    public const int Limit = 4000;

    /// <param name="Track">Null: the listener skipped the song.</param>
    public sealed record Entry(Track? Track, DateTimeOffset Date);

    private readonly JsonFileStore<Dictionary<string, Entry>>? _file;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Action<string>? _log;
    private Dictionary<string, Entry>? _entries;

    public ConvertMemory(string? path, Action<string>? log = null, Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _log = log;
        if (path is not null)
            _file = JsonFileStore<Dictionary<string, Entry>>.Lenient(path, bytes => Decode(Encoding.UTF8.GetString(bytes)), () => _clock().ToLocalTime());
    }

    private static string Key(Track song, ProviderId target) => $"{song.Id}>{target.RawValue()}";

    /// <summary>Read when first asked: most launches convert nothing.</summary>
    private Dictionary<string, Entry> Entries => _entries ??= _file?.Load() ?? [];

    public int Count => Entries.Count;

    public Entry? Choice(Track song, ProviderId target) => Entries.GetValueOrDefault(Key(song, target));

    public void Remember(IEnumerable<(Track Song, Track? Choice)> choices, ProviderId target)
    {
        var now = _clock();
        var any = false;
        foreach (var (song, choice) in choices)
        {
            Entries[Key(song, target)] = new Entry(choice, now);
            any = true;
        }
        if (!any) return;
        if (Entries.Count > Limit)
            foreach (var key in Entries.OrderBy(e => e.Value.Date).Take(Entries.Count - Limit).Select(e => e.Key).ToList()) Entries.Remove(key);
        if (_file is null) return;
        try
        {
            _file.Save(Encoding.UTF8.GetBytes(Encode(Entries)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log?.Invoke($"couldn't save the choices: {e.Message}");
        }
    }

    internal static string Encode(IReadOnlyDictionary<string, Entry> entries)
    {
        var root = new JsonObject();
        foreach (var (key, entry) in entries)
        {
            var node = new JsonObject { ["date"] = MixStore.Iso(entry.Date) };
            if (entry.Track is { } track) node["track"] = JsonNode.Parse(OpenMusicJson.Serialize(track, OpenMusicJsonContext.Default.Track));
            root[key] = node;
        }
        return root.ToJsonString(MixStore.Indented);
    }

    internal static (Dictionary<string, Entry> Entries, int Skipped) Decode(string json)
    {
        var entries = new Dictionary<string, Entry>();
        var skipped = 0;
        foreach (var (key, node) in JsonNode.Parse(json) as JsonObject ?? throw new JsonException("not a set of choices"))
        {
            try
            {
                var track = node!["track"] is { } t ? OpenMusicJson.Deserialize(t.ToJsonString(), OpenMusicJsonContext.Default.Track) : null;
                entries[key] = new Entry(track, MixStore.ParseIso(node["date"]));
            }
            catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or NullReferenceException)
            {
                skipped++;
            }
        }
        return (entries, skipped);
    }
}
