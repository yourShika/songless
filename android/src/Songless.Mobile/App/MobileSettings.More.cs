namespace Songless.Mobile.App;

public sealed partial class MobileSettings
{
    /// <summary>Minutes after the last touch, 0 for off, <see cref="ScreenKeeper.Always"/>.</summary>
    public int KeepScreenOnMinutes { get; set; }
    public bool SoundCloudStandIn { get; set; } = true;
    public bool SoundPicture { get; set; }
    /// <summary>What was taken out of History, so Spotify's recently played doesn't bring it back (AppModel.SpotifyHistory.cs).</summary>
    public OpenMusic.Core.Library.HistoryForgetting HistoryForgetting { get; set; } = new();
}
