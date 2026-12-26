namespace OpenMusic.Core.Support;

/// <summary>What asking for one address brought.</summary>
/// <param name="Said">For the log: the status or the kind of error, nothing about the song.</param>
public readonly record struct ArtworkAnswer(byte[]? File, ArtworkFailure Failure = ArtworkFailure.Passing, string Said = "")
{
    public static ArtworkAnswer Status(int status) => new(null, ArtworkPlan.FailureOf(status), status.ToString(System.Globalization.CultureInfo.InvariantCulture));
}

/// <summary>
/// The files of covers, one <see cref="ArtworkPlan"/> per address for everything that shows it. The first answer goes to who
/// asked; what comes only after a wait is announced (<see cref="Arrived"/>), so a list without a connection doesn't hang on
/// it. New tries go out a few at a time and only while the cover is still wanted. Any thread.
/// </summary>
/// <param name="ask">Asks for one address; doesn't throw.</param>
public sealed class ArtworkFiles(Func<Uri, Task<ArtworkAnswer>> ask, Action<string>? log = null, Func<TimeSpan, Task>? delay = null, Func<TimeSpan>? clock = null)
{
    /// <summary>New tries under way at once.</summary>
    public const int AtOnce = 3;
    /// <summary>Seconds before a cover that was given up is asked for when a view wants it anew.</summary>
    public const double Rest = 30;
    private const int Remembered = 500;
    /// <summary>Seconds a view has to say that it waits, after it was told that its cover didn't come.</summary>
    private const double Moment = 1;

    private sealed class Entry(ArtworkPlan plan)
    {
        public ArtworkPlan Plan { get; } = plan;
        public Task<byte[]?>? Asking;
        /// <summary>A new try is waiting, or under way.</summary>
        public bool Retries;
        /// <summary>Counts up when what waits is no longer valid.</summary>
        public int Turn;
        /// <summary>The network came back while it was asked for: a failure says little then.</summary>
        public bool Again;
        public TimeSpan Ended;
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<Uri, Entry> _entries = [];
    private readonly HashSet<Uri> _said = [];
    /// <summary>What a server doesn't have, whichever size it was asked instead of.</summary>
    private readonly HashSet<Uri> _missing = [];
    /// <summary>What is being asked for now: two sizes of one cover may turn to the same third one.</summary>
    private readonly Dictionary<Uri, Task<ArtworkAnswer>> _open = [];
    private readonly SemaphoreSlim _slots = new(AtOnce);
    private readonly Func<TimeSpan, Task> _delay = delay ?? Task.Delay;
    private readonly Func<TimeSpan> _clock = clock ?? (() => TimeSpan.FromMilliseconds(Environment.TickCount64));

    /// <summary>A cover that couldn't be had at first is there now. In the context its first request came from.</summary>
    public event Action<Uri, byte[]>? Arrived;

    /// <summary>Whether something on screen still waits for this cover. Unset: always.</summary>
    public Func<Uri, bool>? Wanted { get; set; }

    /// <summary>The cover's file (or the next best size's), or null when it can't be had now.</summary>
    /// <param name="given">The artwork's sizes, where they are known.</param>
    public Task<byte[]?> GetAsync(Uri url, IReadOnlyList<ArtworkImage>? given = null)
    {
        var done = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Entry entry;
        lock (_gate)
        {
            if (_entries.TryGetValue(url, out var known))
            {
                if (known.Asking is { } running) return running;
                if (known.Retries || known.Plan.IsHopeless) return Task.FromResult<byte[]?>(null);
                if (known.Plan.Next is null)
                {
                    if (_clock() - known.Ended < TimeSpan.FromSeconds(Rest)) return Task.FromResult<byte[]?>(null);
                    known.Plan.StartOver();
                }
            }
            else
            {
                if (_entries.Count >= Remembered)
                    foreach (var old in _entries.Where(e => e.Value is { Asking: null, Retries: false }).Select(e => e.Key).ToList()) _entries.Remove(old);
                _entries[url] = known = new Entry(new ArtworkPlan(ArtworkSizes.Order(url, given).Where(a => !_missing.Contains(a))));
                if (known.Plan.IsHopeless) return Task.FromResult<byte[]?>(null);
            }
            entry = known;
            entry.Asking = done.Task;
        }
        _ = First();
        return done.Task;

        async Task First()
        {
            var file = await AskAsync(url, entry);
            while (!IsSettled(url, entry, file))
            {
                await _slots.WaitAsync();
                try { file = await AskAsync(url, entry); }
                finally { _slots.Release(); }
            }
            done.SetResult(file);
        }
    }

