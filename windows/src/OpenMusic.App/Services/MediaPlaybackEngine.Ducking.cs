namespace OpenMusic.App.Services;

/// <summary>When Someone Speaks: a gain on top of the listener's volume, Sound Check and the fades. The volume itself
/// (the slider, what's saved, what other devices see) stays as it is.</summary>
public sealed partial class MediaPlaybackEngine
{
    private double _duck = 1;

    public double DuckGain
    {
        get => _duck;
        set
        {
            value = Math.Clamp(value, 0, 1);
            if (_duck == value) return;
            _duck = value;
            ApplyVolume();
        }
    }
}
