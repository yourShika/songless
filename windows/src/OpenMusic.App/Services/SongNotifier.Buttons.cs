using OpenMusic.Core;
using OpenMusic.Core.Support;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace OpenMusic.App.Services;

/// <summary>Like and Next on the song notification. They act while the window stays where it is.</summary>
internal sealed partial class SongNotifier
{
    public static SongNotifier? Current { get; private set; }

    /// <summary>The song the notification is about: Like means this one, also when the next has started since.</summary>
    private Track? _shownTrack;

    private static string SongId(Track track) => AppServices.PageId(track.Provider, track.Id);

    private void AddButtons(AppNotificationBuilder builder, Track track)
    {
        _shownTrack = track;
        // A song known to be liked needs no Like (and the button never takes one away).
        if (MediaMenus.CanLikeOn(track.Provider) && !IsLiked(track))
            builder.AddButton(new AppNotificationButton(Strings.T("Like"))
                .AddArgument(NotificationActions.Key, NotificationActions.Name(NotificationAction.Like))
                .AddArgument(NotificationActions.SongKey, SongId(track)));
        builder.AddButton(new AppNotificationButton(Strings.T("Next"))
            .AddArgument(NotificationActions.Key, NotificationActions.Name(NotificationAction.Next))
            .AddArgument(NotificationActions.SongKey, SongId(track)));
    }

    private static bool IsLiked(Track track) =>
        LikedSongs.IsLiked(track) || (App.Services.Player.Current?.Id == track.Id && App.Services.PlayerViewModel.IsLiked);

    private void Invoked(AppNotificationActivatedEventArgs args)
    {
        // The button of a question (Ask), not of the song notification.
        if (args.Arguments.ContainsKey("answer"))
        {
            App.Services.Dispatcher.TryEnqueue(() => Interlocked.Exchange(ref _answer, null)?.Invoke());
            return;
        }
        if (args.Arguments.TryGetValue("open", out var page))
        {
            App.Services.Dispatcher.TryEnqueue(() =>
            {
                App.MainWindow?.BringToFront();
                ShellPage.Current.Navigate(page);
            });
            return;
        }
        var (action, song) = NotificationActions.Read(args.Arguments);
        App.Services.Dispatcher.TryEnqueue(() => Run(action, song));
    }

    internal void Run(NotificationAction action, string? song)
    {
        Log.Info($"notifications: {action}");
        switch (action)
        {
            case NotificationAction.Next:
                // The song it was about is over already: Next would skip one nobody has seen.
                if (_player.Current is { } now && SongId(now) == song) _player.Next();
                break;
            case NotificationAction.Like:
                if (_shownTrack is not { } track || SongId(track) != song || IsLiked(track)) break;
                // The playing song's heart follows at once.
                if (_player.Current?.Id == track.Id) _ = App.Services.PlayerViewModel.ToggleLike();
                else _ = MediaMenus.SetLikedAsync(track, true);
                break;
            default:
                App.MainWindow?.BringToFront();
                break;
        }
    }

#if DEBUG
    /// <summary>Debug self-test: a button on the notification about the song playing now (demo runs show none).</summary>
    internal void TestClick(NotificationAction action)
    {
        // What Windows would get; built here, shown nowhere.
        var builder = new AppNotificationBuilder().AddText("Test");
        AddButtons(builder, _player.Current!);
        Log.Info($"selftest: notification {builder.BuildNotification().Payload}");
        _shownTrack = _player.Current!;
        Run(action, SongId(_shownTrack));
    }
#endif

    /// <summary>When Songless quits: a notification left behind would offer buttons with nothing to act on.</summary>
    public void Clear()
    {
        if (_registered != true) return;
        try
        {
            _ = AppNotificationManager.Default.RemoveAllAsync();
        }
        catch (Exception e)
        {
            Log.Info($"notifications: couldn't remove ({e.GetType().Name})");
        }
    }
}
