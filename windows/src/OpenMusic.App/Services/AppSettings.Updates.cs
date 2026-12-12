using System.Text.Json.Serialization;

namespace OpenMusic.App.Services;

/// <summary>Updates from GitHub releases (Settings › About, <see cref="AppUpdater"/>).</summary>
public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        /// <summary>Look for a new version at launch (at most every six hours).</summary>
        [JsonPropertyName("autoUpdateCheck")] public bool AutoUpdateCheck { get; set; } = true;
        /// <summary>Offer prereleases too.</summary>
        [JsonPropertyName("updatePrereleases")] public bool UpdatePrereleases { get; set; }
        /// <summary>When the last check was tried (automatic or by hand), successful or not.</summary>
        [JsonPropertyName("lastUpdateCheck")] public DateTimeOffset? LastUpdateCheck { get; set; }
        /// <summary>The newer version that check found, so the notice comes back at the next launch without asking
        /// GitHub again. Cleared once this version is that new.</summary>
        [JsonPropertyName("availableUpdate")] public SavedUpdate? AvailableUpdate { get; set; }
        /// <summary>The version the installer was started for, until the next launch has seen whether it is there.</summary>
        [JsonPropertyName("installingUpdate")] public string? InstallingUpdate { get; set; }
    }

    public sealed class SavedUpdate
    {
        [JsonPropertyName("version")] public string Version { get; set; } = "";
        [JsonPropertyName("tag")] public string Tag { get; set; } = "";
        [JsonPropertyName("title")] public string Title { get; set; } = "";
        [JsonPropertyName("notes")] public string Notes { get; set; } = "";
        [JsonPropertyName("prerelease")] public bool Prerelease { get; set; }
        [JsonPropertyName("asset")] public string Asset { get; set; } = "";
        [JsonPropertyName("size")] public long Size { get; set; }
        [JsonPropertyName("url")] public string Url { get; set; } = "";
        [JsonPropertyName("sha256")] public string? Sha256 { get; set; }
    }
}
