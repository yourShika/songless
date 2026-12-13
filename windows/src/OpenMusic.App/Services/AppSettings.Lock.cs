using System.Text.Json.Serialization;

namespace OpenMusic.App.Services;

/// <summary>The music while this PC is locked (Settings › Devices; <see cref="LockWatcher"/>).</summary>
public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        /// <summary>"keep" (or missing), "pause", "offer" or "move".</summary>
        [JsonPropertyName("whenLocked")] public string? WhenLocked { get; set; }
        /// <summary>The hub device the music moves to with "move".</summary>
        [JsonPropertyName("whenLockedDevice")] public string? WhenLockedDevice { get; set; }
        /// <summary>That device's name, for the settings while the hub can't be reached.</summary>
        [JsonPropertyName("whenLockedDeviceName")] public string? WhenLockedDeviceName { get; set; }
        /// <summary>"nothing" (or missing), "ask" or "continue".</summary>
        [JsonPropertyName("whenUnlocked")] public string? WhenUnlocked { get; set; }
    }
}
