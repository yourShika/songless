using System.Text.Json.Serialization;

namespace OpenMusic.App.Services;

/// <summary>Settings for this PC only: starting with Windows, music quieter while someone speaks, the local interface.
/// None of them go into a backup.</summary>
public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        /// <summary>Started with Windows, the music goes on where it stopped. (Whether it starts is in the registry.)</summary>
        [JsonPropertyName("autostartPlay")] public bool AutostartPlay { get; set; }
    }
}
