using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core.Library;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Pages;

/// <summary>Home's card for the Recap of the last week or month: there at the start of the next one until it is closed.
/// Looked up in the play log only (a moment's work), when Home opens and when plays arrive.</summary>
public sealed partial class ShelvesPage
{
    /// <summary>Another day for the self-test's pictures.</summary>
    internal static DateTimeOffset? TestNow;
    private RecapSpan? _recapShown;
    private Border RecapSlot => Suggestions.Recap;
    private bool _recapQueued;

    private void WatchRecap()
    {
        Loaded += (_, _) =>
        {
            App.Services.PlayLog.Changed += QueueRecap;
            QueueRecap();
        };
        Unloaded += (_, _) => App.Services.PlayLog.Changed -= QueueRecap;
    }

    private void QueueRecap()
    {
        if (_recapQueued) return;
        _recapQueued = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _recapQueued = false;
            DrawRecap();
        });
    }

    private void DrawRecap()
    {
        var values = App.Services.Settings.Values;
        var span = IsHome && values.HomeStats ? RecapSpan.DueYear(App.Services.PlayLog.Plays, values.RecapsClosed, TestNow ?? DateTimeOffset.Now) : null;
        if (span == _recapShown) return;
        _recapShown = span;
        RecapSlot.Child = span is null ? null : RecapCards.Closable(span, () =>
        {
            values.RecapsClosed.Remove(span.Id);
            values.RecapsClosed.Add(span.Id);
            if (values.RecapsClosed.Count > 10) values.RecapsClosed.RemoveAt(0);
            App.Services.Settings.Save();
            DrawRecap();
        });
        RecapSlot.Visibility = span is null ? Visibility.Collapsed : Visibility.Visible;
        Suggestions.Place();
    }
}
