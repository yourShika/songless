using System.Text.Json.Serialization;

namespace OpenMusic.App.Services;

/// <summary>Settings › Suggestions: what Home shows of Songless's own.</summary>
public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        /// <summary>Continue Listening, first on Home.</summary>
        [JsonPropertyName("continueListening")] public bool ContinueListening { get; set; } = true;
        /// <summary>Your Mix: off, none is made either.</summary>
        [JsonPropertyName("dailyMix")] public bool DailyMix { get; set; } = true;
        /// <summary>Finds: off, nothing new is kept.</summary>
        [JsonPropertyName("finds")] public bool Finds { get; set; } = true;
        /// <summary>Release Radar: off, no artist is looked up.</summary>
        [JsonPropertyName("releaseRadar")] public bool ReleaseRadar { get; set; } = true;
        /// <summary>A notification when Release Radar found something.</summary>
        [JsonPropertyName("releaseNotices")] public bool ReleaseNotices { get; set; }
    }
}
