using Microsoft.UI.Xaml.Controls;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>What the player says in the notice bar: which song it skipped and why (iOS <c>player.onLoadFailure</c>).</summary>
public sealed partial class AppServices
{
    private void ReportPlaybackProblems()
    {
        Player.OnLoadFailure = (track, why) =>
        {
            Log.Info($"couldn't play {track.Provider.RawValue()} song: {why}");
            // Offline the banner above the page says why.
            if (Player.IsOnline?.Invoke() == false) return;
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
                _ => why.Split('\n', 2)[0].Trim(),
            };
            Notice(Strings.F("Skipped {0}: {1}", track.DisplayTitle, reason.Length > 90 ? reason[..87] + "…" : reason), InfoBarSeverity.Informational);
        };
        Player.OnSkippedOffline = songs =>
        {
            Log.Info($"offline: {songs.Count} songs passed over for a downloaded one");
            Notice(Strings.F("Skipped {0}: {1}", songs.Count == 1 ? songs[0].DisplayTitle : Strings.F("{0} songs", songs.Count),
                Strings.T("You're offline. Downloaded songs still play.")), InfoBarSeverity.Informational);
        };
        Player.OnAutoplayFailed = () => Notice(Strings.T("Autoplay couldn't load similar songs."), InfoBarSeverity.Informational, Strings.T("Try Again"), Player.RetryAutoplay);
    }

    private void Notice(string text, InfoBarSeverity severity, string? action = null, Action? run = null) =>
        Dispatcher.TryEnqueue(() => ShellPage.Current?.ShowNotice(text, severity, action, run));
}
