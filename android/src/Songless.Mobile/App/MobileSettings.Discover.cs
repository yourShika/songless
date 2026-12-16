namespace Songless.Mobile.App;

/// <summary>Settings › Suggestions and what Home shows of the statistics.</summary>
public sealed partial class MobileSettings
{
    public bool ContinueListening { get; set; } = true;
    public bool DailyMix { get; set; } = true;
    public bool Finds { get; set; } = true;
    public bool ReleaseRadar { get; set; } = true;
    public bool ReleaseNotices { get; set; }
    /// <summary>The card with this week's minutes, or the Recap, on top of Home.</summary>
    public bool HomeStats { get; set; } = true;
    /// <summary>Snippets of the songs play behind the Recap's pages.</summary>
    public bool RecapSound { get; set; } = true;
    /// <summary>Lyrics on the Lock Screen (<see cref="LiveLyrics"/>).</summary>
    public bool LiveLyrics { get; set; }
    /// <summary>The Recaps closed on Home, the last few.</summary>
    public List<string> ClosedRecaps { get; set; } = [];
}
