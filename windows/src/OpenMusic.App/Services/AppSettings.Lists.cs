using System.Text.Json.Serialization;

namespace OpenMusic.App.Services;

public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        /// <summary>The playlists songs were added to last, newest first ("mix:…" or a playlist's page id): first in Add to
        /// Playlist when not all of them fit.</summary>
        [JsonPropertyName("recentPlaylists")] public List<string> RecentPlaylists { get; set; } = [];
    }
}
