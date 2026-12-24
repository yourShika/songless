namespace OpenMusic.Core;

/// <summary>
/// Long sets and mixes pick up where they were left: a song of at least <see cref="LongSetSeconds"/>, left in the middle
/// for something else, starts at that spot when it's played again. Played to the end, or started over by hand (Previous on
/// it), it starts from the beginning again. A place the listener chose in it for a transition goes before its spot
/// (<see cref="EntersAtPlace"/>). The spots travel in the saved queue (<see cref="PlayerSnapshot.LongSpots"/>).
/// LongSets.swift is the same on the iPhone.
/// </summary>
public sealed partial class PlayerController
{
    public const double LongSetSeconds = 20 * 60;
    /// <summary>Less than this from the start or the end isn't worth a spot.</summary>
    private const double LongSpotMargin = 60;
    private const int LongSpotsKept = 50;

    /// <summary>By song (<see cref="LongSpotKey"/>), oldest first.</summary>
    private readonly OrderedDictionary<string, double> _longSpots = [];
    /// <summary>The long song playing now: where it is and how long it is, from the engine's last tick.</summary>
    private (string Key, double At, double Length)? _longNow;

    public IReadOnlyDictionary<string, double> LongSpots => _longSpots;

    private static string LongSpotKey(Track track) => $"{track.Provider.RawValue()}:{track.Extra.GetValueOrDefault("substituteFor") ?? track.Id}";

    /// <summary>A tick of the song playing now (and a restored queue's position).</summary>
    private void FollowLongSet(double at)
    {
        _longNow = CurrentEntry is { } entry && (_duration ?? entry.Track.Duration) is >= LongSetSeconds and var length
            ? (LongSpotKey(entry.Track), at, length)
            : null;
    }

    /// <summary>Another song starts: the long one before keeps its spot, and a long one coming back starts at its own.</summary>
    private double LongSetStart(Track next, double startAt)
    {
        var key = LongSpotKey(next);
        if (_longNow is { } was)
        {
            _longNow = null;
            // The same set again from its start (Previous, Repeat One): the listener wants the beginning.
            if (was.Key == key && startAt <= 0) ForgetLongSpot(key);
            else if (was.At >= LongSpotMargin && was.At < was.Length - LongSpotMargin) KeepLongSpot(was.Key, was.At);
            else ForgetLongSpot(was.Key);
            if (was.Key == key) return startAt;
        }
        // A transition went into it already, at the place chosen for it: it plays on from there.
        if (startAt <= 0 && _activeEngine?.HandedOffTrackId == next.Id) return startAt;
        return startAt <= 0 && _longSpots.TryGetValue(key, out var spot) ? spot : startAt;
    }

    /// <summary>The song starts at a spot of its own when it comes next (not the long one playing now, which starts over):
    /// the engine doesn't prepare it, as a crossfade or Flow would go into its beginning (audit 2026-12-20, BUG-20).</summary>
    private bool StartsWhereLeft(Track next)
    {
        var key = LongSpotKey(next);
        return _longNow?.Key != key && _longSpots.ContainsKey(key) && !(Current is { } current && EntersAtPlace?.Invoke(current, next) == true);
    }

    /// <summary>The app says whether a transition from the one song goes into the other at a place the listener chose.</summary>
    public Func<Track, Track, bool>? EntersAtPlace { get; set; }

    /// <summary>What was handed to the engine as the next song left out one that starts where it was left.</summary>
    private bool _leftForSpot;

    /// <summary>A transition was changed: the next song may be one to go into now, or not any more.</summary>
    public void TransitionsChanged()
    {
        if (_longSpots.Count == 0 || _repeatMode == RepeatMode.One || StopsAfterThisSong) return;
        if (NextIndex(_repeatMode == RepeatMode.All) is { } n && n != _currentIndex && StartsWhereLeft(_queue[n].Track) != _leftForSpot) UpdatePrepareNext();
    }

    /// <summary>Played to its end: the next time from the beginning.</summary>
    private void LongSetFinished()
    {
        if (_longNow is not { } was) return;
        _longNow = null;
        ForgetLongSpot(was.Key);
    }

    private void KeepLongSpot(string key, double at)
    {
        _longSpots.Remove(key);
        _longSpots[key] = Math.Round(at, 1);
        while (_longSpots.Count > LongSpotsKept) _longSpots.RemoveAt(0);
    }

    private void ForgetLongSpot(string key) => _longSpots.Remove(key);

    /// <summary>The song is to start from its beginning (Continue Listening): a long set forgets where it was left.</summary>
    public void ForgetWhereLeft(Track track) => ForgetLongSpot(LongSpotKey(track));

    private void RestoreLongSpots(IReadOnlyDictionary<string, double>? spots)
    {
        _longSpots.Clear();
        foreach (var (key, at) in spots ?? new Dictionary<string, double>())
            if (at > 0 && double.IsFinite(at)) KeepLongSpot(key, at);
    }
}
