using System.Text.Json.Serialization;

namespace OpenMusic.App.Services;

/// <summary>Settings of the window's own features (this PC's, so not in a backup): the right pane's width.</summary>
public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        /// <summary>How wide the listener made the right pane; null: the standard width.</summary>
        [JsonPropertyName("paneWidth")] public double? PaneWidth { get; set; }
    }
}
