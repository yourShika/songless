namespace OpenMusic.Core.Support;

/// <summary>Where the overlay with the new song goes, and when it shows.</summary>
public static class SongOverlay
{
    public static readonly string[] Positions = ["topleft", "top", "topright", "bottomleft", "bottom", "bottomright"];
    public static readonly int[] Durations = [3, 5, 8, 12];
    public const string DefaultPosition = "topleft";
    public const int DefaultSeconds = 5;

    public static string Position(string? saved) => Positions.Contains(saved) ? saved! : DefaultPosition;

    public static int Seconds(int saved) => Durations.Contains(saved) ? saved : DefaultSeconds;

    /// <summary>The overlay's rectangle in a corner (or the middle of an edge) of <paramref name="area"/>.</summary>
    public static ScreenRect Place(ScreenRect area, int width, int height, string? position, int margin)
    {
        position = Position(position);
        width = Math.Min(width, Math.Max(1, area.Width - 2 * margin));
        var left = position.EndsWith("left", StringComparison.Ordinal) ? area.Left + margin
            : position.EndsWith("right", StringComparison.Ordinal) ? area.Right - margin - width
            : area.Left + (area.Width - width) / 2;
        var top = position.StartsWith("top", StringComparison.Ordinal) ? area.Top + margin : area.Bottom - margin - height;
        return new(left, top, left + width, top + height);
    }

    /// <summary>At a song change: never while Songless itself is in front (the song is there already), nor on the screen a
    /// game has for itself (nothing could be seen); on another screen it shows beside such a game.</summary>
    /// <param name="everywhere">Over any app, not only over one that fills the screen.</param>
    /// <param name="exclusive">Windows says the app in front has its screen for itself.</param>
    /// <param name="screen">The whole screen the overlay goes to.</param>
    public static bool ShowsAtSongChange(bool on, bool everywhere, FrontWindow? front, bool exclusive, ScreenRect screen)
    {
        if (!on || front?.Own == true) return false;
        if (exclusive && (front is null || front.Monitor == screen)) return false;
        return everywhere || exclusive || front?.FillsScreen == true;
    }
}
