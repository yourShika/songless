using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

// win-n-data: the Private Session row on top of Settings (iOS SettingsView's PrivateSessionMenu): a menu to start it for
// a while, or to end it; the button says whether it's on and until when.
public sealed partial class SettingsPage
{
    private static FrameworkElement PrivateSessionCard()
    {
        var button = new DropDownButton { MinWidth = 120 };
        AutomationProperties.SetAutomationId(button, "PrivateSessionButton");
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            foreach (var item in ShellPage.PrivateSessionItems())
            {
                // Here the lengths go straight in the menu, not one level down.
                if (item is MenuFlyoutSubItem sub)
                    foreach (var child in sub.Items.ToList()) { sub.Items.Remove(child); menu.Items.Add(child); }
                else menu.Items.Add(item);
            }
        };
        button.Flyout = menu;
        void Update()
        {
            var session = S.Private;
            button.Content = !session.IsOn ? T("Off") : ShellPage.PrivateUntilText(session) ?? T("On");
        }
        Update();
        void Changed() => button.DispatcherQueue.TryEnqueue(Update);
        button.Loaded += (_, _) => S.Private.Changed += Changed;
        button.Unloaded += (_, _) => S.Private.Changed -= Changed;
        return Card(ShellPage.PrivateGlyph, T("Private Session"),
            T("While it's on, songs you play don't go to History, Stats or your Discord status."), button, "PrivateSessionCard");
    }
}
