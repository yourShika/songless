using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.App;

// The sound and the way from song to song, named as in the iPhone's and the Windows app's settings.
public sealed partial class MobileSettings
{
    /// <summary>The crossfade's length before it was turned off.</summary>
    public double CrossfadeLast { get; set; }
    public string CrossfadeCurve { get; set; } = "smooth";
    public bool GaplessAlbums { get; set; } = true;
    public bool FadeOnPause { get; set; }
    public bool SkipSilence { get; set; }
    public bool SoftNext { get; set; }
    public FlowSettings Flow { get; set; } = new();
    public bool FlowMarker { get; set; } = true;
    public EqualizerSettings Equalizer { get; set; } = new();
    /// <summary>Karaoke's Reduce Vocals, 0…1.</summary>
    public double ReduceVocals { get; set; }
}
