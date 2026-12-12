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

        /// <summary>Music goes down while someone speaks in one of <see cref="DuckingPrograms"/>.</summary>
        [JsonPropertyName("duckingOn")] public bool DuckingOn { get; set; }
        /// <summary>Percent of the volume that is left then.</summary>
        [JsonPropertyName("duckingLevel")] public int DuckingLevel { get; set; } = 35;
        /// <summary>"discord", "teamspeak" (<see cref="OpenMusic.Core.SpeechPrograms"/>) or a program's process name.</summary>
        [JsonPropertyName("duckingPrograms")] public List<string> DuckingPrograms { get; set; } = [.. OpenMusic.Core.SpeechPrograms.Default];
    }
}
