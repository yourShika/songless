using OpenMusic.App.Controls;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Services;

/// <summary>A page that can be loaded again: F5 and its Refresh button.</summary>
public interface IRefreshable
{
    Task RefreshAsync();
}

/// <summary>A page with a find box of its own: Ctrl+F goes there.</summary>
public interface IFindable
{
    /// <summary>Puts the cursor into the page's find box. False when it's there already, or not shown.</summary>
    bool Find();
}

/// <summary>When pages ask their service again without being told to.</summary>
public static class Refresh
{
    /// <summary>What's kept under <paramref name="key"/> is older than <see cref="KeptItems.MaxAge"/>, and asking is
    /// possible now: not offline, not while YouTube's bot check holds background requests back.</summary>
    /// <param name="orMissing">For a page that shows its content already: due too when nothing is kept (any more).</param>
    public static bool IsDue(string key, bool orMissing = false) =>
        (App.Services.Cache.IsStale(key) || (orMissing && App.Services.Cache.IsMissing(key))) && DownloadCenter.Shared.IsOnline && !YouTubeBotCheck.IsPaused;

    /// <summary>Asking for <paramref name="key"/> failed: a page that shows its content already waits a little before it
    /// asks again. Not when the PC was offline: then it asks as soon as it's back.</summary>
    public static void Missed(string key)
    {
        if (DownloadCenter.Shared.IsOnline) App.Services.Cache.NoteMissed(key);
    }
}

/// <summary>The Refresh button of a page: a ring turns in it while the page loads again (F5 runs it too).</summary>
public sealed class RefreshButton
{
    private readonly Func<Task> _refresh;
    private readonly FontIcon _icon = new() { Glyph = "\uE72C", FontSize = 14 };
    private readonly ProgressRing _ring = new() { Width = 14, Height = 14, IsActive = false, Visibility = Visibility.Collapsed };
    private bool _running;

    public Button View { get; }

    public RefreshButton(Func<Task> refresh)
    {
        _refresh = refresh;
        View = new Button { Content = new Grid { Children = { _icon, _ring } } };
        AutomationProperties.SetName(View, Strings.T("Refresh"));
        AutomationProperties.SetAutomationId(View, "PageRefresh");
        ToolTipService.SetToolTip(View, Shortcuts.Tip(Strings.T("Refresh"), "refresh"));
        View.Click += (_, _) => _ = RunAsync();
    }

    public async Task RunAsync()
    {
        if (_running) return;
        _running = true;
        _icon.Opacity = 0;
        _ring.Visibility = Visibility.Visible;
        _ring.IsActive = true;
        try
        {
            await _refresh();
        }
        finally
        {
            _running = false;
            _icon.Opacity = 1;
            _ring.IsActive = false;
            _ring.Visibility = Visibility.Collapsed;
        }
    }
}
