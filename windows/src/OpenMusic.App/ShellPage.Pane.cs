using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml;

namespace OpenMusic.App;

/// <summary>The right pane's width: dragged at its edge, remembered (Controls/PaneGrip).</summary>
public sealed partial class ShellPage
{
    /// <summary>What a page keeps beside the pane.</summary>
    private const double MinPageWidth = 420;

    private void InitPaneWidth()
    {
        var grip = new PaneGrip { PaneWidthNow = () => SidePane.Width };
        grip.Resized += (width, done) => ResizePane(width, done);
        grip.ResetRequested += ResetPaneWidth;
        SidePane.AddGrip(grip);
    }

    /// <summary>The pane at <paramref name="width"/>, as far as there is room; <paramref name="done"/>: remembered.</summary>
    internal void ResizePane(double width, bool done)
    {
        App.Services.Settings.Values.PaneWidth = PaneWidth.Keep(width);
        SidePane.Width = PaneWidthIn(ActualWidth);
        if (!done) return;
        App.Services.Settings.Save();
        LayoutForWidth(ActualWidth);
    }

    internal double PaneWidthNow => SidePane.Width;

    internal void ResetPaneWidth()
    {
        App.Services.Settings.Values.PaneWidth = null;
        App.Services.Settings.Save();
        LayoutForWidth(ActualWidth);
    }

    /// <summary>The pane's width in a window <paramref name="width"/> wide. Never chosen: 360, or 300 beside a player in a
    /// narrow window.</summary>
    private double PaneWidthIn(double width)
    {
        var player = IsNowPlayingOpen || IsRemoteNowPlayingOpen;
        var standard = player && width < 1100 ? 300 : (double)Application.Current.Resources["SidePaneWidth"];
        // Over the page (a narrow window): a strip of it stays, to see where one is.
        if (PaneLiesOver(width, player)) return PaneWidth.For(App.Services.Settings.Values.PaneWidth, standard, width - 2 * CompactNavigation);
        var beside = player ? _navigationBeside : width >= Nav.ExpandedModeThresholdWidth;
        var navigation = beside && Nav.IsPaneOpen ? Nav.OpenPaneLength : CompactNavigation;
        return PaneWidth.For(App.Services.Settings.Values.PaneWidth, standard, width - navigation - (player ? MinPlayerWidth : MinPageWidth));
    }

    private static bool PaneLiesOver(double width, bool player) =>
        player ? width < CompactNavigation + 300 + MinPlayerWidth : width < 900;
}
