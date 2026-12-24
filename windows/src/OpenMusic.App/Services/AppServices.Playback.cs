using Microsoft.UI.Xaml.Controls;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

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
            var refusal = track.Provider == ProviderId.YouTubeMusic || YouTubeBotCheck.IsBotCheck(why) ? YouTubeRefusals.From(why) : null;
            if (refusal == YouTubeRefusal.BotCheck)
            {
                Notice(Strings.T("YouTube is blocking this network for a while (too many requests). Try again later or use another network."), InfoBarSeverity.Warning);
                return;
            }
            var reason = refusal switch
            {
                YouTubeRefusal.AgeRestricted => Strings.T("Age-restricted on YouTube; Songless can't play those."),
                YouTubeRefusal.Unavailable => Strings.T("Not available on YouTube."),
                _ => Reason(failure),
            };
            Notice(Strings.F(failure.Skipped ? "Skipped {0}: {1}" : "Couldn't play {0}: {1}", track.DisplayTitle, reason), InfoBarSeverity.Informational);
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
    private static string Reason(PlayerController.LoadFailure failure)
    {
        if (failure.IsNetwork) return Strings.T("Check your internet connection.");
        if (failure.Track.IsOwn) return App.Services.Own.Trouble(failure.Track) is { } trouble && App.Services.Own.Library.Song(failure.Track.Id) is { State: not (OwnState.Ok or OwnState.Missing) }
            ? trouble : Strings.T("File not found.");
        var detail = (failure.Error as ProviderException)?.Detail ?? failure.Message;
        if (KnownReasons.Contains(detail)) return Strings.T(detail);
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
