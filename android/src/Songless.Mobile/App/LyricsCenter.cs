using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.App;

/// <summary>Finds a song's lyrics (kept ones first), remembers them, and moves them by what the listener set.</summary>
public sealed class LyricsCenter(AppModel model, string directory)
{
    private readonly Dictionary<string, Lyrics?> _known = [];
    private readonly Dictionary<string, Task<Lyrics?>> _running = [];

    public LyricsLibrary Library { get; } = new(directory);
    /// <summary>The song whose lyrics changed.</summary>
    public event Action<string>? Changed;

    public bool Knows(Track track) => _known.ContainsKey(track.Id);
    public Lyrics? Cached(Track track) => _known.GetValueOrDefault(track.Id) is { } found ? Moved(track, found) : null;

    public int Offset(Track track) => model.Settings.LyricsOffsets.GetValueOrDefault(SongKey.Of(track));

    public void SetOffset(Track track, int milliseconds)
    {
        var key = SongKey.Of(track);
        if (milliseconds == 0) model.Settings.LyricsOffsets.Remove(key);
        else model.Settings.LyricsOffsets[key] = Math.Clamp(milliseconds, -30_000, 30_000);
        model.Settings.Save();
        Changed?.Invoke(track.Id);
    }

    private Lyrics Moved(Track track, Lyrics lyrics) => Offset(track) is not 0 and var ms ? lyrics.Moved(ms) : lyrics;

    public async Task<Lyrics?> LoadAsync(Track track)
    {
        if (_known.TryGetValue(track.Id, out var known)) return known is null ? null : Moved(track, known);
        if (!_running.TryGetValue(track.Id, out var task)) _running[track.Id] = task = FindAsync(track);
        try
        {
            return await task is { } found ? Moved(track, found) : null;
        }
        finally
        {
            _running.Remove(track.Id);
        }
    }

    private async Task<Lyrics?> FindAsync(Track track)
    {
        var answer = await LyricsLookup.FoundAsync(track.Id, Library, async () =>
        {
            if (model.Provider(track.Provider) is not { } provider || !provider.Capabilities.HasFlag(ProviderCapabilities.Lyrics)) return null;
            var lyrics = await provider.LyricsAsync(track);
            if (lyrics is { Lines.Count: > 0 } && model.Settings.KeepLyrics && !model.Private.IsOn && !model.IsDemo) _ = Library.KeepAsync(track, lyrics);
            return lyrics;
        }, renews: !model.Private.IsOn);
        if (!answer.IsStandIn) _known[track.Id] = answer.Lyrics;
        if (_known.Count > 60) _known.Remove(_known.Keys.First());
        return answer.Lyrics;
    }
}
