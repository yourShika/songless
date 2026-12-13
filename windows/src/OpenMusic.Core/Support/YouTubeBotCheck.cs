namespace OpenMusic.Core;

/// <summary>
/// YouTube answered "Sign in to confirm you're not a bot": it refuses this network for a while, and every further
/// request makes it worse (the iPhone's YouTubeBotCheck). For <see cref="Pause"/> the player is asked for one song at a
/// time, further and further apart (<see cref="ProbeInterval"/>, then twice as long each time, up to
/// <see cref="LongestProbeInterval"/>), and only for a song the listener plays; every other lookup fails at once with
/// <see cref="QuietMessage"/>, and what can wait (Canvas, Flow and Skip Silence measuring, the next song looked up
/// ahead, downloads) runs inside <see cref="Background"/> or checks <see cref="IsPaused"/> and stays quiet. The first
/// answer ends the pause, but the extras (<see cref="YouTubeRequests"/>) rest for <see cref="ExtrasRest"/> after the last
/// refusal. A fresh visitor id is tried at most once per <see cref="Pause"/>. The pause outlives the app
/// (<see cref="Saved"/>): started again, it doesn't begin by asking a network that was refused a minute ago.
/// </summary>
public static class YouTubeBotCheck
{
    public static readonly TimeSpan Pause = TimeSpan.FromMinutes(60);
    /// <summary>From the refusal to the first try; each refused try doubles it.</summary>
    public static readonly TimeSpan ProbeInterval = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan LongestProbeInterval = TimeSpan.FromMinutes(30);
    /// <summary>How long Canvas and the beats in lists leave YouTube alone after it refused this network, also when songs
    /// play again: starting everything at once is how the next refusal comes.</summary>
    public static readonly TimeSpan ExtrasRest = TimeSpan.FromHours(2);
    /// <summary>Marks a failure Songless made up without asking YouTube.</summary>
    public const string QuietMarker = "not asked again";
    public const string QuietMessage = "YouTube: Sign in to confirm you’re not a bot (not asked again for a few minutes)";

    static readonly Lock Gate = new();
    static DateTimeOffset? _until;
    static DateTimeOffset? _lastAsked;
    static DateTimeOffset? _extrasUntil;
    static int _tries;
    static DateTimeOffset? _lastVisitorRefresh;
    static readonly AsyncLocal<bool> InBackgroundFlow = new();

    /// <summary>The clock; tests replace it.</summary>
    public static Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>The pause as it is kept across launches. <paramref name="Tries"/>: refused tries in it.</summary>
    public sealed record Saved(DateTimeOffset? Until, DateTimeOffset? LastAsked, int Tries, DateTimeOffset? ExtrasUntil);

    public static Saved State { get { lock (Gate) return new(_until, _lastAsked, _tries, _extrasUntil); } }

    /// <summary>The state changed (on the thread that asked YouTube, outside the lock): time to save it.</summary>
    public static Action? Changed { get; set; }

    /// <summary>Takes up the pause the app was closed in. Times further ahead than a pause can be (the clock was set back)
    /// don't count.</summary>
    public static void Restore(Saved saved)
    {
        lock (Gate)
        {
            var now = Now();
            if (saved.Until is { } until && until > now && until <= now + Pause)
            {
                _until = until;
                _lastAsked = saved.LastAsked;
                _tries = Math.Clamp(saved.Tries, 0, 10);
            }
            if (saved.ExtrasUntil is { } extras && extras > now && extras <= now + ExtrasRest) _extrasUntil = extras;
        }
    }

    /// <summary>Whether Canvas and the beats in lists leave YouTube alone: it refused this network lately.</summary>
    public static bool ExtrasAreResting { get { lock (Gate) return _extrasUntil is { } until && Now() < until; } }

    /// <summary>YouTube asked and a fresh visitor id cleared it: no pause, but a warning, so the extras rest.</summary>
    public static void NoteWarning()
    {
        lock (Gate) _extrasUntil = Now() + ExtrasRest;
        Changed?.Invoke();
    }

    /// <summary>Logs the pause starting and ending.</summary>
    public static Action<string>? Log { get; set; }

