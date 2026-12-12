using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Settings › General › Start with Windows: the switch shows what Windows will do, also after the listener
/// changed it in Task Manager.</summary>
public sealed partial class SettingsPage
{
    private void BuildAutostart(AppSettings.Data values)
    {
        Body.Children.Add(Header(T("Start with Windows")));
        var place = new StackPanel { Spacing = 4 };
        Body.Children.Add(place);
        Autostart.Status? drawn = null;
        void Draw()
        {
            var state = AutostartRegistry.Current.State;
            if (state == drawn) return;
            drawn = state;
            place.Children.Clear();
            var blocked = state == Autostart.Status.BlockedByWindows;
            FrameworkElement right;
            if (blocked)
            {
                // Only Windows can undo what was turned off there.
                right = Plain(T("Open Startup Apps"), "OpenStartupApps", async () => await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:startupapps")));
            }
            else
            {
                var toggle = Toggle(state == Autostart.Status.On, SetAutostart, "AutostartSwitch");
                AutomationProperties.SetName(toggle, T("Start with Windows"));
                right = toggle;
            }
            place.Children.Add(Card("\uE7E8", T("Start with Windows"), blocked
                ? F("Turned off in Windows: under Startup Apps or in Task Manager. Turn {0} on there to start it with Windows.", ProductInfo.Name)
                : state == Autostart.Status.OtherCopy
                ? F("Another copy of {0} on this PC starts with Windows. Turn this on to start this one instead.", ProductInfo.Name)
                : F("{0} starts when you sign in and waits in the notification area, without opening its window.", ProductInfo.Name), right, "AutostartCard"));
            if (state != Autostart.Status.On) return;
            var play = Toggle(values.AutostartPlay, on => { values.AutostartPlay = on; S.Settings.Save(); }, "AutostartPlaySwitch");
            AutomationProperties.SetName(play, T("Go On Playing"));
            place.Children.Add(Card("\uE768", T("Go On Playing"), T("After starting with Windows, the music goes on where it stopped last time."), play, "AutostartPlayCard"));
        }
        void SetAutostart(bool on)
        {
            try
            {
                if (on) AutostartRegistry.Current.TurnOn();
                else AutostartRegistry.Current.TurnOff();
            }
            catch (Exception e)
            {
                Log.Error($"autostart: couldn't change the entry: {e.GetType().Name}");
                ShellPage.Current.ShowNotice(T("Windows didn't let Songless change this."), InfoBarSeverity.Error);
            }
            // Not while the switch's own event runs: it goes away with the card.
            DispatcherQueue.TryEnqueue(() =>
            {
                drawn = null;
                Draw();
                (place.Children.OfType<Grid>().FirstOrDefault()?.Children.OfType<Control>().FirstOrDefault())?.Focus(FocusState.Programmatic);
            });
        }
        Draw();
        // Back from Windows' settings: shows what was chosen there.
        if (App.MainWindow is not { } window) return;
        void Look(object sender, WindowActivatedEventArgs e)
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated) Draw();
        }
        window.Activated += Look;
        place.Unloaded += (_, _) => window.Activated -= Look;
    }
}
