using OpenMusic.Core;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Services;

/// <summary>Play from SoundCloud Instead (iOS SoundCloudFallback.swift) and waking the Spotify app (iOS SpotifyWake.swift).</summary>
public sealed partial class AppServices
{
    private SoundCloudStandIn.Memory? _standIns;

    /// <summary>Found copies and "none" are kept a week (<c>soundcloud-standins-2.json</c>: the first file also had copies only SoundCloud's own apps play; in memory for demo runs).</summary>
    private SoundCloudStandIn.Memory StandIns => _standIns ??= new SoundCloudStandIn.Memory(IsDemo ? null : Path.Combine(DataDirectory, "soundcloud-standins-2.json"));

    /// <summary>The SoundCloud copy of a YouTube Music song YouTube refused (age-restricted, removed or blocked here, or
    /// the bot check on this network), with a notice saying why. Null when Play from SoundCloud Instead is off, the
    /// failure is another kind (a network error), or SoundCloud has no copy that plays in full.</summary>
    public async Task<Track?> SoundCloudCopyAsync(Track track, Exception error, bool forDownload = false)
    {
        if (!Settings.Values.SoundCloudStandIn || track.Provider != ProviderId.YouTubeMusic || !Has(ProviderId.SoundCloud)) return null;
        var message = error is ProviderException { Detail: { Length: > 0 } detail } pe ? $"{pe.Message} {detail}" : error.Message;
        if (YouTubeRefusals.From(message) is not { } refusal) return null;
        // Downloads pause on the bot check rather than move to SoundCloud in bulk.
        if (forDownload && refusal == YouTubeRefusal.BotCheck) return null;
        var stand = await SoundCloudStandIn.FindAsync(ProviderFor(ProviderId.SoundCloud), track, StandIns, text => Log.Info(text));
        if (stand is null || forDownload) return stand;
        var text = refusal switch
        {
            YouTubeRefusal.AgeRestricted => Strings.T("From SoundCloud. Age-restricted on YouTube."),
            YouTubeRefusal.BotCheck => Strings.T("From SoundCloud. YouTube is blocking this network right now."),
            _ => Strings.T("From SoundCloud. Not available on YouTube."),
        };
        Dispatcher.TryEnqueue(() => ShellPage.Current?.ShowNotice(text, InfoBarSeverity.Informational));
        return stand;
    }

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
