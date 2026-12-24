using Microsoft.UI.Xaml.Controls;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using OpenMusic.Providers.SoundCloud;

namespace OpenMusic.App.Services;

/// <summary>What the player says in the notice bar: which song it skipped and why (iOS <c>player.onLoadFailure</c>).</summary>
public sealed partial class AppServices
{
    private void ReportPlaybackProblems()
    {
        Player.OnLoadFailure = failure =>
        {
            var (track, why) = (failure.Track, failure.Message);
            Log.Info($"couldn't play {track.Provider.RawValue()} song: {why}");
            // Offline the banner above the page says why.
            if (failure.IsNetwork && Player.IsOnline?.Invoke() == false) return;
            if (YouTubeBotCheck.IsBotCheck(why))
            {
                Notice(Strings.T("YouTube is blocking this network for a while (too many requests). Try again later or use another network."), InfoBarSeverity.Warning);
                return;
            }
            Skipped(failure);
        };
        // The next song, before its turn: the one after it is planned now. It isn't told again when it is passed.
        Player.OnPassedOver = failure =>
        {
            Log.Info($"passed over the next song, from {failure.Track.Provider.RawValue()}: {failure.Message}");
            OwnSkips.Note(failure);
            Skipped(failure);
        };
        Player.OnStandInHeard = (entry, why) =>
        {
            Log.Info($"a copy from {entry.Track.Provider.RawValue()} plays for a {entry.PlaysFor?.Provider.RawValue()} song ({why.Message})");
            // Saved on this PC: nobody was asked.
            if (entry is not { Track.Provider: ProviderId.SoundCloud, PlaysFor.Provider: ProviderId.YouTubeMusic } || DownloadCenter.Shared.IsDownloaded(entry.Track)) return;
            Notice(RefusalOf(why) switch
            {
                YouTubeRefusal.AgeRestricted => Strings.T("From SoundCloud. Age-restricted on YouTube."),
                YouTubeRefusal.BotCheck => Strings.T("From SoundCloud. YouTube is blocking this network right now."),
                _ => Strings.T("From SoundCloud. Not available on YouTube."),
            }, InfoBarSeverity.Informational);
        };
        Player.OnSkippedOffline = songs =>
        {
            Log.Info($"offline: {songs.Count} songs passed over for a downloaded one");
            Notice(Strings.F("Skipped {0}: {1}", songs.Count == 1 ? songs[0].DisplayTitle : Strings.F("{0} songs", songs.Count),
                Strings.T("You're offline. Downloaded songs still play.")), InfoBarSeverity.Informational);
        };
        Player.OnAutoplayWithoutMatch = track => Notice(Strings.T("There's no Autoplay after files without a match."), InfoBarSeverity.Informational,
            Strings.T("Change Match…"), () => _ = Pages.OwnMatchDialog.ShowAsync(track));
        Player.OnAutoplayFailed = () => Notice(Strings.T("Autoplay couldn't load similar songs."), InfoBarSeverity.Informational, Strings.T("Try Again"), Player.RetryAutoplay);
    }

    /// <summary>One notice for a song that was skipped, or that the player stopped at. Another version is offered for one that
    /// can't play, not when it is the connection or a missing sign-in.</summary>
    private void Skipped(PlayerController.LoadFailure failure)
    {
        var text = Strings.F(failure.Skipped ? "Skipped {0}: {1}" : "Couldn't play {0}: {1}", failure.Track.DisplayTitle, Reason(failure));
        // A file has a match, not versions, and without a connection another match wouldn't help.
        if (failure is { Track.IsOwn: true, IsNetwork: true }) Notice(text, InfoBarSeverity.Informational);
        else if (failure is { Entry: not null, Track.IsOwn: true }) Notice(text, InfoBarSeverity.Informational, Strings.T("Change Match…"), () => _ = Pages.OwnMatchDialog.ShowAsync(failure.Track));
        else if (failure.Entry is null || !CantPlay(failure.Error)) Notice(text, InfoBarSeverity.Informational);
        else Notice(text, InfoBarSeverity.Informational, Strings.T("Choose Another Version"), () => ShellPage.Current?.ChooseVersion(failure.Track));
    }

