using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>What Flow measured about the songs of a list. A song without sound of its own is measured as the copy that
/// played or was downloaded for it.</summary>
public static class SongBeats
{
    /// <summary>Which copy stands for a song: the last one that played, else the downloaded one.</summary>
    public static Dictionary<string, string> Copies(IEnumerable<PlayLog.Play> plays, IEnumerable<DownloadedSong> downloads)
    {
        var copies = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var play in plays)
            if (play.Track.Extra.GetValueOrDefault("substituteFor") is { } original) copies[original] = play.Track.Id;
        foreach (var song in downloads)
            if (song.Source is { } source) copies[song.Id] = source.Id;
        return copies;
    }

    public static FlowInfo? Of(string id, FlowAnalyzer analyzer, IReadOnlyDictionary<string, string> copies) =>
        analyzer.Cached(id) ?? (copies.TryGetValue(id, out var copy) ? analyzer.Cached(copy) : null);
}
