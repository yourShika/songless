using System.Text;
using System.Text.Json;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

/// <summary>
/// The listening histories imported from other services (<c>play-imports.json</c>), beside the play log: Stats and Recap
/// count both (<see cref="JoinedAsync"/>), each import can be taken out again, and nothing of them goes to the hub. Read
/// from disk only when something asks for them, off the caller's thread. Use from one thread (the UI's); a null path
/// keeps everything in memory. iOS: PlayImports.
/// </summary>
public sealed class PlayImports
{
    private readonly string? _path;
    private readonly PlayLog _log;
    private readonly JsonFileStore<List<ImportedHistory>>? _file;
    private Task<List<ImportedHistory>>? _loading;
    private Task _writing = Task.CompletedTask;
    private Task<ImportedHistory.Joined>? _joined;

    public PlayImports(string? path, PlayLog log)
    {
        _path = path;
        _log = log;
        IsEmpty = path is null || (!File.Exists(path) && !File.Exists(JsonFileStore<List<ImportedHistory>>.BackupPathOf(path)));
        if (path is not null) _file = JsonFileStore<List<ImportedHistory>>.Lenient(path, bytes => ImportedHistories.Decode(bytes));
        _log.Changed += () => _joined = null;
    }

    /// <summary>Nothing was imported: Stats shows the play log as it is.</summary>
    public bool IsEmpty { get; private set; }

    /// <summary>Raised when the file couldn't be read in full, on any thread. It is only read when something asks for it.</summary>
    public event Action<JsonFileProblem>? ProblemFound;

    /// <summary>Raised after an import came or went.</summary>
    public event Action? Changed;

    /// <summary>A save failed.</summary>
    public event Action<string>? SaveError;

    /// <summary>The imports as they are now, oldest import first.</summary>
    public async Task<IReadOnlyList<ImportedHistory>> AllAsync() => [.. (await LoadAsync()).OrderBy(h => h.Added)];

    private Task<List<ImportedHistory>> LoadAsync() => _loading ??= _file is null || IsEmpty ? Task.FromResult(new List<ImportedHistory>()) : Task.Run(() => Load(_file));

    private List<ImportedHistory> Load(JsonFileStore<List<ImportedHistory>> file)
    {
        var all = file.Load() ?? [];
        if (file.Problem is not { } problem) return all;
        try
        {
            // What was read is written back, so the next start doesn't tell again.
            if (problem.PartlyRead) file.Save(ImportedHistories.Encode(all));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SaveError?.Invoke(e.Message);
        }
        ProblemFound?.Invoke(problem);
        return all;
    }

    /// <summary>The play log and every import as one log, with what each import adds. Worked out off the caller's thread and
    /// kept until a play or an import comes or goes.</summary>
    public async Task<ImportedHistory.Joined> JoinedAsync()
    {
        var imports = (await LoadAsync()).ToList();
        // The file was damaged: there is nothing after all.
        if (imports.Count == 0) IsEmpty = true;
        if (_joined is { } known) return await known;
        var log = _log.Plays.ToList();
        var removals = _log.Removals.Copy();
        return await (_joined = Task.Run(() => ImportedHistory.Join(log, imports, removals)));
    }

    /// <summary>The plays of <see cref="JoinedAsync"/> when they are worked out already.</summary>
    public IReadOnlyList<PlayLog.Play>? Counted => _joined is { IsCompletedSuccessfully: true, Result: var joined } ? joined.Plays : null;

    /// <summary>What an import would add to what is here, without adding it.</summary>
    public async Task<int> CountNewAsync(ImportedHistory history)
    {
        var imports = (await LoadAsync()).ToList();
        var log = _log.Plays.ToList();
        var removals = _log.Removals.Copy();
        // Last, so what is here counts first.
        return await Task.Run(() => ImportedHistory.Join(log, [.. imports, history with { Added = Math.Max(history.Added, imports.Select(i => i.Added).DefaultIfEmpty().Max() + 1) }], removals).Added[history.Id]);
    }

    public Task AddAsync(ImportedHistory history) => PutBackAsync([history]);

    /// <summary>Adds imports (also ones taken out before: Undo). One from before the statistics were cleared counts again.</summary>
    public async Task PutBackAsync(IReadOnlyList<ImportedHistory> histories)
    {
        var all = await LoadAsync();
        var known = all.Select(h => h.Id).ToHashSet();
        var cleared = _log.Removals.Cleared ?? long.MinValue;
        var fresh = histories.Where(h => !known.Contains(h.Id)).Select(h => h.Added > cleared ? h : h with { Added = cleared + 1 }).ToList();
        if (fresh.Count == 0) return;
        all.AddRange(fresh);
        await SaveAsync(all);
    }

    public async Task RemoveAsync(Guid id)
    {
        var all = await LoadAsync();
        if (all.RemoveAll(h => h.Id == id) > 0) await SaveAsync(all);
    }

    /// <summary>Clear History and Statistics: the imports go too.</summary>
    public async Task ClearAsync()
    {
        var all = await LoadAsync();
        if (all.Count == 0) return;
        all.Clear();
        await SaveAsync(all);
    }

    // MARK: Backup

    /// <summary>The imports as a backup carries them: the file's JSON as a text, null when there are none.</summary>
    public string? BackupText()
    {
        if (IsEmpty) return null;
        if (_loading is { IsCompletedSuccessfully: true, Result: var all }) return all.Count == 0 ? null : Encoding.UTF8.GetString(ImportedHistories.Encode(all));
        try
        {
            return _path is null ? null : File.ReadAllText(_path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Joins a backup's imports; the ones that are here stay. Returns how many came.</summary>
    public async Task<int> RestoreAsync(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        List<ImportedHistory> imports;
        try
        {
            imports = await Task.Run(() => ImportedHistories.Decode(Encoding.UTF8.GetBytes(text)).Imports);
        }
        catch (JsonException)
        {
            return 0;
        }
        var before = (await LoadAsync()).Count;
        await PutBackAsync(imports);
        return (await LoadAsync()).Count - before;
    }

    /// <summary>Writes the list and tells. Waits until it is on disk, one write after the other.</summary>
    private async Task SaveAsync(List<ImportedHistory> all)
    {
        IsEmpty = all.Count == 0;
        _joined = null;
        Changed?.Invoke();
        if (_file is null) return;
        var snapshot = all.ToList();
        var before = _writing;
        await (_writing = Task.Run(async () =>
        {
            await before;
            try
            {
                if (snapshot.Count > 0)
                {
                    // Also as the .bak: what was taken out doesn't come back from there.
                    _file.Save(ImportedHistories.Encode(snapshot), alsoAsBackup: true);
                    return;
                }
                File.Delete(_file.FilePath);
                File.Delete(_file.BackupPath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                SaveError?.Invoke(e.Message);
            }
        }));
    }
}