    public static bool IsBotCheck(string? message) => message?.Contains("not a bot", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Whether a failure is YouTube's bot check (or Songless's quiet one while the pause runs): not the song's
    /// fault, so background work rests it only until the pause is over (<see cref="IsPaused"/>), not as long as a song
    /// that failed. Any other failure, also one while the pause runs, is the song's.</summary>
    public static bool IsPauseFailure(Exception e) =>
        e is ProviderException { Kind: ProviderErrorKind.Unplayable } p && IsBotCheck(p.Detail);

    /// <summary>Starts (or extends) the pause when <paramref name="message"/> is the bot check; returns whether it
    /// was. Songless's own quiet failures count as the bot check but don't extend the pause: nothing was asked.</summary>
    public static bool Note(string? message)
    {
        if (!IsBotCheck(message)) return false;
        if (message!.Contains(QuietMarker, StringComparison.Ordinal)) return true;
        bool started;
        lock (Gate)
        {
            var now = Now();
            started = _until is not { } until || until <= now;
            _until = now + Pause;
            _extrasUntil = now + ExtrasRest;
            if (started)
            {
                _tries = 0;
                // The refused request itself: the first try comes a while after it.
                _lastAsked = now;
            }
        }
        if (started) Log?.Invoke($"youtube: bot check after {YouTubeRequests.Summary()}. Songs try again in {ProbeInterval.TotalMinutes:0} min, then less and less often; Canvas and beats in lists rest {ExtrasRest.TotalHours:0} h");
        Changed?.Invoke();
        return true;
    }

    public static bool IsPaused { get { lock (Gate) return _until is { } until && Now() < until; } }

    public static DateTimeOffset? PausedUntil { get { lock (Gate) return _until is { } until && until > Now() ? until : null; } }

    /// <summary>Whether a lookup may ask YouTube's player now: always outside the pause, further and further apart in it
    /// (<see cref="ProbeInterval"/>, 6, 12, 24, 30 min), and then only for a song the listener plays
    /// (<paramref name="userInitiated"/>): work in the background never takes the one try.</summary>
    public static bool MayAskPlayer(bool userInitiated = true)
    {
        lock (Gate)
        {
            if (_until is not { } until || Now() >= until) return true;
            if (!userInitiated) return false;
            if (_lastAsked is { } last && Now() - last < Wait(_tries)) return false;
            _lastAsked = Now();
            _tries++;
        }
        Changed?.Invoke();
        return true;
    }

    static TimeSpan Wait(int tries)
    {
        var wait = ProbeInterval * Math.Pow(2, Math.Min(tries, 10));
        return wait < LongestProbeInterval ? wait : LongestProbeInterval;
    }

    /// <summary>Whether a bot check may be answered with a fresh visitor id (another round of requests) now: once per
    /// <see cref="Pause"/>. A visitor id flagged again soon after means the network is, and asking more makes it worse.
    /// </summary>
    public static bool MayRefreshVisitor()
    {
        lock (Gate)
        {
            if (_lastVisitorRefresh is { } last && Now() - last < Pause) return false;
            _lastVisitorRefresh = Now();
            return true;
        }
    }

    /// <summary>Whether the code running now is background work (<see cref="Background"/>): the next song looked up
    /// ahead, Flow and Skip Silence measuring, downloads. It never takes the pause's one try.</summary>
    public static bool InBackground => InBackgroundFlow.Value;

    /// <summary>Marks what runs inside the returned scope (and what it awaits) as background work.</summary>
    public static IDisposable Background() => new BackgroundScope();

    sealed class BackgroundScope : IDisposable
    {
        readonly bool _was = InBackgroundFlow.Value;
        bool _done;

        public BackgroundScope() => InBackgroundFlow.Value = true;

        public void Dispose()
        {
            if (_done) return;
            _done = true;
            InBackgroundFlow.Value = _was;
        }
    }

    /// <summary>YouTube's player answered: the pause (if any) is over. The extras go on resting.</summary>
    public static void NoteAnswered()
    {
        bool was;
        lock (Gate)
        {
            was = _until is { } until && until > Now();
            _until = null;
            _lastAsked = null;
            _tries = 0;
        }
        if (!was) return;
        Log?.Invoke("youtube: YouTube answers again, the bot-check pause is over");
        Changed?.Invoke();
    }

    /// <summary>Tests: no pause.</summary>
    public static void Reset()
    {
        lock (Gate) { _until = null; _lastAsked = null; _lastVisitorRefresh = null; _extrasUntil = null; _tries = 0; }
    }
}
