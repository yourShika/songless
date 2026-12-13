namespace Songless.Mobile.App;

/// <summary>What the listener set over the lyrics.</summary>
public sealed partial class MobileSettings
{
    /// <summary>A line at a time, filling word by word.</summary>
    public bool Karaoke { get; set; }
    public bool LyricsTranslate { get; set; }
    /// <summary>Empty: the app's language.</summary>
    public string LyricsTranslateTo { get; set; } = "";
}
