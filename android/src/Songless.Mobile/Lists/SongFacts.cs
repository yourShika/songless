using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Lists;

/// <summary>What other parts of the app know about songs, for smart playlists, Clean Up and Add Songs. Each part that
/// knows something sets its source here and calls <see cref="Tell"/> when it changes; without one, nothing is known.</summary>
public static class SongFacts
{
    /// <summary>The songs saved on this phone.</summary>
    public static Func<IReadOnlyList<DownloadedSong>> Downloads { get; set; } = () => [];
    /// <summary>Songs whose download failed because of the song itself, with the reason.</summary>
    public static Func<IReadOnlyDictionary<string, string>> Unplayable { get; set; } = () => new Dictionary<string, string>();
    /// <summary>What was measured of a song's beat, by its id. Called off the UI thread.</summary>
    public static Func<string, FlowInfo?> Beat { get; set; } = _ => null;
    /// <summary>Everything heard, as Stats counts it (with an imported history, once there is one).</summary>
    public static Func<Task<IReadOnlyList<PlayLog.Play>>> Plays { get; set; } = () => Task.FromResult<IReadOnlyList<PlayLog.Play>>([.. AppModel.Current.PlayLog.Plays]);

    /// <summary>One of these has something new. Told on the UI thread.</summary>
    public static event Action? Changed;
    public static void Tell() => Changed?.Invoke();

    /// <summary>Which copy stands for a song without sound of its own: the last one that played, else the downloaded one.</summary>
    public static Dictionary<string, string> Copies(IEnumerable<PlayLog.Play> plays, IEnumerable<DownloadedSong> downloads)
    {
        var copies = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var play in plays)
            if (play.Track.Extra.GetValueOrDefault("substituteFor") is { } original) copies[original] = play.Track.Id;
        foreach (var song in downloads)
            if (song.Source is { } source) copies[song.Id] = source.Id;
        return copies;
    }

    public static FlowInfo? BeatOf(string id, Func<string, FlowInfo?> beat, IReadOnlyDictionary<string, string> copies) =>
        beat(id) ?? (copies.TryGetValue(id, out var copy) ? beat(copy) : null);
}
