namespace OpenMusic.Core;

/// <summary>
/// YouTube answered "Sign in to confirm you're not a bot": it refuses this network for a while, and every further
/// request makes it worse (the iPhone's YouTubeBotCheck). For <see cref="Pause"/> the player is asked for one song at
/// most every <see cref="ProbeInterval"/>; every other lookup fails at once with <see cref="QuietMessage"/>, and what
/// can wait (Canvas, Flow and Skip Silence measuring, downloads) checks <see cref="IsPaused"/> and stays quiet. The
/// first answer ends the pause.
/// </summary>
public static class YouTubeBotCheck
{
    public static readonly TimeSpan Pause = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan ProbeInterval = TimeSpan.FromMinutes(3);
    /// <summary>Marks a failure Songless made up without asking YouTube.</summary>
    public const string QuietMarker = "not asked again";
    public const string QuietMessage = "YouTube: Sign in to confirm you’re not a bot (not asked again for a few minutes)";

    static readonly Lock Gate = new();
    static DateTimeOffset? _until;
    static DateTimeOffset? _lastProbe;

    /// <summary>The clock; tests replace it.</summary>
    public static Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>Logs the pause starting and ending.</summary>
    public static Action<string>? Log { get; set; }

    public static bool IsBotCheck(string? message) => message?.Contains("not a bot", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Starts (or extends) the pause when <paramref name="message"/> is the bot check; returns whether it
    /// was. Songless's own quiet failures count as the bot check but don't extend the pause: nothing was asked.</summary>
    public static bool Note(string? message)
    {
        if (!IsBotCheck(message)) return false;
        if (message!.Contains(QuietMarker, StringComparison.Ordinal)) return true;
        bool started;
        lock (Gate)
        {
            started = _until is not { } until || until <= Now();
            _until = Now() + Pause;
        }
        if (started) Log?.Invoke($"youtube: bot check, YouTube is asked for one song every {ProbeInterval.TotalMinutes:0} min for {Pause.TotalMinutes:0} min");
        return true;
    }

    public static bool IsPaused { get { lock (Gate) return _until is { } until && Now() < until; } }

    public static DateTimeOffset? PausedUntil { get { lock (Gate) return _until is { } until && until > Now() ? until : null; } }

    /// <summary>Whether a lookup may ask YouTube's player now: always outside the pause, once per
    /// <see cref="ProbeInterval"/> in it.</summary>
    public static bool MayAskPlayer()
    {
        lock (Gate)
        {
            if (_until is not { } until || Now() >= until) return true;
            if (_lastProbe is { } last && Now() - last < ProbeInterval) return false;
            _lastProbe = Now();
            return true;
        }
    }

    /// <summary>YouTube's player answered: the pause (if any) is over.</summary>
    public static void NoteAnswered()
    {
        bool was;
        lock (Gate)
        {
            was = _until is { } until && until > Now();
            _until = null;
            _lastProbe = null;
        }
        if (was) Log?.Invoke("youtube: YouTube answers again, the bot-check pause is over");
    }

    /// <summary>Tests: no pause.</summary>
    public static void Reset()
    {
        lock (Gate) { _until = null; _lastProbe = null; }
    }
}
