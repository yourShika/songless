namespace Songless.Mobile.App;

public sealed partial class MobileSettings
{
    /// <summary>Minutes after the last touch, 0 for off, <see cref="ScreenKeeper.Always"/>.</summary>
    public int KeepScreenOnMinutes { get; set; }
    /// <summary>YouTube Music songs that can't play come from SoundCloud.</summary>
    public bool SoundCloudStandIn { get; set; } = true;
    /// <summary>SoundCloud songs that can't play come from YouTube Music; null, as before it had a setting of its own: as
    /// <see cref="YouTubeStandIn"/> says.</summary>
    public bool? SoundCloudFallback { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool SoundCloudFallsBack => SoundCloudFallback ?? YouTubeStandIn;
    public bool SoundPicture { get; set; }
    /// <summary>What was taken out of History, so Spotify's recently played doesn't bring it back (AppModel.SpotifyHistory.cs).</summary>
    public OpenMusic.Core.Library.HistoryForgetting HistoryForgetting { get; set; } = new();
}
