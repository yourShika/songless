namespace OpenMusic.Core.Support;

/// <summary>What Windows says about the window in front (SHQueryUserNotificationState and the window's own rectangle;
/// nothing is put into another program).</summary>
/// <param name="Program">The program's file name without ".exe"; empty when Windows doesn't tell.</param>
/// <param name="Desktop">The desktop or the taskbar.</param>
public sealed record FrontWindow(ScreenRect Window, ScreenRect Monitor, bool Maximized = false, bool HasTitleBar = false, bool Own = false, bool Desktop = false, string Program = "")
{
    /// <summary>It fills its whole screen, the taskbar's place too. A maximized window with a title bar does that on a
    /// screen without a taskbar, and isn't what's meant.</summary>
    public bool FillsScreen => !Own && !Desktop && !Monitor.IsEmpty && Window.Contains(Monitor) && !(HasTitleBar && Maximized);
}

/// <summary>Telling a full-screen game from a film, a presentation or a browser in full screen.</summary>
public static class FullscreenApps
{
    /// <summary>QUERY_USER_NOTIFICATION_STATE: a Direct3D program has the screen for itself.</summary>
    public const int ExclusiveState = 3;

    /// <summary>Programs that fill the screen without being a game: browsers, players, presentations, remote desktops.</summary>
    private static readonly HashSet<string> NoGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "opera", "brave", "vivaldi", "arc", "librewolf", "waterfox", "zen", "iexplore", "chromium",
        "vlc", "mpv", "mpvnet", "mpc-hc", "mpc-hc64", "mpc-be", "mpc-be64", "potplayer", "potplayermini", "potplayermini64", "wmplayer",
        "microsoft.media.player", "video.ui", "kodi", "plex", "plex htpc", "stremio", "jellyfinmediaplayer", "itunes", "spotify", "discord",
        "powerpnt", "winword", "excel", "acrobat", "acrord32", "sumatrapdf", "soffice.bin", "photos", "microsoft.photos", "irfanview", "i_view64",
        "mstsc", "msrdc", "vmconnect", "vmware", "virtualboxvm", "anydesk", "teamviewer", "parsecd", "zoom", "teams", "ms-teams", "obs64",
        "explorer", "lockapp", "logonui", "applicationframehost", "devenv", "code", "rider64", "idea64", "windowsterminal", "scrnsave",
    };

    public static bool IsGame(int state, FrontWindow? front)
    {
        if (front is null || front.Own || front.Desktop) return false;
        return state == ExclusiveState || (front.FillsScreen && front.Program.Length > 0 && !NoGames.Contains(front.Program));
    }
}
