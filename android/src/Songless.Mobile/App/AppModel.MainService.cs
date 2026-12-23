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
    private ProviderId? PlaysFrom(Track song) => MainService.PlaysFrom(song.Provider, ShownOnly(song)) is { } from && Provider(from) is not null ? from : null;

    /// <summary>Not when its own audio is on this phone.</summary>
    private bool PlaysElsewhere(Track song) => PlaysFrom(song) is not null && !(Downloads.PlaysOffline(song) && Downloads.StandInFor(song) is null);

    /// <summary>The copy of <paramref name="song"/> on <paramref name="service"/>, or null; throws when the service
    /// couldn't be asked.</summary>
    private async Task<Track?> CopyElsewhereAsync(Track song, ProviderId service)
    {
        if (service == ProviderId.SoundCloud)
        {
            // The copy the listener chose for this song comes first.
            if (YouTube?.StandInChoices?.Choice(song.Id) is { } chosen) return StandIns.StandIn(chosen, song);
            if (await SoundCloudStandIn.FindAsync(Provider(service)!, song, SoundCloudStandIns, Log.Info, throwFailed: !ShownOnly(song)) is { } copy) return copy;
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
