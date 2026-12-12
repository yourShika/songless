namespace OpenMusic.Core.Support;

/// <summary>When the hub this PC runs is started again after it couldn't start (its port in use, mostly by a Songless that
/// is just closing): three more times, then only by hand.</summary>
public static class HubHostRetry
{
    private static readonly TimeSpan[] Delays = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(120)];

    /// <summary>How long to wait after the <paramref name="failures"/>th failure in a row (from 1); null: not again.</summary>
    public static TimeSpan? DelayAfter(int failures) => failures >= 1 && failures <= Delays.Length ? Delays[failures - 1] : null;
}
