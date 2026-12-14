using System.Text.Json.Serialization;

namespace OpenMusic.App.Services;

/// <summary>Playing in sync on this PC (its own speaker's: not in a backup).</summary>
public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        /// <summary>What this PC's speaker is late by, in ms.</summary>
        [JsonPropertyName("syncDelayMs")] public int SyncDelayMs { get; set; }
        /// <summary>What was heard last on another device is ready here, paused, when nothing plays.</summary>
        [JsonPropertyName("sessionFollows")] public bool SessionFollows { get; set; } = true;
    }
}
