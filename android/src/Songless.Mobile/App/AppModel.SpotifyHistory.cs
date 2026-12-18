using Avalonia.Threading;
using OpenMusic.Core;

namespace Songless.Mobile.App;

/// <summary>Spotify's recently played songs join History (iOS SpotifyHistory.swift, Windows SpotifyHistory.cs): the ones
/// Spotify played on its own, on another device or while Songless was closed. When the app opens or comes back to the front
/// and when Spotify signs in, at most every two minutes. What the listener took out of History stays out
/// (<see cref="OpenMusic.Core.Library.HistoryForgetting"/>), and plays inside a Private Session are left out.</summary>
public sealed partial class AppModel
{
    private static readonly TimeSpan HistoryBackfillGap = TimeSpan.FromMinutes(2);
    private DateTime? _historyBackfilled;
    private bool _historyBackfilling;

    private void SetUpSpotifyHistory()
    {
        // Removals and clears are remembered for the next backfill.
        var inner = Player.OnHistoryRemoved;
        Player.OnHistoryRemoved = removed =>
        {
            inner?.Invoke(removed);
            if (Player.RecentlyPlayed.Count == 0) Settings.HistoryForgetting.ForgetAll(DateTimeOffset.UtcNow);
            else Settings.HistoryForgetting.Forget(removed);
            Settings.Save();
        };
        if (Spotify is not { } spotify) return;
        spotify.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IMusicProvider.AuthStatus) && spotify.AuthStatus.IsSignedIn) Dispatcher.UIThread.Post(BackfillHistory);
        };
    }

    /// <summary>Spotify's last 50 plays that History doesn't show yet (the same song within 10 minutes counts as shown).</summary>
    public async void BackfillHistory()
    {
        if (IsDemo || Spotify is not { } spotify || !spotify.AuthStatus.IsSignedIn || _historyBackfilling) return;
        if (_historyBackfilled is { } last && DateTime.UtcNow - last < HistoryBackfillGap) return;
        _historyBackfilled = DateTime.UtcNow;
        _historyBackfilling = true;
        try
        {
            var plays = await spotify.RecentPlaysAsync(50);
            var forgetting = Settings.HistoryForgetting;
            var kept = plays.Where(p => !forgetting.IsForgotten(p) && !Private.Covers(p.PlayedAt)).ToList();
            var known = Player.RecentlyPlayed;
            var fresh = kept.Where(p => !known.Any(k => k.Track.Id == p.Track.Id && Math.Abs((k.PlayedAt - p.PlayedAt).TotalMinutes) < 10)).ToList();
            if (fresh.Count > 0) Player.MergeHistory(fresh);
            Log.Info($"spotify: recently played for History: {plays.Count}, {fresh.Count} new");
        }
        catch (Exception e)
        {
            Log.Info($"spotify: recently played for History: {e.GetType().Name}");
        }
        finally
        {
            _historyBackfilling = false;
        }
    }
}
