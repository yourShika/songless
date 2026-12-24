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
        IsList = tracks.Any(t => t.IsListed);
        (_memory, _jobs, _log, _delay) = (memory, jobs, log, delay ?? Task.Delay);
    }

    public string Title { get; }
    public string Source { get; }
    /// <summary>The service the songs are matched on.</summary>
    public IMusicProvider Target { get; }
    public IReadOnlyList<ConvertRow> Rows { get; }
    /// <summary>For a list of songs (a text, a screenshot, a file): the services to look on when a song's own or the target
    /// doesn't have it. Only a Songless Playlist holds those.</summary>
    public IReadOnlyList<IMusicProvider> Others { get; init; } = [];
    /// <summary>The songs come from a list, not from a service (<see cref="ListedSongs"/>). Some may be on a service already
    /// (Stats with an imported history): those stay as they are.</summary>
    public bool IsList { get; }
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

    /// <summary>Nothing to look for, nor to remember: the song is on the target already, or it is a list's that has its
    /// service.</summary>
    private bool IsThere(Track song) => !song.IsListed && (IsList || song.Provider == Target.Id);

    private async Task MatchAsync(ConvertRow row, CancellationToken ct)
    {
        var song = row.Source;
        if (IsThere(song))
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
        if (song.IsListed)
        {
            await MatchListedAsync(row, ct).ConfigureAwait(true);
            return;
        }
        if (song.IsOwn && MatchOf?.Invoke(song) is { } match)
        {
            if (match.Provider == Target.Id)
            {
                row.Choice = match;
                row.Confidence = SongMatching.Confidence.Confident;
                return;
            }
            song = match;
        }
        try
        {
            var (ranked, confidence) = await LookUpAsync(Target, song, ct).ConfigureAwait(true);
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

    /// <summary>A service's songs for <paramref name="song"/>, best first: by name, version words and main artist, and once
    /// more in plain words when that leaves a doubt.</summary>
    private async Task<(IReadOnlyList<SongMatching.Candidate> Ranked, SongMatching.Confidence Confidence)> LookUpAsync(IMusicProvider service, Track song, CancellationToken ct)
    {
        var query = SongMatching.Query(song);
        var results = await SearchAsync(service, query, ct).ConfigureAwait(true);
        var (ranked, confidence) = SongMatching.Rank(results, song);
        if (confidence != SongMatching.Confidence.Confident)
        {
            var plain = SongMatching.SecondQuery(song, nothingFound: confidence == SongMatching.Confidence.NotFound);
            if (plain.Length > 0 && !plain.Equals(query, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var more = await SearchAsync(service, plain, ct).ConfigureAwait(true);
                    if (more.Count > 0) (ranked, confidence) = SongMatching.Rank(results.Concat(more), song);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _log?.Invoke($"a second {service.Id.RawValue()} search failed: {e.Message}");
                }
            }
        }
        return (ranked, confidence);
    }

    /// <summary>A song of a list: looked up on the service its link names, then on the target, and on the others only when
    /// neither has it.</summary>
    private async Task MatchListedAsync(ConvertRow row, CancellationToken ct)
    {
        var song = row.Source;
        var services = Others.Where(p => p.Id == song.Provider && p.Id != Target.Id).Append(Target).Concat(Others.Where(p => p.Id != song.Provider && p.Id != Target.Id));
        foreach (var service in services)
        {
            var isLinked = service.Id == song.Provider && song.ListedId is not null;
            try
            {
                if (song.IsOnlyLink)
                {
                    if (!isLinked) continue;
                    row.Choice = await service.TrackAsync(song.ListedId!, ct).ConfigureAwait(true);
                    row.Confidence = SongMatching.Confidence.Confident;
                    return;
                }
                var (ranked, confidence) = await LookUpAsync(service, song, ct).ConfigureAwait(true);
                if (isLinked && ranked.FirstOrDefault(c => c.Track.ProviderID == song.ListedId) is { } linked)
                {
                    ranked = [linked, .. ranked.Where(c => c != linked)];
                    confidence = SongMatching.Confidence.Confident;
                }
                row.Candidates = [.. row.Candidates.Concat(ranked.Take(8).Where(c => c.Score.Value >= SongMatching.CandidateScore / 2)).Take(8)];
                if (confidence == SongMatching.Confidence.NotFound) continue;
                row.Failed = false;
                row.Confidence = confidence;
                row.Choice = ranked[0].Track;
                return;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                row.Failed = true;
                _log?.Invoke($"a {service.Id.RawValue()} search failed: {e.Message}");
            }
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

    /// <summary>The service's song one of the listener's files stands for (<see cref="OwnShare.Shared"/>): taken when it is on the
    /// target, else looked for there in the file's place. Without one the file's own names are looked for.</summary>
    public Func<Track, Track?>? MatchOf { get; init; }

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

    /// <summary>Keeps the choices for the next conversion. A file's match isn't one: the listener may change it.</summary>
    public void Remember() => _memory.Remember(
        Rows.Where(r => !IsThere(r.Source) && (r.Skipped || r.Choice is { } choice && !(r.Source.IsOwn && MatchOf?.Invoke(r.Source)?.Id == choice.Id))).Select(r => (r.Source, r.Skipped ? null : r.Choice)), Target.Id);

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
            ConvertJob finished;
            if (Job is { } job)
                finished = await _jobs.FillAsync(job, Target, account, resumes: true, NoteProgress, ct, (j, order) => ApplyChoicesAsync(j, order, account, ct)).ConfigureAwait(true);
            else
            {
                _sent = [.. IncludedRows];
                var made = await LostCreateAsync(ct).ConfigureAwait(true) ?? await CreateOnceAsync(description, account, ct).ConfigureAwait(true);
                Job = new ConvertJob(Guid.NewGuid(), Source, Target.Id, made.ProviderID, FinalName, [.. _sent.Select(r => r.Choice!)], 0, DateTimeOffset.UtcNow) { AccountId = account.AccountId };
                _jobs.Save(Job);
                finished = await _jobs.FillAsync(Job, Target, account, resumes: false, NoteProgress, ct).ConfigureAwait(true);
            }
            Job = null;
            return finished;
        }
        finally
        {
            IsCreating = false;
            Changed?.Invoke();
        }
    }

    // MARK: A create whose answer got lost (audit 2026-12-20, BUG-29)

    /// <summary>The listener's own playlists of the name before a create whose answer didn't come (a network error, a
    /// server error): one more of that name there afterwards, and empty, is the one that create made.</summary>
    private (string Name, HashSet<string> Ids)? _beforeLostCreate;

    /// <summary>Most pages of the listener's playlists looked through for one.</summary>
    private const int NamedPlaylistPages = 5;

    private async Task<Playlist> CreateOnceAsync(string? description, PlaylistWriteAccount account, CancellationToken ct)
    {
        var name = FinalName;
        HashSet<string>? before = null;
        try
        {
            before = await NamedPlaylistsAsync(name, ct).ConfigureAwait(true);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Not known: a lost answer can't be told apart from a playlist of the same name, and nothing is taken.
        }
        try
        {
            return await Target.CreatePlaylistAsync(name, description, account, ct).ConfigureAwait(true);
        }
        catch (Exception e) when (before is not null && !ct.IsCancellationRequested && AnswerMayBeLost(e))
        {
            _beforeLostCreate = (name, before);
            if (await LostCreateAsync(ct).ConfigureAwait(true) is { } made) return made;
            throw;
        }
    }

    /// <summary>The playlist an earlier create made though its answer was lost: the one new, empty playlist of the name.
    /// Null when there is none (or it can't be looked at now: then the next try looks again).</summary>
    private async Task<Playlist?> LostCreateAsync(CancellationToken ct)
    {
        if (_beforeLostCreate is not { } before || before.Name != FinalName) return null;
        HashSet<string> now;
        try
        {
            now = await NamedPlaylistsAsync(before.Name, ct).ConfigureAwait(true);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null;
        }
        _beforeLostCreate = null;
        var fresh = now.Except(before.Ids).ToList();
        if (fresh.Count != 1) return null;
        try
        {
            var detail = await Target.UncachedPlaylistAsync(fresh[0], ct).ConfigureAwait(true);
            return detail.Tracks.Count == 0 && detail.Continuation is null ? detail.Playlist : null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null;
        }
    }

    private async Task<HashSet<string>> NamedPlaylistsAsync(string name, CancellationToken ct)
    {
        var ids = new HashSet<string>();
        string? next = null;
        for (var page = 0; page < NamedPlaylistPages; page++)
        {
            var got = await Target.LibraryAsync(LibraryKind.Playlists, next, ct).ConfigureAwait(true);
            foreach (var item in got.Items)
                if (item is MediaItem.PlaylistItem { Playlist: var p } && p.Title == name) ids.Add(p.ProviderID);
            if ((next = got.Continuation) is null) break;
        }
        return ids;
    }

    /// <summary>The service may have made the playlist and only its answer went missing.</summary>
    private static bool AnswerMayBeLost(Exception e) =>
        NetworkErrors.Is(e) || e is ProviderException { Kind: ProviderErrorKind.Server or ProviderErrorKind.Network } || e is TaskCanceledException;

    /// <summary>The job going on with the choices as they are now: what is in the playlist stays first, the rest follows in
    /// the source's order. A song of a batch that had arrived after all, but was skipped or exchanged since, is taken out
    /// again.</summary>
    private async Task<ConvertJob> ApplyChoicesAsync(ConvertJob job, IReadOnlyList<int> order, PlaylistWriteAccount account, CancellationToken ct)
    {
        var there = order.Take(job.Done).Select(i => _sent[i]).Zip(job.Tracks, (row, track) => (Row: row, Track: track)).ToList();
        var kept = there.Where(p => p.Row.IsIncluded && p.Row.Choice!.Id == p.Track.Id).ToList();
        var before = _sent.Count(r => r.Added);
        // With only a part of the batch there, the listener may have put those songs in by hand: they stay.
        var wholeBatch = job.Done - before == Math.Min(BatchSize, job.Total - before);
        if (kept.Count < there.Count && wholeBatch)
        {
            // Removing takes out every copy of a song: one that a kept row has as well stays.
            var keep = kept.Select(p => p.Track.Id).ToHashSet();
            var unwanted = there.Except(kept).Select(p => p.Track).Where(t => !keep.Contains(t.Id)).DistinctBy(t => t.Id).ToList();
            if (unwanted.Count > 0) await Target.RemoveAsync(unwanted, job.PlaylistId, account, ct).ConfigureAwait(true);
        }
        var rows = kept.Select(p => p.Row).ToHashSet();
        _sent = [.. kept.Select(p => p.Row), .. IncludedRows.Where(r => !rows.Contains(r))];
        return job with { Tracks = [.. _sent.Select(r => r.Choice!)], Done = kept.Count };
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

    /// <summary>The unfinished playlist may have been finished or deleted elsewhere meanwhile (Convert asked for again), or
    /// another account may have signed in: then it isn't this session's to go on with.</summary>
    public void CheckJob()
    {
        if (IsCreating || Job is not { } job) return;
        if (_jobs.All.Any(j => j.Id == job.Id) && (Target.AuthStatus.Account?.Id is not { } account || job.IsOf(account))) return;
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

    /// <summary>So many songs after the first <see cref="Done"/> were sent without an answer yet: they may be in the playlist.</summary>
    public int Sending { get; init; }

    /// <summary>The account the playlist was made on; null when the service didn't tell.</summary>
    public string? AccountId { get; init; }

    public bool IsOf(string? account) => AccountId is null || AccountId == account;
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

    /// <summary>The unfinished conversion of this playlist to that service and account, or null.</summary>
    public ConvertJob? For(string source, ProviderId target, string? account) => _jobs.LastOrDefault(j => j.Source == source && j.Target == target && j.IsOf(account));

    /// <summary>Its songs are being added right now.</summary>
    public bool IsFilling(Guid id) => _filling.Contains(id);

    /// <summary>A job was finished, deleted or forgotten.</summary>
    public event Action? Removed;

    public void Save(ConvertJob job)
    {
        _jobs.RemoveAll(j => j.Id == job.Id);
        _jobs.Add(job with { Updated = _clock() });
        Write();
    }

    /// <summary>Forgets a job; its playlist stays as it is.</summary>
    public void Remove(Guid id)
    {
        if (_jobs.RemoveAll(j => j.Id == id) == 0) return;
        Write();
        Removed?.Invoke();
    }

    /// <summary>Adds the songs that aren't in the playlist yet, a batch at a time, and forgets the job when all are in.
    /// <paramref name="progress"/> gets the job after each batch. <paramref name="resumes"/>: a batch that went out without an
    /// answer is looked for in the playlist first, as it may have arrived all the same. <paramref name="change"/> may then
    /// change what is still to come; it gets the job and where each of its songs stood before.</summary>
    public async Task<ConvertJob> FillAsync(ConvertJob job, IMusicProvider service, PlaylistWriteAccount account, bool resumes,
        Action<ConvertJob>? progress = null, CancellationToken ct = default, Func<ConvertJob, IReadOnlyList<int>, Task<ConvertJob>>? change = null)
    {
        if (!job.IsOf(account.AccountId)) throw PlaylistEditException.AccountChanged();
        if (!_filling.Add(job.Id)) throw new InvalidOperationException("already adding these songs");
        try
        {
            if (resumes)
            {
                (job, var order) = await CheckAsync(_jobs.FirstOrDefault(j => j.Id == job.Id) ?? job, service, ct).ConfigureAwait(true);
                if (change is not null) job = await change(job, order).ConfigureAwait(true);
                Save(job);
            }
            return await AddRestAsync(job, service, account, progress, ct).ConfigureAwait(true);
        }
        finally
        {
            _filling.Remove(job.Id);
        }
    }

    private async Task<ConvertJob> AddRestAsync(ConvertJob job, IMusicProvider service, PlaylistWriteAccount account, Action<ConvertJob>? progress, CancellationToken ct)
    {
        progress?.Invoke(job);
        while (job.Done < job.Total)
        {
            ct.ThrowIfCancellationRequested();
            var batch = job.Tracks.Skip(job.Done).Take(ConvertSession.BatchSize).ToList();
            // Noted before it goes out: should the answer never come, the next try knows what to look for.
            Save(job with { Sending = batch.Count });
            await service.AddAsync(batch, job.PlaylistId, account, ct).ConfigureAwait(true);
            job = job with { Done = job.Done + batch.Count };
            Save(job);
            progress?.Invoke(job);
        }
        Remove(job.Id);
        return job;
    }

    /// <summary>Compares the batch that went out without an answer with what the playlist holds. Its songs that are there
    /// follow the ones already in, the others come next; the second value says where each song stood before. Throws when the
    /// playlist can't be read to its end: guessing would add songs twice or leave some out.</summary>
    private async Task<(ConvertJob Job, IReadOnlyList<int> Order)> CheckAsync(ConvertJob job, IMusicProvider service, CancellationToken ct)
    {
        var all = Enumerable.Range(0, job.Total).ToList();
        if (job.Sending == 0) return (job, all);
        var there = new Dictionary<string, int>();
        foreach (var track in await ReadAsync(job.PlaylistId, service, ct).ConfigureAwait(true)) there[track.Id] = there.GetValueOrDefault(track.Id) + 1;
        var left = new Dictionary<string, int>(there);
        foreach (var track in job.Tracks.Take(job.Done)) left[track.Id] = left.GetValueOrDefault(track.Id) - 1;

        var batch = all.Skip(job.Done).Take(job.Sending).ToList();
        var arrived = new HashSet<int>();
        foreach (var i in batch)
        {
            var id = job.Tracks[i].Id;
            if (left.GetValueOrDefault(id) <= 0) continue;
            left[id]--;
            arrived.Add(i);
        }
        // YouTube Music keeps one copy of a song that is sent twice: with its batch there, the one copy is all there will be.
        if (arrived.Count > 0) arrived.UnionWith(batch.Where(i => there.ContainsKey(job.Tracks[i].Id)));
        _log?.Invoke($"{arrived.Count} of the last {batch.Count} songs had arrived");
        List<int> order = [.. all.Take(job.Done), .. batch.Where(arrived.Contains), .. batch.Where(i => !arrived.Contains(i)), .. all.Skip(job.Done + batch.Count)];
        return (job with { Tracks = [.. order.Select(i => job.Tracks[i])], Done = job.Done + arrived.Count, Sending = 0 }, order);
    }

    /// <summary>Every entry of the playlist as it is on the service now, a song that is in it twice both times.</summary>
    private static async Task<List<Track>> ReadAsync(string playlistId, IMusicProvider service, CancellationToken ct)
    {
        var detail = await service.UncachedPlaylistAsync(playlistId, ct).ConfigureAwait(true);
        if (detail.Playlist.Extra.GetValueOrDefault("itemsUnavailable") == "true") throw ProviderException.Decoding("the playlist's songs aren't listed");
        var tracks = detail.Tracks.ToList();
        var used = new HashSet<string>();
        for (var next = detail.Continuation; next is not null;)
        {
            if (!used.Add(next)) throw ProviderException.Decoding("the playlist's songs aren't listed to the end");
            var page = await service.UncachedPlaylistTracksAsync(next, ct).ConfigureAwait(true);
            tracks.AddRange(page.Items);
            next = page.Continuation;
        }
        return tracks;
    }

    /// <summary>Deletes the unfinished playlist on its service (one that is gone already is fine) and forgets the job.</summary>
    public async Task DeleteAsync(ConvertJob job, IMusicProvider service, PlaylistWriteAccount account, CancellationToken ct = default)
    {
        if (!job.IsOf(account.AccountId)) throw PlaylistEditException.AccountChanged();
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
        {
            var node = new JsonObject
            {
                ["done"] = j.Done,
                ["id"] = j.Id.ToString().ToUpperInvariant(),
                ["playlist"] = j.PlaylistId,
                ["source"] = j.Source,
                ["target"] = j.Target.RawValue(),
                ["title"] = j.Title,
                ["tracks"] = JsonNode.Parse(OpenMusicJson.Serialize(j.Tracks.ToList(), OpenMusicJsonContext.Default.ListTrack)),
                ["updated"] = MixStore.Iso(j.Updated),
            };
            if (j.AccountId is { } account) node["account"] = account;
            if (j.Sending > 0) node["sending"] = j.Sending;
            array.Add((JsonNode)node);
        }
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
                Math.Clamp(o["done"]!.GetValue<int>(), 0, tracks.Count), MixStore.ParseIso(o["updated"]))
            {
                AccountId = o["account"]?.GetValue<string>(),
                Sending = Math.Max(0, o["sending"]?.GetValue<int>() ?? 0),
            };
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
