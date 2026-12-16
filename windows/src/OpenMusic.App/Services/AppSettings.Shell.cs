using System.Text.Json.Serialization;

namespace OpenMusic.App.Services;

/// <summary>The Windows shell's settings: the tray, song notifications, system-wide hotkeys (Settings › General).</summary>
public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        /// <summary>Closing the window hides it to the notification area and the music keeps playing.</summary>
        [JsonPropertyName("closeToTray")] public bool CloseToTray { get; set; }
        /// <summary>Minimizing hides the window to the notification area.</summary>
        [JsonPropertyName("minimizeToTray")] public bool MinimizeToTray { get; set; }
        /// <summary>The notification area's icon stays there, with its menu of songs to start (a widget of sorts).</summary>
        [JsonPropertyName("trayAlways")] public bool TrayAlways { get; set; }
        /// <summary>A notification with the new song while the window is minimized or in the tray.</summary>
        [JsonPropertyName("songNotifications")] public bool SongNotifications { get; set; } = true;
        /// <summary>System-wide hotkeys (RegisterHotKey), off until turned on.</summary>
        [JsonPropertyName("globalHotkeys")] public bool GlobalHotkeys { get; set; }
        /// <summary>The keys per action ("playPause": "Ctrl+Alt+Space"); a missing action uses its default, "" none.</summary>
        [JsonPropertyName("hotkeys")] public Dictionary<string, string> Hotkeys { get; set; } = [];
    }
}
