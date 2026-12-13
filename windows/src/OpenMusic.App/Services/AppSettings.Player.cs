using System.Text.Json.Serialization;

namespace OpenMusic.App.Services;

/// <summary>The player's own settings (iOS PlaybackSettings).</summary>
public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        /// <summary>Next blends into the next song when it is ready, instead of cutting to it (iOS "playback.softNext").</summary>
        [JsonPropertyName("softNext")] public bool SoftNext { get; set; }

        /// <summary>"Same Equalizer on All Devices" (iOS "eq.allDevices").</summary>
        [JsonPropertyName("sameEqualizer")] public bool SameEqualizer { get; set; }

        /// <summary>Downloads come from the other devices that have them, and go to them (iOS "downloads.fromDevices"). Says
        /// nothing until this PC is paired with a hub.</summary>
        [JsonPropertyName("songsFromDevices")] public bool SongsFromDevices { get; set; } = true;
    }
}
