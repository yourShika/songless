using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;

namespace OpenMusic.App.Controls;

/// <summary>Earlier Queues in Playing Next: what something new replaced, each one brought back with its place and position.
/// The button only shows while there are any. iOS: the queue's … menu.</summary>
public sealed partial class SidePane
{
    private void InitEarlierQueues()
    {
        var name = Strings.T("Earlier Queues");
        ToolTipService.SetToolTip(EarlierQueuesButton, name);
        AutomationProperties.SetName(EarlierQueuesButton, name);
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        menu.Opening += (_, _) => FillEarlierQueues(menu);
        EarlierQueuesButton.Flyout = menu;
        void Show(object? sender, System.ComponentModel.PropertyChangedEventArgs? e)
        {
            if (e is null || e.PropertyName == nameof(PlayerController.EarlierQueues))
            {
                EarlierQueuesButton.Visibility = CountVisibility(App.Services.Player.EarlierQueues.Count);
                // Room for the button: the title ends before it.
                UpNextTitle.Margin = new Thickness(0, 0, EarlierQueuesButton.Visibility == Visibility.Visible ? 136 : 104, 0);
            }
        }
        Loaded += (_, _) =>
        {
            App.Services.Player.PropertyChanged -= Show;
            App.Services.Player.PropertyChanged += Show;
            Show(null, null);
        };
        Unloaded += (_, _) => App.Services.Player.PropertyChanged -= Show;
    }

    private static void FillEarlierQueues(MenuFlyout menu)
    {
        var player = App.Services.Player;
        menu.Items.Clear();
        foreach (var kept in player.EarlierQueues)
        {
            var (title, place) = Describe(kept);
            var item = new MenuFlyoutItem { Text = title, KeyboardAcceleratorTextOverride = place, MaxWidth = 460 };
            AutomationProperties.SetName(item, $"{title}, {place}");
            AutomationProperties.SetAutomationId(item, "EarlierQueue");
            item.Click += (_, _) =>
            {
                if (!Transport.PlayThere(kept.Queue, kept.CurrentIndex, kept.Position)) player.RestoreEarlierQueue(kept.Id);
            };
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) return;
        menu.Items.Add(new MenuFlyoutSeparator());
        var clear = new MenuFlyoutItem { Text = Strings.T("Clear Earlier Queues"), Icon = new FontIcon { Glyph = MediaMenus.RemoveGlyph } };
        AutomationProperties.SetAutomationId(clear, "EarlierQueuesClear");
        clear.Click += (_, _) => player.ClearEarlierQueues();
        menu.Items.Add(clear);
    }

    /// <summary>"Chill Mix · Blinding Lights" and "3 of 24": where it came from, the song it was left at, its place.</summary>
    internal static (string Title, string Place) Describe(EarlierQueue kept)
    {
        var song = kept.Current?.Track.DisplayTitle ?? "";
        var title = kept.Source is { Kind: not PlaybackContextKind.Autoplay } source
            ? $"{PlayerViewModel.ContextTitle(source)} · {song}" : song;
        return (title, Strings.F("{0} of {1}", kept.CurrentIndex + 1, kept.Queue.Count));
    }
}
