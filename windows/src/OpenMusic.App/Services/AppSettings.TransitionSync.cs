using System.Text.Json.Serialization;
using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>When each of Flow's transitions last changed here and which were reset (<see cref="TransitionLedger"/>), so
/// they sync through the hub. Not in the backup: a restored transition counts as a change of now.</summary>
public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        [JsonPropertyName("transitionSync")] public TransitionSyncState? TransitionSync { get; set; } = new();
    }
}