    /// <summary>The connection is there again: what is still wanted is asked for at once.</summary>
    public void NetworkIsBack()
    {
        List<Uri> wanted;
        lock (_gate)
        {
            foreach (var entry in _entries.Values) entry.Again = entry.Asking is not null;
            wanted = [.. _entries.Where(e => e.Value.Asking is null && !e.Value.Plan.IsHopeless).Select(e => e.Key)];
        }
        foreach (var url in wanted)
        {
            var isWanted = IsWanted(url);
            Entry? entry;
            int turn;
            lock (_gate)
            {
                if (!_entries.TryGetValue(url, out entry) || entry.Asking is not null) continue;
                turn = ++entry.Turn;
                entry.Plan.StartOver();
                // Who was answered just now may not have said yet that it waits: that is asked once more a moment later.
                entry.Retries = isWanted || _clock() - entry.Ended < TimeSpan.FromSeconds(Moment);
                if (!entry.Retries) continue;
            }
            _ = RetryAsync(url, entry, turn, isWanted ? 0 : Moment);
        }
    }

    private bool IsWanted(Uri url) => Wanted?.Invoke(url) ?? true;

    /// <summary>Asks as the plan says until the cover is there or something has to be waited for.</summary>
    private async Task<byte[]?> AskAsync(Uri url, Entry entry)
    {
        while (true)
        {
            Uri? next;
            lock (_gate)
            {
                while ((next = entry.Plan.Next) is not null && _missing.Contains(next)) entry.Plan.Failed(ArtworkFailure.Missing);
            }
            if (next is null) return null;
            var answer = await OnceAsync(next);
            if (answer.File is { } file) return file;
            bool isNew;
            lock (_gate)
            {
                entry.Plan.Failed(answer.Failure);
                if (answer.Failure == ArtworkFailure.Missing)
                {
                    if (_missing.Count >= Remembered * 4) _missing.Clear();
                    _missing.Add(next);
                }
                if (_said.Count >= Remembered) _said.Clear();
                isNew = _said.Add(next);
            }
            // The host and what it said: an address may name the song.
            if (isNew) log?.Invoke($"cover: {answer.Failure.ToString().ToLowerInvariant()} at {next.Host}{(answer.Said.Length > 0 ? $" ({answer.Said})" : "")}");
            if (entry.Plan.Wait > 0) return null;
        }
    }

    private Task<ArtworkAnswer> OnceAsync(Uri address)
    {
        TaskCompletionSource<ArtworkAnswer> done;
        lock (_gate)
        {
            if (_open.TryGetValue(address, out var running)) return running;
            done = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _open[address] = done.Task;
        }
        _ = Ask();
        return done.Task;

        async Task Ask()
        {
            ArtworkAnswer answer;
            try
            {
                answer = await ask(address);
            }
            catch (Exception e)
            {
                answer = new(null, ArtworkFailure.Passing, e.GetType().Name);
            }
            lock (_gate) _open.Remove(address);
            done.SetResult(answer);
        }
    }

    /// <summary>Ends a request, and plans the next one. False when the network came back during it: then it is to be asked for
    /// again at once, before anybody is answered. Who asked counts as waiting only once it has its answer.</summary>
    private bool IsSettled(Uri url, Entry entry, byte[]? file)
    {
        int turn;
        double wait;
        lock (_gate)
        {
            if (file is null && entry.Again)
            {
                entry.Again = false;
                entry.Plan.StartOver();
                if (entry.Plan.Next is not null) return false;
            }
            entry.Asking = null;
            if (file is not null)
            {
                _entries.Remove(url);
                return true;
            }
            entry.Ended = _clock();
            entry.Retries = entry.Plan.Next is not null;
            if (!entry.Retries) return true;
            (turn, wait) = (++entry.Turn, entry.Plan.Wait);
        }
        _ = RetryAsync(url, entry, turn, wait);
        return true;
    }

    private async Task RetryAsync(Uri url, Entry entry, int turn, double wait)
    {
        if (wait > 0) await _delay(TimeSpan.FromSeconds(wait));
        await _slots.WaitAsync();
        var done = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        byte[]? file;
        try
        {
            var isWanted = IsWanted(url);
            lock (_gate)
            {
                if (entry.Turn != turn) return;
                // Nobody looks any more: the next one who does goes on from here.
                if (!isWanted)
                {
                    entry.Retries = false;
                    return;
                }
                entry.Asking = done.Task;
            }
            do file = await AskAsync(url, entry);
            while (!IsSettled(url, entry, file));
        }
        finally
        {
            _slots.Release();
        }
        done.SetResult(file);
        if (file is not null) Arrived?.Invoke(url, file);
    }
}
