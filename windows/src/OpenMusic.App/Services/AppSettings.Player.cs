using System.Text.Json.Serialization;

namespace OpenMusic.App.Services;

/// <summary>The player's own settings (iOS PlaybackSettings).</summary>
public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        /// <summary>Next blends into the next song when it is ready, instead of cutting to it (iOS "playback.softNext").</summary>
        [JsonPropertyName("softNext")] public bool SoftNext { get; set; }
    }
}
