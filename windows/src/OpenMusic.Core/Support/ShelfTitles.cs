namespace OpenMusic.Core.Support;

/// <summary>
/// The services name their rows in English (YouTube Music is asked in English on purpose: the app reads a few of its
/// English words). Home shows them in the app's language: the known names have a translation (the iPhone's
/// Localizable.strings, ShelfTitles.swift), and "Similar to …", "More from …" and "Popular in …" keep the name in them.
/// Anything else stays as the service wrote it.
/// </summary>
public static class ShelfTitles
{
    /// <summary>The English names that have a translation.</summary>
    public static readonly IReadOnlySet<string> Known = new HashSet<string>(StringComparer.Ordinal)
    {
        "Quick picks", "Listen again", "Mixed for you", "Featured playlists for you", "Recommended music videos",
        "Music videos for you", "Long listening", "Forgotten favorites", "From your library", "Recommended albums",
        "Albums for you", "New releases", "New Releases", "Charts", "Trending", "Moods & moments", "Covers and remixes",
        "Live performances", "Your favorites", "Speed dial", "Today's biggest hits", "From the community",
        "Recently Played", "Jump Back In", "Your Top Songs", "Last 4 weeks", "Your Playlists", "Your Top Artists",
        "Your Albums", "Artists You Follow", "Your Likes", "Trending on SoundCloud",
    };

    /// <summary>The beginnings that come with a name, and their text with %@ for it.</summary>
    public static readonly IReadOnlyList<(string Prefix, string Text)> WithName =
    [
        ("Similar to ", "Similar to %@"),
        ("More from ", "More from %@"),
        ("Popular in ", "Popular in %@"),
    ];

    /// <param name="t">The app's translation of an English text.</param>
    /// <param name="fill">The app's translation of a text with %@, filled with the name.</param>
    public static string Localize(string title, Func<string, string> t, Func<string, string, string> fill)
    {
        if (Known.Contains(title)) return t(title);
        foreach (var (prefix, text) in WithName)
            if (title.Length > prefix.Length && title.StartsWith(prefix, StringComparison.Ordinal))
                return fill(text, title[prefix.Length..]);
        return title;
    }
}
