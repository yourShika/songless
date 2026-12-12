using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using OpenMusic.App.Services;
using OpenMusic.Core;

namespace OpenMusic.App.Controls;

/// <summary>win-flow: a playlist's Flow switch (playlist pages and Songless playlists). On, its songs flow into each other
/// when played from it, and its rows show tempos and the transitions between them.</summary>
public static class FlowToggle
{
    public static ToggleButton Make(TrackList list, Func<PlaybackContext?> context)
    {
        var label = Strings.T("Flow");
        var button = new ToggleButton
        {
            MinWidth = 96,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { new FontIcon { Glyph = "", FontSize = 14 }, new TextBlock { Text = label } },
            },
        };
        AutomationProperties.SetName(button, label);
        AutomationProperties.SetAutomationId(button, "PlaylistFlow");
        ToolTipService.SetToolTip(button, Strings.T("Songs in this playlist flow into each other like a mix. Each row shows its tempo and the transition into the next song."));
        button.Click += (_, _) =>
        {
            if (context() is not { } c) return;
            var on = button.IsChecked == true;
            App.Services.Flow.SetFlow(on, c);
            list.Flow = on;
        };
        Sync(button, list, context());
        return button;
    }

    /// <summary>The switch and the rows as the settings have them for <paramref name="context"/> (a page shows another
    /// playlist).</summary>
    public static void Sync(ToggleButton button, TrackList list, PlaybackContext? context)
    {
        var on = context is not null && App.Services.Flow.IsFlowOn(context);
        button.IsChecked = on;
        button.IsEnabled = context is not null;
        list.Flow = on;
    }
}
