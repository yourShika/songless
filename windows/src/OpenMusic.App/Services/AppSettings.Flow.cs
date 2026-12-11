using System.Text.Json.Serialization;
using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>Flow (Settings › Playback, a song's Transition menu, a playlist's Flow switch and the transition editor): the
/// iPhone's playback.flow, flowDefault, transitions, pairTransitions and flowPlaylists, each in its shape.</summary>
public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        [JsonPropertyName("flowSettings")] public FlowSettings Flow { get; set; } = new();
    }
}
