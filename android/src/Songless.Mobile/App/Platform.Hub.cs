namespace Songless.Mobile.App;

public partial class Platform
{
    /// <summary>The phone has a network again, or another one. Any thread.</summary>
    public event Action? NetworkCame;
    protected void TellNetworkCame() => NetworkCame?.Invoke();

    /// <summary>The phone's media volume from 0 to 1; null when it can't be told.</summary>
    public virtual double? MediaVolume => null;
    /// <summary>False when the phone doesn't let an app set it.</summary>
    public virtual bool SetMediaVolume(double volume) => false;

    /// <summary>Opens the phone's own camera app, which reads the hub's QR code and opens its link here.</summary>
    public virtual bool OpenCamera() => false;
}
