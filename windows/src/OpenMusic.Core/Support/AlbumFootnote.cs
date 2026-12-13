namespace OpenMusic.Core.Support;

/// <summary>The line under an album's songs for the services that send none of their own ("12 songs, 48 minutes"). The
/// providers know no languages: the app puts its texts in at launch, until then they are English.</summary>
public static class AlbumFootnote
{
    public static Func<int, string> Songs { get; set; } = n => n == 1 ? "1 song" : $"{n} songs";
    public static Func<int, string> Minutes { get; set; } = n => n == 1 ? "1 minute" : $"{n} minutes";
    public static Func<int, int, string> Hours { get; set; } = (h, m) => $"{h} hr {m} min";
}
