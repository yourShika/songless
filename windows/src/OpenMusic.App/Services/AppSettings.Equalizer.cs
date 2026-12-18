using System.Text.Json.Serialization;
using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>Settings › Equalizer: on or off, the ten gains and the preset (the iPhone's eq.on, eq.gains, eq.preset).</summary>
public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        [JsonPropertyName("equalizer")] public EqualizerSettings Equalizer { get; set; } = new();
        /// <summary>Remember per Output Device: each output's own volume and equalizer (<see cref="OutputMemory"/>).</summary>
        [JsonPropertyName("rememberPerOutput")] public bool RememberPerOutput { get; set; }
        [JsonPropertyName("outputSounds")] public Dictionary<string, OutputSound> OutputSounds { get; set; } = [];
    }
}
