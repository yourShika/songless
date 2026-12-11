using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>Saved files that couldn't be read at launch (settings, playlists, the play log, the queue, the downloads index):
/// each store sets a damaged file aside and starts from its last good version (<see cref="JsonFileStore{T}"/>); the
/// window says so once (ShellPage.Files.cs). iOS: AppModel.fileProblems.</summary>
public sealed partial class AppServices
{
    private readonly Lock _fileProblemsLock = new();
    private readonly List<FileProblem> _fileProblems = [];

    /// <summary>A file's problem and what is in it, for the notice.</summary>
    /// <param name="Label">What the file holds, in English (translated when shown): "Playlists", "Settings"…</param>
    public sealed record FileProblem(string Label, JsonFileProblem Problem);

    /// <summary>Every problem reported this run, oldest first.</summary>
    public IReadOnlyList<FileProblem> FileProblems
    {
        get
        {
            lock (_fileProblemsLock) return [.. _fileProblems];
        }
    }

    /// <summary>A problem was reported (raised on the UI thread).</summary>
    public event Action? FileProblemsChanged;

    /// <summary>Logs a store's load problem and queues it for the notice. Any thread; null does nothing.</summary>
    public void ReportFileProblem(string label, JsonFileProblem? problem)
    {
        if (problem is null) return;
        var copy = problem.BrokenCopy is { } path ? Path.GetFileName(path) : problem.WasMissing ? "nothing, it was missing" : "nothing, left as it is";
        Log.Error($"{problem.FileName} couldn't be read in full ({problem.Error}); set aside: {copy}; from the .bak: {problem.FromBackup}");
        lock (_fileProblemsLock)
        {
            if (_fileProblems.Any(p => p.Problem.FileName == problem.FileName)) return;
            _fileProblems.Add(new FileProblem(label, problem));
        }
        Dispatcher.TryEnqueue(() => FileProblemsChanged?.Invoke());
    }
}
