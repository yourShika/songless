using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

public sealed partial class AppModel
{
    private ScreenKeeper? _screen;
    public ScreenKeeper Screen => _screen ??= new ScreenKeeper(this);

    // MARK: The end of a Private Session

    private DispatcherTimer? _privateEnd;

    /// <summary>One timer while a session with an end runs, none otherwise.</summary>
    private void WatchPrivateEnd()
    {
        _privateEnd?.Stop();
        if (Private.Until is not { } until || until >= PrivateSession.Forever) return;
        // Early (the clock was changed) it just waits again.
        _privateEnd ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => { if (!Private.Refresh()) WatchPrivateEnd(); });
        var wait = until - DateTimeOffset.UtcNow + TimeSpan.FromSeconds(1);
        _privateEnd.Interval = wait < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait > TimeSpan.FromDays(20) ? TimeSpan.FromDays(20) : wait;
        _privateEnd.Start();
    }

    // MARK: Play from SoundCloud Instead (SoundCloudFallback.swift)

    private SoundCloudStandIn.Memory? _standIns;
    private SoundCloudStandIn.Memory SoundCloudStandIns =>
        _standIns ??= new SoundCloudStandIn.Memory(IsDemo ? null : Path.Combine(Platform.Current.DataDirectory, "soundcloud-standins-2.json"));

    /// <summary>The SoundCloud copy of a song YouTube refused (age-restricted, removed, blocked here, or its check for bots
    /// on this network), and why in a toast. Null when that is off, it failed otherwise, or there is no copy that plays in
    /// full.</summary>
    private async Task<Track?> SoundCloudCopyAsync(Track track, Exception error)
    {
        if (!Settings.SoundCloudStandIn || Provider(ProviderId.SoundCloud) is not { } soundCloud) return null;
        var message = error is ProviderException { Detail: { Length: > 0 } detail } ? $"{error.Message} {detail}" : error.Message;
        if (YouTubeRefusals.From(message) is not { } refusal) return null;
        if (await SoundCloudStandIn.FindAsync(soundCloud, track, SoundCloudStandIns, Log.Info) is not { } copy) return null;
        Dispatcher.UIThread.Post(() => Show(L.T(refusal switch
        {
            YouTubeRefusal.AgeRestricted => "From SoundCloud. Age-restricted on YouTube.",
            YouTubeRefusal.BotCheck => "From SoundCloud. YouTube is blocking this network right now.",
            _ => "From SoundCloud. Not available on YouTube.",
        }), "arrow.triangle.2.circlepath"));
        return copy;
    }

    // MARK: Shortcuts on the app's icon

    /// <summary>Held down, the icon offers these; said in the app's own language.</summary>
    private static void OfferShortcuts() => Platform.Current.SetShortcuts(
    [
        new("continue", L.T("Continue Listening"), "songless://continue", Shortcut.Draw("play.fill")),
        new("mix", L.T("Your Mix"), "songless://yourmix", Shortcut.Draw("sparkles")),
        new("liked", L.T("Liked Songs"), "songless://liked?shuffle=1", Shortcut.Draw("heart.fill")),
        new("search", L.T("Search"), "search", Shortcut.Draw("magnifyingglass")),
    ]);
}
