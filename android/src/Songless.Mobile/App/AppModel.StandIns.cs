using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube;

namespace Songless.Mobile.App;

/// <summary>The version a stand-in plays (Now Playing's version mark; iOS CrossService.swift, <c>chooseStandIn</c>).</summary>
public sealed partial class AppModel
{
    /// <summary>The copies on YouTube Music that may stand in for the song <paramref name="playing"/> stands in for, the
    /// same recording first. In the demo, the sample catalog's.</summary>
    public async Task<List<Track>> StandInVersionsAsync(Track playing)
    {
        if (YouTube is { } youtube) return await youtube.StandInVersionsAsync(playing);
        if (Provider(ProviderId.YouTubeMusic) is not { } mock) return [];
        var query = string.Join(' ', new[] { playing.Artists.FirstOrDefault()?.Name, playing.Title }.Where(s => !string.IsNullOrEmpty(s)));
        return SongMatcher.Choices((await mock.SearchAsync(query, SearchScope.Songs)).Tracks, playing);
    }

    /// <summary>Keeps <paramref name="copy"/> as the stand-in for the song <paramref name="playing"/> stands in for and plays
    /// it now; null goes back to the copy found by itself. Another cut starts from the beginning, the same one goes on.</summary>
    public async Task ChooseStandInAsync(Track? copy, Track playing)
    {
        if (!playing.Extra.TryGetValue("substituteFor", out var song)) return;
        YouTube?.StandInChoices?.Set(copy, song);
        Track? next = copy is not null ? StandIns.StandIn(copy, playing)
            // Where the setting has it play from (SoundCloud as the Main Service).
            : PlaysFrom(playing.Chosen()) is { } from ? await CopyOrNoneAsync(playing.Chosen(), from)
            : YouTube is { } youtube ? await youtube.MatchSongAsync(playing.Chosen()) : null;
        if (next is null || next.ProviderID == playing.ProviderID || Player.Current?.Id != playing.Id) return;
        var sameCut = Math.Abs((next.Duration ?? 0) - (playing.Duration ?? 0)) <= 3;
        Player.ReplaceCurrent(next, sameCut ? Player.CurrentTime : 0);
    }

    /// <summary>Whether a choice is kept for the song a stand-in stands for (the menu offers Automatic then).</summary>
    public bool HasStandInChoice(Track playing) =>
        playing.Extra.TryGetValue("substituteFor", out var song) && YouTube?.StandInChoices?.Choice(song) is not null;
}
