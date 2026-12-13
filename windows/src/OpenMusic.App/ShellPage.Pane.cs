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
        grip.Dragged += DragPane;
        grip.Released += ReleasePane;
        grip.ResetRequested += ResetPaneWidth;
        SidePane.AddGrip(grip);
    }

    /// <summary>The width being dragged: shown, but not chosen yet.</summary>
    private double? _paneDrag;

    /// <summary>The pane at <paramref name="width"/>, as far as there is room.</summary>
    internal void DragPane(double width)
    {
        _paneDrag = PaneWidth.Keep(width);
        SidePane.Width = PaneWidthIn(ActualWidth);
    }

    /// <summary>Let go: the width is remembered if it changed since the pane was <paramref name="before"/> wide.</summary>
    internal void ReleasePane(double before)
    {
        _paneDrag = null;
        var values = App.Services.Settings.Values;
        var chosen = PaneWidth.Chosen(values.PaneWidth, before, SidePane.Width);
        if (chosen != values.PaneWidth)
        {
            values.PaneWidth = chosen;
            App.Services.Settings.Save();
        }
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
        var chosen = _paneDrag ?? App.Services.Settings.Values.PaneWidth;
        var standard = player && width < 1100 ? 300 : (double)Application.Current.Resources["SidePaneWidth"];
        // Over the page (a narrow window): a strip of it stays, to see where one is.
        if (PaneLiesOver(width, player)) return PaneWidth.For(chosen, standard, width - 2 * CompactNavigation);
        var beside = player ? _navigationBeside : width >= Nav.ExpandedModeThresholdWidth;
        var navigation = beside && Nav.IsPaneOpen ? Nav.OpenPaneLength : CompactNavigation;
        return PaneWidth.For(chosen, standard, width - navigation - (player ? MinPlayerWidth : MinPageWidth));
    }

    private static bool PaneLiesOver(double width, bool player) =>
        player ? width < CompactNavigation + 300 + MinPlayerWidth : width < 900;
}
