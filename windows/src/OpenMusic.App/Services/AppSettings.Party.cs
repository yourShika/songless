using System.Text.Json.Serialization;

namespace OpenMusic.App.Services;

/// <summary>How the last party was set up on this PC (not in a backup).</summary>
public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        /// <summary>The host says yes to every wish first.</summary>
        [JsonPropertyName("partyApprove")] public bool PartyApprove { get; set; }
        /// <summary>Open wishes per guest, 0 for no limit.</summary>
        [JsonPropertyName("partyLimit")] public int PartyLimit { get; set; } = 3;
        [JsonPropertyName("partyVotes")] public bool PartyVotes { get; set; } = true;
        /// <summary>It ends by itself after so many hours.</summary>
        [JsonPropertyName("partyHours")] public int PartyHours { get; set; } = 6;
    }
}
