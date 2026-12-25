namespace OpenMusic.Core;

/// <summary>What there is to show of a planned transition right now (<see cref="FlowMark.At"/>).</summary>
public enum FlowMoment
{
    /// <summary>Nothing: another song plays, or the transition is behind it.</summary>
    None,
    /// <summary>Planned, but a while away: the mark on the progress bar and the line in the queue.</summary>
    Planned,
    /// <summary>Close: the player counts down to it.</summary>
    Soon,
    /// <summary>Both songs play.</summary>
    Running,
}

/// <summary>Where Flow's transition out of the song that plays lies and which way it goes, for everything that shows it:
/// the progress bar, the player's line, the queue. The engine sets it with each plan (<see cref="Of"/>) and marks it
/// <see cref="Begun"/> once both songs play. The same in Swift (FlowMark.swift).</summary>
public sealed record FlowMark
{
    /// <summary>From here on (s) the player counts down.</summary>
    public const double SoonSeconds = 15;
    /// <summary>Closer than this (s) it is only shown with the next song open.</summary>
    public const double OpenBySeconds = 2.5;

    /// <summary>The song it leaves and the one it goes into: the same one when a song repeats.</summary>
    public required string TrackId { get; init; }
    public required string NextId { get; init; }
    /// <summary>Where it lies in the song it leaves (its own seconds).</summary>
    public double Start { get; init; }
    public double End { get; init; }
    /// <summary>Where it lies in the song it goes into.</summary>
    public double NextStart { get; init; }
    public double NextEnd { get; init; }
    /// <summary>How long both play together, as it is heard (s).</summary>
    public double Length { get; init; }
    public TransitionStyle Style { get; init; }
    /// <summary>What Automatic picked: Classic's way, or Experimental's.</summary>
    public FlowRecipe? Recipe { get; init; }
    public FlowBlend? Blend { get; init; }
    /// <summary>Both songs play: the next one is the current song now.</summary>
    public bool Begun { get; init; }
    /// <summary>The listener made it for these two songs: "Your Transition" in place of the way's name.</summary>
    public bool IsOwn { get; init; }

    /// <param name="rateA">The tempo the song it leaves plays at.</param>
    /// <param name="isOwn">What is planned was made for the two songs.</param>
    public static FlowMark Of(FlowPlan plan, string trackId, string nextId, double rateA = 1, bool isOwn = false)
    {
        var length = Math.Max(0, plan.OutEnd - plan.OutStart) / Math.Max(0.01, rateA);
        return new FlowMark
        {
            TrackId = trackId, NextId = nextId, Start = plan.OutStart, End = plan.OutEnd,
            NextStart = plan.InStart, NextEnd = plan.InStart + length * plan.Rate, Length = length,
            Style = plan.Style, Recipe = plan.Recipe, Blend = plan.Score?.Blend, IsOwn = isOwn,
        };
    }

    /// <summary>Whether a planned transition is shown: only one that will come. With the next song open, always. Before that
    /// not once opening it has failed (it comes back when it did open), not the short fade that is left of a missed one, and
    /// not in the last moments.</summary>
    /// <param name="seconds">Until it begins, as it is heard.</param>
    public static bool Stands(bool isOpen, bool hasFailed, bool isFallback, double seconds) =>
        isOpen || !hasFailed && !isFallback && seconds >= OpenBySeconds;

    /// <summary>The same to look at: the engine plans again several times a second, and its places tremble.</summary>
    public bool LooksLike(FlowMark? other) =>
        other is not null && TrackId == other.TrackId && NextId == other.NextId && Begun == other.Begun && IsOwn == other.IsOwn
        && Style == other.Style && Recipe == other.Recipe && Blend == other.Blend
        && Math.Abs(Start - other.Start) < 0.01 && Math.Abs(End - other.End) < 0.01 && Math.Abs(NextStart - other.NextStart) < 0.01
        // At another tempo the places stay and the time changes.
        && Math.Abs(NextEnd - other.NextEnd) < 0.01 && Math.Abs(Length - other.Length) < 0.05;

    /// <summary>The stretch to mark on <paramref name="currentId"/>'s progress bar: where it goes into the next song, or
    /// (while both play) where it came in.</summary>
    public (double Start, double End)? Range(string? currentId) =>
        Begun ? currentId == NextId && NextEnd > NextStart ? (NextStart, NextEnd) : null
        : currentId == TrackId && End > Start ? (Start, End) : null;

    /// <summary>What to show while <paramref name="currentId"/> is at <paramref name="position"/> (its own seconds) and
    /// plays at <paramref name="rate"/>. Seconds: until it begins, or until it is over. Progress: 0…1 while both play.</summary>
    public (FlowMoment Moment, double Seconds, double Progress) At(string? currentId, double position, double rate = 1)
    {
        if (Range(currentId) is not { } range || !double.IsFinite(position)) return (FlowMoment.None, 0, 0);
        rate = Math.Max(0.01, rate);
        if (Begun)
        {
            // Sought somewhere else meanwhile, or done and not taken away yet.
            if (position >= range.End || position < range.Start - 2) return (FlowMoment.None, 0, 0);
            return (FlowMoment.Running, (range.End - position) / rate, Math.Clamp((position - range.Start) / (range.End - range.Start), 0, 1));
        }
        var until = (range.Start - position) / rate;
        // Just before the engine says it has begun it isn't gone yet.
        if (until < 0) return position < range.End ? (FlowMoment.Soon, 0, 0) : (FlowMoment.None, 0, 0);
        return (until <= SoonSeconds ? FlowMoment.Soon : FlowMoment.Planned, until, 0);
    }
}
