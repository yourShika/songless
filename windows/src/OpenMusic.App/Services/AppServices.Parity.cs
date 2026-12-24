using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>The copies of songs on SoundCloud (iOS SoundCloudFallback.swift) and waking the Spotify app (iOS SpotifyWake.swift).</summary>
public sealed partial class AppServices
{
    private SoundCloudStandIn.Memory? _standIns;

    /// <summary>Found copies are kept a week (<see cref="SoundCloudStandIn.MemoryIn"/>; in memory for demo runs).</summary>
    private SoundCloudStandIn.Memory StandIns => _standIns ??= IsDemo ? new SoundCloudStandIn.Memory(null) : SoundCloudStandIn.MemoryIn(DataDirectory);

    /// <summary>The listener asks for <paramref name="song"/> again, or (null) where songs come from changed: what the
    /// services said about copies is asked anew.</summary>
    private void ForgetAnswers(Track? song)
    {
        StandIns.ForgetNone(song?.Id);
        YouTube?.ForgetNoCopy(song?.Id);
        if (song is { Provider: ProviderId.SoundCloud }) SoundCloud?.StreamResolver.Unavailable.Forget(song.ProviderID);
    }

    /// <summary>The Main Service in effect (Settings › Playback).</summary>
    public MainService MainService => MainService.Of(Settings.Values.MainService, Settings.Values.OnlyMainService,
        id => Providers.Any(p => p.Id == id && (p.IsSignedIn || ServiceSets.WorksSignedOut(id))));

    /// <summary>It was changed, or came with a backup: the next song plays from where it does now, and the pages load again
    /// when they are opened (their services are in their keys).</summary>
    public void MainServiceChanged()
    {
        Pages.SearchPage.LastService = null;
        Player.SourcesChanged();
        Suggestions.MainServiceChanged();
    }

    /// <summary>The service <paramref name="song"/> plays from instead of its own, if that one is there.</summary>
    private ProviderId? PlaysFrom(Track song) => song.IsOwn ? null : MainService.PlaysFrom(song.Provider, ShownOnly(song)) is { } from && Has(from) ? from : null;

    /// <summary><see cref="PlayerController.PlaysElsewhere"/>: not when its own audio is on this PC.</summary>
    private bool PlaysElsewhere(Track song) => song.IsOwn ? OwnShare.PlaysElsewhere(Own.IsHere(song), Own.Links.Of(song)) : PlaysFrom(song) is not null
        && !(DownloadCenter.Shared.IsDownloaded(song) && DownloadCenter.Shared.Store.Get(DownloadStore.SongId(song)) is { Source: null });

    /// <summary>The track the player will play for a song that is still as listed: the copy from the service that plays it.
    /// Null when that one couldn't be asked.</summary>
    internal async Task<Track?> AsPlayedAsync(Track song)
    {
        if (song.Extra.ContainsKey("substituteFor") || !PlaysElsewhere(song) || Player.Substitute is not { } substitute) return song;
        try
        {
            using (YouTubeBotCheck.Background()) return await substitute(song, new PlaysElsewhereException("another service plays it")) ?? song;
        }
        catch (Exception e) when (e is ProviderException or HttpRequestException or OperationCanceledException) { return null; }
    }

    /// <summary>The copy of <paramref name="song"/> on <paramref name="service"/>, or null; throws when the service
    /// couldn't be asked.</summary>
    private async Task<Track?> CopyElsewhereAsync(Track song, ProviderId service)
    {
        if (service == ProviderId.SoundCloud)
        {
            // The copy the listener chose for this song comes first.
            if (StandInChoices.Choice(song.Id) is { } chosen && !Player.RefusedCopies.Contains(chosen.Id)) return OpenMusic.Core.Library.StandIns.StandIn(chosen, song);
            if (await SoundCloudStandIn.FindAsync(ProviderFor(ProviderId.SoundCloud), song, StandIns, text => Log.Info(text),
                    throwFailed: !ShownOnly(song), refused: Player.RefusedCopies) is { } copy) return copy;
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

    /// <summary>The SoundCloud copy of a YouTube Music song YouTube refused (age-restricted, removed or blocked here, or
    /// the bot check on this network). Null when the settings want YouTube Music only, the failure is one that may pass (a
    /// network error), or SoundCloud has no copy that plays in full. Throws when SoundCloud couldn't be asked.</summary>
    public async Task<Track?> SoundCloudCopyAsync(Track track, Exception error, bool forDownload = false)
    {
        if (track.Provider != ProviderId.YouTubeMusic || !MayStandIn(track.Provider)) return null;
        var refusal = RefusalOf(error);
        if (refusal is null && !LoadFailures.IsFinal(error)) return null;
        // Downloads pause on the bot check rather than move to SoundCloud in bulk.
        if (forDownload && refusal == YouTubeRefusal.BotCheck) return null;
        return await SoundCloudStandIn.FindAsync(ProviderFor(ProviderId.SoundCloud), track, StandIns, text => Log.Info(text), throwFailed: true,
            refused: Player.RefusedCopies);
    }

    /// <summary>Why YouTube refused a song; null for any other failure.</summary>
    private static YouTubeRefusal? RefusalOf(Exception error) =>
        YouTubeRefusals.From(error is ProviderException { Detail: { Length: > 0 } detail } pe ? $"{pe.Message} {detail}" : error.Message);

    /// <summary>Opens the Spotify app on this PC on a song's <c>spotify:</c> link, so it joins Spotify Connect (the
    /// Connect engine waits for it). False when Spotify isn't installed.</summary>
    private static Task<bool> WakeSpotifyAsync(string uri)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey("spotify");
            if (key is null) return Task.FromResult(false);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
            return Task.FromResult(true);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or System.Security.SecurityException)
        {
            Log.Info($"spotify: couldn't open the Spotify app ({e.GetType().Name})");
            return Task.FromResult(false);
        }
    }
}
