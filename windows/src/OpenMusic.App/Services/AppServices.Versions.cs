using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>The version a stand-in plays (Now Playing's version mark; iOS CrossService.swift, <c>chooseStandIn</c>).</summary>
public sealed partial class AppServices
{
    /// <summary>The copies on YouTube Music that may stand in for the song <paramref name="playing"/> stands in for, the
    /// same recording first. In demo runs, the sample catalog's.</summary>
    public async Task<List<Track>> StandInVersionsAsync(Track playing)
    {
        if (YouTube is { } youtube) return await youtube.StandInVersionsAsync(playing);
        var query = string.Join(' ', new[] { playing.Artists.FirstOrDefault()?.Name, playing.Title }.Where(s => !string.IsNullOrEmpty(s)));
        var results = await ProviderFor(ProviderId.YouTubeMusic).SearchAsync(query, SearchScope.Songs);
        return OpenMusic.Providers.YouTube.SongMatcher.Choices(results.Tracks, playing);
    }

    /// <summary>Keeps <paramref name="copy"/> as the stand-in for the song <paramref name="playing"/> stands in for and plays
    /// it now; null goes back to the copy found by itself. Another cut starts from the beginning, the same one goes on where
    /// it was.</summary>
    public async Task ChooseStandInAsync(Track? copy, Track playing)
    {
        if (!playing.Extra.TryGetValue("substituteFor", out var song)) return;
        StandInChoices.Set(copy, song);
        Track? next;
        if (copy is not null) next = OpenMusic.Core.Library.StandIns.StandIn(copy, playing);
        // Where the setting has it play from (SoundCloud as the Main Service).
        else if (PlaysFrom(playing.Chosen()) is { } from) next = await CopyOrNoneAsync(playing.Chosen(), from);
        else if (YouTube is { } youtube) next = await youtube.MatchSongAsync(playing.Chosen());
        else next = (await StandInVersionsAsync(playing)).FirstOrDefault() is { } first ? OpenMusic.Core.Library.StandIns.StandIn(first, playing) : null;
        if (next is null || next.ProviderID == playing.ProviderID || Player.Current?.Id != playing.Id) return;
        var sameCut = Math.Abs((next.Duration ?? 0) - (playing.Duration ?? 0)) <= 3;
        Player.ReplaceCurrent(next, sameCut ? Player.CurrentTime : 0);
    }
}
