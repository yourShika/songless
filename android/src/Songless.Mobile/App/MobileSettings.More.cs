namespace Songless.Mobile.App;

public sealed partial class MobileSettings
{
    /// <summary>Minutes after the last touch, 0 for off, <see cref="ScreenKeeper.Always"/>.</summary>
    public int KeepScreenOnMinutes { get; set; }
    public bool SoundCloudStandIn { get; set; } = true;
    public bool SoundPicture { get; set; }
}
