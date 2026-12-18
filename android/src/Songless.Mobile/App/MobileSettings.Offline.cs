using OpenMusic.Core.Library;

namespace Songless.Mobile.App;

/// <summary>Downloads and smart downloads.</summary>
public sealed partial class MobileSettings
{
    public bool DownloadLiked { get; set; }
    /// <summary>Saved Only: offline on purpose, only downloads play.</summary>
    public bool SavedOnly { get; set; }
    /// <summary>When the liked songs were last gone through for that.</summary>
    public DateTimeOffset? LikedSynced { get; set; }
    /// <summary>What downloads by itself may use mobile data.</summary>
    public bool OverCellular { get; set; }
    /// <summary>The listener paused all downloads.</summary>
    public bool DownloadsPaused { get; set; }
    /// <summary>Keep Downloaded: new songs of these download by themselves.</summary>
    public List<KeptCollection> KeptCollections { get; set; } = [];

    /// <summary>Keep Played Songs: megabytes of audio of songs that were played, 0 for none (<see cref="PlayedSongs"/>).</summary>
    public int PlayedSongsLimit { get; set; } = PlayedSongs.DefaultLimit;

    public bool SmartDownloads { get; set; }
    /// <summary>In GB; null is the usual limit.</summary>
    public int? SmartLimit { get; set; }
    /// <summary>Null is all of them.</summary>
    public List<string>? SmartSources { get; set; }
    public List<KeptCollection> SmartPlaylists { get; set; } = [];
}
