using System.Text.Json.Serialization;

namespace OpenMusic.App.Services;

public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        /// <summary>The playlists songs were added to last, newest first ("mix:…" or a playlist's page id): first in Add to
        /// Playlist when not all of them fit.</summary>
        [JsonPropertyName("recentPlaylists")] public List<string> RecentPlaylists { get; set; } = [];

        /// <summary>The folders that show what's in them, in the pane and in Library. Only how this PC shows them: not in the
        /// backup.</summary>
        [JsonPropertyName("openFolders")] public List<string> OpenFolders { get; set; } = [];
    }
}
