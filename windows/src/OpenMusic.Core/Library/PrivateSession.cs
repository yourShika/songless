using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenMusic.Core.Library;

// Port of iOS/OpenMusic/App/PrivateSession.swift. The iPhone keeps it in UserDefaults; here it is a small JSON file
// (private-session.json): { "until": unix seconds or null, "windows": [[start, end], ...] } with "until off" written as
// Foundation's distantFuture (year 4001), as the iPhone stores it.

/// <summary>
/// Private Session: for a while nothing goes to History, Stats or the Recap, and Discord shows no status. Earlier
/// private times (start, end) are kept for over a year, so a later import of another service's played list (Spotify's
/// recently played, a listening history handed out weeks later) can leave them out too (<see cref="Covers"/>). A null path keeps everything in memory (demo runs, tests).
/// Single-threaded: use from the UI thread. Nothing runs on a timer here: the app calls <see cref="Refresh"/> when
/// <see cref="Until"/> has passed.
/// </summary>
public sealed class PrivateSession
{
    public enum Length { Hour, ThreeHours, UntilTomorrow, UntilOff }

    /// <summary>Foundation's <c>Date.distantFuture</c>: "until I turn it off".</summary>
    public static readonly DateTimeOffset Forever = new(4001, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>How long earlier private times are kept.</summary>
    public static readonly TimeSpan KeepWindows = TimeSpan.FromDays(400);

    private readonly string? _path;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeZoneInfo _zone;
    private readonly List<(DateTimeOffset Start, DateTimeOffset End)> _windows = [];

    /// <param name="path">private-session.json, or null for memory only.</param>
    /// <param name="clock">Now (tests).</param>
    /// <param name="zone">For "until tomorrow 6:00" (tests); the PC's own by default.</param>
    public PrivateSession(string? path, Func<DateTimeOffset>? clock = null, TimeZoneInfo? zone = null)
    {
        _path = path;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _zone = zone ?? TimeZoneInfo.Local;
        if (path is null || !File.Exists(path)) return;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject root) return;
            if (root["until"] is JsonValue u && u.TryGetValue<double>(out var until) && FromSeconds(until) is var end && end > _clock()) Until = end;
            if (root["windows"] is JsonArray windows)
                foreach (var w in windows.OfType<JsonArray>())
                    if (w.Count == 2 && w[0] is JsonValue a && a.TryGetValue<double>(out var s) && w[1] is JsonValue b && b.TryGetValue<double>(out var e))
                        _windows.Add((FromSeconds(s), FromSeconds(e)));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Starts off; earlier private times are only needed for imports.
        }
    }

    /// <summary>Until when it runs (<see cref="Forever"/>: until turned off). Null: off.</summary>
    public DateTimeOffset? Until { get; private set; }

    public bool IsOn => Until is { } until && until > _clock();

    /// <summary>On until turned off (no end time to show).</summary>
    public bool IsUntilOff => IsOn && Until >= Forever;

    /// <summary>Earlier and current private times, oldest first.</summary>
    public IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)> Windows => _windows;

    /// <summary>Raised after it was turned on, off, or ran out.</summary>
    public event Action? Changed;

    /// <summary>When a session of <paramref name="length"/> started now would end: in 1 or 3 hours, at 6:00 tomorrow
    /// morning (today, before 6:00), or never.</summary>
    public DateTimeOffset End(Length length)
    {
        var now = _clock();
        switch (length)
        {
            case Length.Hour: return now.AddHours(1);
            case Length.ThreeHours: return now.AddHours(3);
            case Length.UntilTomorrow:
                var local = TimeZoneInfo.ConvertTime(now, _zone);
                var morning = Local(local.Date.AddHours(6));
                return morning > now ? morning : Local(local.Date.AddDays(1).AddHours(6));
            default: return Forever;
        }
    }

    public void Start(Length length) => StartUntil(End(length));

    /// <summary>On until <paramref name="end"/> (a songless:// link's "for two hours").</summary>
    public void StartUntil(DateTimeOffset end)
    {
        if (IsOn && _windows.Count > 0) _windows[^1] = (_windows[^1].Start, end);
        else _windows.Add((_clock(), end));
        Until = end;
        Save();
    }

    public void Stop()
    {
        if (Until is null) return;
        if (IsOn && _windows.Count > 0) _windows[^1] = (_windows[^1].Start, _clock());
        Until = null;
        Save();
    }

    /// <summary>Turns it off when its time has passed (the app calls this when <see cref="Until"/> comes). Returns
    /// whether it ended.</summary>
    public bool Refresh()
    {
        if (Until is not { } until || until > _clock()) return false;
        Until = null;
        Save();
        return true;
    }

    /// <summary>Whether a play at <paramref name="date"/> was during a private time.</summary>
    public bool Covers(DateTimeOffset date) => _windows.Any(w => date >= w.Start && date <= w.End);

    private void Save()
    {
        var longAgo = _clock() - KeepWindows;
        _windows.RemoveAll(w => w.End < longAgo);
        Changed?.Invoke();
        if (_path is null) return;
        try
        {
            var windows = new JsonArray();
            foreach (var (start, end) in _windows) windows.Add((JsonNode)new JsonArray(Seconds(start), Seconds(end)));
            var root = new JsonObject { ["until"] = Until is { } until ? Seconds(until) : null, ["windows"] = windows };
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, root.ToJsonString());
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Kept in memory for this run.
        }
    }

    private DateTimeOffset Local(DateTime local)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (_zone.IsInvalidTime(local)) local = local.AddHours(1);
        return new DateTimeOffset(local, _zone.GetUtcOffset(local));
    }

    private static double Seconds(DateTimeOffset date) => date.ToUnixTimeMilliseconds() / 1000.0;

    private static DateTimeOffset FromSeconds(double seconds) =>
        seconds >= Forever.ToUnixTimeSeconds() ? Forever : DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(seconds * 1000));
}
