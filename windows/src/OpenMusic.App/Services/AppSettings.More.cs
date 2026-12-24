using System.Text.Json.Serialization;

using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>The Recap on Home and Smart Downloads.</summary>
public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        /// <summary>Home shows the year's Recap in December and January (the iPhone: Stats too).</summary>
        [JsonPropertyName("homeStats")] public bool HomeStats { get; set; } = true;
        /// <summary>The Recaps closed on Home (<see cref="OpenMusic.Core.Library.RecapSpan.Id"/>), the last few.</summary>
        [JsonPropertyName("recapsClosed")] public List<string> RecapsClosed { get; set; } = [];
        /// <summary>Snippets of the songs play behind the Recap's pages.</summary>
        [JsonPropertyName("recapSound")] public bool RecapSound { get; set; } = true;

        /// <summary>Lyrics in Media Controls (iOS <c>nowPlaying.lockScreenLyrics</c>; <see cref="LiveLyrics"/>).</summary>
        [JsonPropertyName("liveLyrics")] public bool LiveLyrics { get; set; }

        /// <summary>Smart Downloads (iOS <c>downloads.smart</c>; <see cref="SmartDownloader"/>).</summary>
        [JsonPropertyName("smartDownloads")] public bool SmartDownloads { get; set; }
        /// <summary>What they may take, in GB.</summary>
        [JsonPropertyName("smartLimit")] public int SmartLimit { get; set; } = OpenMusic.Core.Library.SmartDownloads.DefaultLimit;
        /// <summary>Where the songs come from; null: everywhere.</summary>
        [JsonPropertyName("smartSources")] public List<string>? SmartSources { get; set; }
        [JsonPropertyName("smartPlaylists")] public List<KeptCollection> SmartPlaylists { get; set; } = [];

        /// <summary>Look Up Online in Your Files: covers, lyrics and Canvas for the listener's files (<see cref="OwnFiles"/>).</summary>
        [JsonPropertyName("ownLookup")] public bool OwnLookup { get; set; } = true;
        /// <summary>Get Covers and Lyrics was still at it when Songless closed: it goes on.</summary>
        [JsonPropertyName("ownFetching")] public bool OwnFetching { get; set; }
    }
}
