using System.ComponentModel;
using OpenMusic.Core;
using Microsoft.UI.Xaml;

namespace OpenMusic.App.Services;

/// <summary>
/// Spotify's recently played songs join History (iOS SpotifyHistory.swift): the ones Spotify played on its own, on
/// another device or while Songless was closed. At launch, when Spotify signs in and when the window comes to the front,
/// at most every two minutes. What the listener took out of History stays out (<see cref="OpenMusic.Core.Library.HistoryForgetting"/>),
/// and plays inside a private session are left out.
/// </summary>
public static class SpotifyHistory
{
    public static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(2);
    private static DateTime? _last;
    private static bool _running;

    public static void Start(AppServices services, Window window)
    {
        // Removals and clears are remembered for the next backfill.
        var inner = services.Player.OnHistoryRemoved;
        services.Player.OnHistoryRemoved = removed =>
        {
            inner?.Invoke(removed);
            var forgetting = services.Settings.Values.HistoryForgetting;
            if (services.Player.RecentlyPlayed.Count == 0) forgetting.ForgetAll(DateTimeOffset.UtcNow);
            else forgetting.Forget(removed);
            services.Settings.Save();
        };
        if (services.Spotify is not { } spotify) return;
        spotify.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IMusicProvider.AuthStatus) && spotify.AuthStatus.IsSignedIn) services.Dispatcher.TryEnqueue(() => Backfill(services));
        };
        window.Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated) Backfill(services);
        };
        Backfill(services);
    }

    public static async void Backfill(AppServices services)
    {
        if (services.Spotify is not { } spotify || !spotify.AuthStatus.IsSignedIn || _running) return;
        if (_last is { } last && DateTime.UtcNow - last < MinInterval) return;
        _last = DateTime.UtcNow;
        _running = true;
        try
        {
            var plays = await spotify.RecentPlaysAsync(50);
            var forgetting = services.Settings.Values.HistoryForgetting;
            var kept = plays.Where(p => !forgetting.IsForgotten(p) && !services.Private.Covers(p.PlayedAt)).ToList();
            // Only plays History doesn't show yet (same song within 10 minutes counts as shown).
            var known = services.Player.RecentlyPlayed;
            var fresh = kept.Where(p => !known.Any(k => k.Track.Id == p.Track.Id && Math.Abs((k.PlayedAt - p.PlayedAt).TotalMinutes) < 10)).ToList();
            if (fresh.Count > 0) services.Player.MergeHistory(fresh);
            Log.Info($"spotify: recently played for History: {plays.Count}, {fresh.Count} new");
        }
        catch (Exception e)
        {
            Log.Info($"spotify: recently played for History: {Log.Redact(e.Message)}");
        }
        finally
        {
            _running = false;
        }
    }
}
