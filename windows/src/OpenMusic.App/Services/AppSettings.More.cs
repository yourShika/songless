using System.Text.Json.Serialization;

using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>The Recap on Home and Smart Downloads.</summary>
public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        /// <summary>Home shows the Recap of the last week and month (the iPhone: Stats too).</summary>
        [JsonPropertyName("homeStats")] public bool HomeStats { get; set; } = true;
        /// <summary>The Recaps closed on Home (<see cref="OpenMusic.Core.Library.RecapSpan.Id"/>), the last few.</summary>
        [JsonPropertyName("recapsClosed")] public List<string> RecapsClosed { get; set; } = [];

        /// <summary>Smart Downloads (iOS <c>downloads.smart</c>; <see cref="SmartDownloader"/>).</summary>
        [JsonPropertyName("smartDownloads")] public bool SmartDownloads { get; set; }
        /// <summary>What they may take, in GB.</summary>
        [JsonPropertyName("smartLimit")] public int SmartLimit { get; set; } = OpenMusic.Core.Library.SmartDownloads.DefaultLimit;
        /// <summary>Where the songs come from; null: everywhere.</summary>
        [JsonPropertyName("smartSources")] public List<string>? SmartSources { get; set; }
        [JsonPropertyName("smartPlaylists")] public List<KeptCollection> SmartPlaylists { get; set; } = [];
    }
}
