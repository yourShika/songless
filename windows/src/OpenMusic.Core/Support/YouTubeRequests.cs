namespace OpenMusic.Core;

/// <summary>What Songless asks YouTube for that no song needs to play.</summary>
public enum YouTubeExtra
{
    /// <summary>Searches and video lookups for a song's Canvas.</summary>
    Canvas,
    /// <summary>The beats of songs that are only on screen in a list.</summary>
    ListBeats,
    /// <summary>Searches for what the listener's own files are (<see cref="Library.OwnMatching"/>).</summary>
    OwnSongs,
}

/// <summary>
/// Counts the requests to YouTube and keeps the extras small (the iPhone's YouTubeRequests). YouTube answers a network
/// that asks a lot with "Sign in to confirm you're not a bot" (<see cref="YouTubeBotCheck"/>), and then songs don't play:
/// a Canvas or the tempo in a list is never worth that. Each extra has a budget, and none may ask while much is asked
/// anyway or YouTube refused lately. What a song needs to play is never held back here.
/// </summary>
public static class YouTubeRequests
{
    static readonly TimeSpan Short = TimeSpan.FromMinutes(10);
    static readonly TimeSpan Long = TimeSpan.FromHours(1);
    /// <summary>Extras per ten minutes and per hour, each kind on its own; Canvas and the own songs have one budget
    /// together.</summary>
    public const int ExtrasShort = 12;
    public const int ExtrasLong = 40;
    /// <summary>What the own songs take of theirs at most, so that a Canvas stays possible.</summary>
    public const int OwnSongsShort = 8;
    public const int OwnSongsLong = 25;
    /// <summary>So many requests of any kind in ten minutes leave no room for extras.</summary>
    public const int BusyShort = 60;

    static readonly Lock Gate = new();
    static readonly List<(DateTimeOffset At, string What)> Sent = [];
    static readonly List<(DateTimeOffset At, YouTubeExtra Kind)> Extras = [];
    static DateTimeOffset? _logged;

    static DateTimeOffset Now => YouTubeBotCheck.Now();

    /// <summary>A request goes out; <paramref name="what"/> is its endpoint (player, search, browse, next …). Every ten
    /// minutes with requests the log gets their number.</summary>
    public static void Note(string what)
    {
        string? line = null;
        lock (Gate)
        {
            var now = Now;
            Sent.RemoveAll(r => now - r.At >= Long || r.At > now);
            if (_logged is null || _logged > now) _logged = now;
            else if (now - _logged >= Short)
            {
                if (Sent.Count > 0) line = $"youtube: {Text(now)}";
                _logged = now;
            }
            Sent.Add((now, what));
        }
        if (line is not null) YouTubeBotCheck.Log?.Invoke(line);
    }

    /// <summary>Whether an extra may ask YouTube once now; takes it from the budget.</summary>
    public static bool TryExtra(YouTubeExtra kind)
    {
        if (YouTubeBotCheck.IsPaused || YouTubeBotCheck.ExtrasAreResting) return false;
        lock (Gate)
        {
            var now = Now;
            Sent.RemoveAll(r => now - r.At >= Long || r.At > now);
            Extras.RemoveAll(e => now - e.At >= Long || e.At > now);
            if (Sent.Count(r => now - r.At < Short) >= BusyShort) return false;
            bool HasRoom(Func<YouTubeExtra, bool> counts, int most, int mostLong) =>
                Extras.Count(e => counts(e.Kind)) < mostLong && Extras.Count(e => counts(e.Kind) && now - e.At < Short) < most;
            if (!HasRoom(k => (k == YouTubeExtra.ListBeats) == (kind == YouTubeExtra.ListBeats), ExtrasShort, ExtrasLong)
                || kind == YouTubeExtra.OwnSongs && !HasRoom(k => k == YouTubeExtra.OwnSongs, OwnSongsShort, OwnSongsLong)) return false;
            Extras.Add((now, kind));
            return true;
        }
    }

    /// <summary>Between two downloads that ask YouTube for their song: an album a little slower is still an album, and a
    /// long row of requests as fast as they go is what brings the bot check.</summary>
    public static readonly TimeSpan DownloadGap = TimeSpan.FromSeconds(6);
    static DateTimeOffset _nextDownload;

    /// <summary>How long this download has to wait for its turn; the turn is taken.</summary>
    public static TimeSpan TakeDownloadTurn()
    {
        lock (Gate)
        {
            var now = Now;
            // A clock set back never makes a download wait long.
            if (_nextDownload > now + DownloadGap * 4) _nextDownload = now;
            var turn = _nextDownload > now ? _nextDownload : now;
            _nextDownload = turn + DownloadGap;
            return turn - now;
        }
    }

    /// <summary>"34 requests in 10 min (player 12, search 8 …), 120 in an hour".</summary>
    public static string Summary()
    {
        lock (Gate) return Text(Now);
    }

    static string Text(DateTimeOffset now)
    {
        var recent = Sent.Where(r => now - r.At < Short).ToList();
        var kinds = string.Join(", ", recent.GroupBy(r => r.What).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}"));
        return $"{recent.Count} requests in 10 min{(kinds.Length == 0 ? "" : $" ({kinds})")}, {Sent.Count(r => now - r.At < Long)} in an hour";
    }

    /// <summary>Tests: nothing asked yet.</summary>
    public static void Reset()
    {
        lock (Gate) { Sent.Clear(); Extras.Clear(); _logged = null; _nextDownload = default; }
    }
}
