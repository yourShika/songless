using System.Text.Json;
using System.Text.Json.Serialization;
using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>The iPhone features ported for parity: a SoundCloud copy for YouTube Music songs, Keep Screen On, Download Liked Songs,
/// Keep Downloaded, History's forgotten Spotify plays, the iPhone-only settings a backup carries.</summary>
public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        /// <summary>A YouTube song that's age-restricted, blocked, removed or behind the bot check plays its SoundCloud
        /// copy (iOS <c>playback.soundCloudStandIn</c>, on by default).</summary>
        [JsonPropertyName("soundCloudStandIn")] public bool SoundCloudStandIn { get; set; } = true;

        /// <summary>The Main Service (iOS <c>services.main</c>; <see cref="Core.Library.MainService"/>): a service's raw value,
        /// or "" for All Services.</summary>
        [JsonPropertyName("mainService")] public string MainService { get; set; } = Core.Library.MainService.AllServices;
        /// <summary>Only This Service (iOS <c>services.onlyMain</c>).</summary>
        [JsonPropertyName("onlyMainService")] public bool OnlyMainService { get; set; }

        /// <summary>Keep Played Songs (iOS <c>playback.playedSongsLimit</c>): megabytes of audio of songs that were played,
        /// 0 for none (<see cref="PlayedSongs"/>).</summary>
        [JsonPropertyName("playedSongsLimit")] public int PlayedSongsLimit { get; set; } = PlayedSongs.DefaultLimit;

        /// <summary>The iPhone's <c>playback.keepScreenOn</c> minutes: 0 off, -1 always; any other value counts as on here
        /// (the display stays awake while Now Playing or full-screen lyrics is open and music plays).</summary>
        [JsonPropertyName("keepScreenOn")] public int KeepScreenOnMinutes { get; set; }

        /// <summary>Download Liked Songs (iOS <c>downloads.liked</c>).</summary>
        [JsonPropertyName("downloadLiked")] public bool DownloadLiked { get; set; }
        /// <summary>Saved Only: offline on purpose, only downloads play.</summary>
        [JsonPropertyName("savedOnly")] public bool SavedOnly { get; set; }

        /// <summary>Keep Downloaded collections (iOS <c>downloads.kept</c>).</summary>
        [JsonPropertyName("keptCollections")] public List<KeptCollection> KeptCollections { get; set; } = [];

        /// <summary>History's removals and clears, so Spotify's recently played doesn't bring them back.</summary>
        [JsonPropertyName("historyForgetting")] public HistoryForgetting HistoryForgetting { get; set; } = new();

        /// <summary>A restored backup's iPhone-only settings (Download over Cellular), kept as they came so this PC's next
        /// backup carries them back (docs/backup.md).</summary>
        [JsonPropertyName("backupCarried")] public Dictionary<string, JsonElement> BackupCarried { get; set; } = [];
    }
}
