using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

/// <summary>The Main Service (Settings › Playback): what it is now, and where a song plays from because of it (iPhone:
/// CrossService.swift).</summary>
public sealed partial class AppModel
{
    /// <summary>The choice in effect.</summary>
    public MainService MainService => MainService.Of(Settings.MainService, Settings.OnlyMainService, id => Provider(id) is { } p && (p.IsSignedIn || WorksSignedOut(id)));

    /// <summary>Another one was chosen: Home, New and search show other services now.</summary>
    public event Action? MainServiceChanged;
    /// <summary>How often that was.</summary>
    public int MainServiceVersion { get; private set; }

    /// <summary>It was changed, or came with a backup: the pages load again, and the next song from where it plays now.</summary>
    public void UseMainService()
    {
        foreach (var page in new[] { "home", "explore", "search:" }) Forget(page);
        // What was asked for before isn't kept any more.
        _cacheGeneration++;
        MainServiceVersion++;
        Player.SourcesChanged();
        MainServiceChanged?.Invoke();
        Suggestions.MainServiceChanged();
    }

    /// <summary>The service <paramref name="song"/> plays from instead of its own, if that one is there.</summary>
    private ProviderId? PlaysFrom(Track song) => song.IsOwn ? null : MainService.PlaysFrom(song.Provider, ShownOnly(song)) is { } from && Provider(from) is not null ? from : null;

    /// <summary>Not when its own audio is on this phone. A file of the listener's: only when it isn't here, whatever the Main
    /// Service is.</summary>
    private bool PlaysElsewhere(Track song) => song.IsOwn ? OwnShare.PlaysElsewhere(Own.IsHere(song), Own.Links.Of(song)) : PlaysFrom(song) is not null && !(Downloads.PlaysOffline(song) && Downloads.StandInFor(song) is null);

    /// <summary>The track the player will play for a song that is still as listed: its saved copy, or the one from the service
    /// that plays it. Null: there is none (Spotify's own audio can't be opened here).</summary>
    internal async Task<Track?> AsPlayedAsync(Track song)
    {
        if (song.Extra.ContainsKey("substituteFor")) return song;
        if (song.IsOwn) return Own.IsHere(song) ? song : await OwnStandInAsync(song, tells: false);
        if (PlaysElsewhere(song)) return await StandInAsync(song, new PlaysElsewhereException("another service plays it")) ?? (song.Provider == ProviderId.Spotify ? null : song);
        return song.Provider == ProviderId.Spotify ? await StandInForAsync(song) : song;
    }

    /// <summary>It never plays as itself here.</summary>
    internal bool PlaysACopy(Track song) => song.Provider == ProviderId.Spotify || PlaysElsewhere(song);

    /// <summary>The same as far as it is known without asking anybody; the song itself where it isn't.</summary>
    internal Track AsPlayed(Track song) => song.IsOwn ? PlaysElsewhere(song) ? OwnShare.StandIn(song, Own.Links.Of(song)) ?? song : song : PlaysACopy(song) ? Downloads.StandInFor(song) ?? song : song;

    /// <summary>The copy of <paramref name="song"/> on <paramref name="service"/>, or null; throws when the service
    /// couldn't be asked.</summary>
    private async Task<Track?> CopyElsewhereAsync(Track song, ProviderId service)
    {
        if (service == ProviderId.SoundCloud)
        {
            // The copy the listener chose for this song comes first.
            if (Choices.Choice(song.Id, Player.RefusedCopies) is { } chosen) return StandIns.StandIn(chosen, song);
            if (await SoundCloudStandIn.FindAsync(Provider(service)!, song, SoundCloudStandIns, Log.Info, throwFailed: !ShownOnly(song), refused: Player.RefusedCopies) is { } copy) return copy;
            // SoundCloud has none, and its own service only shows songs here.
            if (!ShownOnly(song)) return null;
        }
        return await YouTubeCopyAsync(song);
    }

    /// <summary>The same, null too when the service couldn't be asked.</summary>
    private async Task<Track?> CopyOrNoneAsync(Track song, ProviderId service)
    {
        try { return await CopyElsewhereAsync(song, service); }
        catch (Exception e) when (e is ProviderException or HttpRequestException or OperationCanceledException) { return null; }
    }
}