    /// <summary>The song's own service has no audio of it for this PC, or isn't asked for it here.</summary>
    private static bool CantPlay(Exception? error) => LoadFailures.IsFinal(error) || error is PlaysElsewhereException;

    /// <summary>Why a song in the queue will be skipped (<see cref="PlayerController.WhyPassedOver"/>), as its notice says.</summary>
    public string? WhySkipped(QueueEntry entry)
    {
        if (Player.WhyPassedOver(entry.Uid) is not { } why) return null;
        return Reason(new PlayerController.LoadFailure(entry.PlaysFor ?? entry.Track, why.Message, why, IsNetwork: false, Skipped: true) { HasNoCopy = true });
    }

    /// <summary>The services' own reasons a listener can do something with; they are translated.</summary>
    private static readonly HashSet<string> KnownReasons =
    [
        "SoundCloud only has a 30-second preview of this song (Go+).",
        "SoundCloud has no stream this PC can play.",
        "Spotify Connect playback needs Spotify Premium.",
        "Not signed in to Spotify.",
        "No active Spotify device.",
        "No active Spotify device. Open Spotify on this PC.",
        "Spotify isn't open on any device. Open Spotify on this PC to play Spotify songs here.",
        "The Spotify device didn't answer. Play any song on it, then try again.",
    ];

    /// <summary>Why a song failed, short and in the app's language. What the service or Windows said word for word is only
    /// in the log.</summary>
    private string Reason(PlayerController.LoadFailure failure)
    {
        if (failure.IsNetwork) return Strings.T("Check your internet connection.");
        if (failure.Track.IsOwn) return App.Services.Own.Trouble(failure.Track) is { } trouble && App.Services.Own.Library.Song(failure.Track.Id) is { State: not (OwnState.Ok or OwnState.Missing) }
            ? trouble : Strings.T("File not found.");
        var service = failure.Track.Provider;
        if (CantPlay(failure.Error))
        {
            // Another service was asked for a copy, unless the settings want this one only.
            var searched = failure.HasNoCopy && MayStandIn(service);
            var refusal = service == ProviderId.YouTubeMusic ? RefusalOf(failure.Error!) : null;
            if (failure.Error is PlaysElsewhereException elsewhere && service != ProviderId.YouTubeMusic) return Strings.T(elsewhere.Message);
            if (failure.Error is SoundCloudUnavailable unavailable) return Strings.T(searched ? unavailable.NoCopyMessage : unavailable.Message);
            if (searched)
            {
                return Strings.T(service switch
                {
                    ProviderId.SoundCloud => "SoundCloud can't play this song, no copy found elsewhere.",
                    ProviderId.Spotify => "Spotify can't play this song, no copy found elsewhere.",
                    _ => refusal == YouTubeRefusal.AgeRestricted ? "Age-restricted on YouTube, no copy found elsewhere." : "Not available on YouTube, no copy found elsewhere.",
                });
            }
            if (refusal == YouTubeRefusal.AgeRestricted) return Strings.T("Age-restricted on YouTube; Songless can't play those.");
            if (refusal == YouTubeRefusal.Unavailable) return Strings.T("Not available on YouTube.");
        }
        var detail = (failure.Error as ProviderException)?.Detail ?? failure.Message;
        if (KnownReasons.Contains(detail)) return Strings.T(detail);
        if (service == ProviderId.SoundCloud && CantPlay(failure.Error)) return Strings.T("SoundCloud can't play this song.");
        return failure.Error switch
        {
            ProviderException { Kind: ProviderErrorKind.NotSignedIn } => Strings.F("Sign in to {0}", failure.Track.Provider.DisplayName()) + ".",
            ProviderException { Kind: ProviderErrorKind.RateLimited } => Strings.T("Too many requests. Try again in a moment."),
            ProviderException { Kind: ProviderErrorKind.Server or ProviderErrorKind.Decoding } or HttpRequestException =>
                Strings.F("{0} gave no usable answer.", failure.Track.Provider.DisplayName()),
            _ => Strings.F("{0} can't play it right now.", failure.Track.Provider.DisplayName()),
        };
    }

    private void Notice(string text, InfoBarSeverity severity, string? action = null, Action? run = null) =>
        Dispatcher.TryEnqueue(() => ShellPage.Current?.ShowNotice(text, severity, action, run));
}
