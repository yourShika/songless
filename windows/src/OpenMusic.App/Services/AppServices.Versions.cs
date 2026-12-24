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
        playing = Player.SongFor(playing);
        if (YouTube is { } youtube) return await youtube.StandInVersionsAsync(playing);
        var query = string.Join(' ', new[] { playing.Artists.FirstOrDefault()?.Name, playing.Title }.Where(s => !string.IsNullOrEmpty(s)));
        var results = await ProviderFor(ProviderId.YouTubeMusic).SearchAsync(query, SearchScope.Songs);
        return OpenMusic.Providers.YouTube.SongMatcher.Choices(results.Tracks, playing);
    }

    /// <summary>The copy chosen for a song that can't play or was skipped (null: the one found by itself again): it is kept and
    /// takes the song's place in the queue. What plays goes on, unless the player stopped at this very song.</summary>
    public void ChooseCopy(Track? copy, Track song)
    {
        var id = SongKey.Of(song);
        StandInChoices.Set(copy, id);
        var stand = copy is null ? null : OpenMusic.Core.Library.StandIns.StandIn(copy, song);
        Log.Info($"version: {(copy is null ? "automatic" : $"{copy.Provider.RawValue()}, {copy.Duration:F0} s")} chosen for a {song.Provider.RawValue()} song");
        Player.ChooseCopy(stand, song);
        if (stand is null || Player.Current is not { } current || SongKey.Of(current) != id || Player.IsPlaying || Player.State == PlaybackState.Loading) return;
        Player.ReplaceCurrent(stand, 0);
        Player.Resume();
    }

    /// <summary>Keeps <paramref name="copy"/> as the stand-in for the song <paramref name="playing"/> stands in for and plays
    /// it now; null goes back to the copy found by itself. Another cut starts from the beginning, the same one goes on where
    /// it was.</summary>
    public async Task ChooseStandInAsync(Track? copy, Track playing)
    {
        if (!playing.Extra.TryGetValue("substituteFor", out var song)) return;
        StandInChoices.Set(copy, song);
        Track? next;
        var own = Player.SongFor(playing);
        if (copy is not null) next = OpenMusic.Core.Library.StandIns.StandIn(copy, playing);
        // Where the setting has it play from (SoundCloud as the Main Service).
        else if (PlaysFrom(own) is { } from) next = await CopyOrNoneAsync(own, from);
        else if (YouTube is { } youtube) next = await youtube.MatchSongAsync(own, refused: Player.RefusedCopies);
        else next = (await StandInVersionsAsync(playing)).FirstOrDefault() is { } first ? OpenMusic.Core.Library.StandIns.StandIn(first, playing) : null;
        if (next is null || next.ProviderID == playing.ProviderID || Player.Current?.Id != playing.Id) return;
        var sameCut = Math.Abs((next.Duration ?? 0) - (playing.Duration ?? 0)) <= 3;
        Player.ReplaceCurrent(next, sameCut ? Player.CurrentTime : 0);
    }
}
