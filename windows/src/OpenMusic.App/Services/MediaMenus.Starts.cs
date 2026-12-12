using Microsoft.UI.Xaml.Controls;
using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>Starting a list whose songs load first, and songs added to the queue with Undo.</summary>
public static partial class MediaMenus
{
    /// <summary>Plays what <paramref name="load"/> brings, unless the listener started something else meanwhile. When it
    /// takes a moment, a notice says the songs are loading.</summary>
    private static async Task StartAsync(bool shuffled, Func<Action<IReadOnlyList<Track>, PlaybackContext>, Task> load)
    {
        var start = S.Player.BeginStart();
        var hint = DispatcherTimerLite.After(TimeSpan.FromSeconds(0.5), () =>
        {
            if (S.Player.IsLatestStart(start)) Shell.ShowNotice(T("Loading the songs…"), InfoBarSeverity.Informational);
        });
        try
        {
            await load((tracks, context) =>
            {
                if (S.Player.IsLatestStart(start)) S.Player.Play(tracks, shuffled: shuffled, context: context);
            });
        }
        finally
        {
            hint.Cancel();
        }
    }

    /// <summary>Puts songs right behind the current one and says so, with Undo.</summary>
    public static void PlayNext(IReadOnlyList<Track> tracks, string what, PlaybackContext? context = null) =>
        Queued(T("Play Next"), S.Player.PlayNext(tracks, context), Strings.F("“{0}” plays next", what));

    /// <summary>Puts songs at the end of the queue and says so, with Undo.</summary>
    public static void AddToQueue(IReadOnlyList<Track> tracks, string what, PlaybackContext? context = null) =>
        Queued(T("Add to Queue"), S.Player.AddToQueue(tracks, context), Strings.F("Added “{0}” to the queue", what));

    private static void Queued(string action, IReadOnlyList<Guid> entries, string notice)
    {
        if (entries.Count == 0)
        {
            // Nothing was playing: they play now.
            Shell.ShowNotice(notice, InfoBarSeverity.Informational);
            return;
        }
        S.Undo.Register(action, () => S.Player.Unqueue(entries, S.Undo));
        Shell.ShowNotice(notice, InfoBarSeverity.Informational, T("Undo"), () => Shell.Undo());
    }
}
