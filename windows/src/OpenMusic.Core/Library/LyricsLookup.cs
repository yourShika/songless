namespace OpenMusic.Core.Library;

/// <summary>Where a song's lyrics come from: what is kept, then the service, and without the service what is kept all the
/// same. Port of Sources/SonglessLogic/LyricsLookup.swift, the same rules and the same tests.</summary>
public static class LyricsLookup
{
    /// <param name="Lyrics">Null: the song has none.</param>
    /// <param name="IsStandIn">Shown because the service couldn't be reached: ask again the next time.</param>
    public sealed record Answer(Lyrics? Lyrics, bool IsStandIn = false);

    /// <summary>The lyrics Songless finds.</summary>
    /// <param name="renews">What is kept counts as heard again.</param>
    public static async Task<Answer> FoundAsync(string id, LyricsLibrary library, Func<Task<Lyrics?>> ask, bool renews = true)
    {
        if (await library.UsableAsync(id, null, renews) is { } kept) return new(kept);
        try { return new(await ask()); }
        catch (Exception e) when (e is not OperationCanceledException { CancellationToken.IsCancellationRequested: true })
        {
            if (await library.StandInAsync(id, renews) is { } old) return new(old, IsStandIn: true);
            throw;
        }
    }

    /// <summary>The version chosen by hand. Gone for good (<paramref name="ask"/> says null), the song shows what is found;
    /// not to be reached, it does so until the next time.</summary>
    public static async Task<Answer> ChosenAsync(string id, string choice, LyricsLibrary library, Func<Task<Lyrics?>> ask, Func<Task<Answer>> found, bool renews = true)
    {
        if (await library.UsableAsync(id, choice, renews) is { } kept) return new(kept);
        try
        {
            if (await ask() is { } lyrics) return new(lyrics);
        }
        catch (Exception e) when (e is not OperationCanceledException { CancellationToken.IsCancellationRequested: true })
        {
            Answer? other = null;
            try { other = await found(); }
            catch (Exception) { }
            if (other?.Lyrics is { Lines.Count: > 0 }) return other with { IsStandIn = true };
            throw;
        }
        return await found();
    }
}
