using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube;

namespace Songless.Mobile.App;

/// <summary>The version a stand-in plays (Now Playing's version mark; iOS CrossService.swift, <c>chooseStandIn</c>).</summary>
public sealed partial class AppModel
{
    /// <summary>The copies the listener chose for songs, by the song's id.</summary>
    public StandInChoices Choices { get; }

    /// <summary>The copies on YouTube Music that may stand in for the song <paramref name="playing"/> is or stands in for,
    /// the same recording first. In the demo, the sample catalog's.</summary>
    public async Task<List<Track>> StandInVersionsAsync(Track playing)
    {
        playing = Player.SongFor(playing);
        if (YouTube is { } youtube) return await youtube.StandInVersionsAsync(playing);
        if (Provider(ProviderId.YouTubeMusic) is not { } mock) return [];
        var query = string.Join(' ', new[] { playing.Artists.FirstOrDefault()?.Name, playing.Title }.Where(s => !string.IsNullOrEmpty(s)));
        return SongMatcher.Choices((await mock.SearchAsync(query, SearchScope.Songs)).Tracks, playing);
    }

    /// <summary>Keeps <paramref name="copy"/> as what plays for <paramref name="song"/> (the song, or a copy that stands in for
    /// it); null goes back to the one found by itself. Its places in the queue take it, also one that was to be skipped, and
    /// it is prepared when it is next. Where it plays now it changes at once: another cut from the beginning, the same one
    /// goes on. Another song that plays isn't interrupted.</summary>
    public async Task ChooseStandInAsync(Track? copy, Track song)
    {
        var id = SongKey.Of(song);
        Choices.Set(copy, id);
        var stands = copy is null ? null : StandIns.StandIn(copy, song);
        Player.ChooseCopy(stands, song);
        if (Player.Current is not { } playing || SongKey.Of(playing) != id) return;
        // The last song of the queue, which couldn't play: with the version picked it does.
        var stopped = Player.State == PlaybackState.Failed;
        if (!stopped && !playing.Extra.ContainsKey("substituteFor")) return;
        var own = Player.SongFor(playing);
        var next = stands ?? (PlaysFrom(own) is { } from ? await CopyOrNoneAsync(own, from) : own.Provider == ProviderId.YouTubeMusic ? null : await CopyOrNoneAsync(own, ProviderId.YouTubeMusic));
        if (next is null || next.Id == playing.Id || Player.Current?.Id != playing.Id) return;
        var sameCut = Math.Abs((next.Duration ?? 0) - (playing.Duration ?? 0)) <= 3;
        // Before it: what was playing or loading goes on playing with the other copy.
        if (stopped) Player.Resume();
        Player.ReplaceCurrent(next, sameCut ? Player.CurrentTime : 0);
    }

    /// <summary>Whether a choice is kept for the song (the menu offers Automatic then).</summary>
    public bool HasStandInChoice(Track song) => Choices.Choice(SongKey.Of(song)) is not null;

    /// <summary>The versions of a song that was skipped, in a menu of their own (the note's button).</summary>
    private static void ChooseVersion(Track song)
    {
        var dark = Shell.Current.NowPlaying.IsShown;
        _ = Menus.ShowAsync(Shell.Current, Menus.VersionsAsync(song), Menus.Header(MediaItem.Of(song), dark), dark);
    }
}
