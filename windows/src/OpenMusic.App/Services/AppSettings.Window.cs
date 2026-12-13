using System.Text.Json.Serialization;

namespace OpenMusic.App.Services;

/// <summary>Settings of the window's own features (this PC's, so not in a backup): the right pane's width, the
/// overlay at a song change and Game Mode (Settings › General).</summary>
public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        /// <summary>How wide the listener made the right pane; null: the standard width.</summary>
        [JsonPropertyName("paneWidth")] public double? PaneWidth { get; set; }

        /// <summary>The new song shows over the app in front for a few seconds. Off until turned on.</summary>
        [JsonPropertyName("songOverlay")] public bool SongOverlay { get; set; }
        /// <summary>Over every app, not only over one that fills the screen.</summary>
        [JsonPropertyName("songOverlayEverywhere")] public bool SongOverlayEverywhere { get; set; }
        /// <summary>One of <see cref="OpenMusic.Core.Support.SongOverlay.Positions"/>.</summary>
        [JsonPropertyName("songOverlayPosition")] public string SongOverlayPosition { get; set; } = OpenMusic.Core.Support.SongOverlay.DefaultPosition;
        /// <summary>"": the screen of the app in front; "primary"; or a screen's name in Windows.</summary>
        [JsonPropertyName("songOverlayScreen")] public string SongOverlayScreen { get; set; } = "";
        /// <summary>Downloads and animations rest while a full-screen game runs. Off until turned on.</summary>
        [JsonPropertyName("gameMode")] public bool GameMode { get; set; }
        /// <summary>With Game Mode: the Canvas goes on while the window is on another screen than the game. Off until turned on.</summary>
        [JsonPropertyName("gameModeCanvas")] public bool GameModeCanvas { get; set; }
        [JsonPropertyName("songOverlaySeconds")] public int SongOverlaySeconds { get; set; } = OpenMusic.Core.Support.SongOverlay.DefaultSeconds;
    }
}
