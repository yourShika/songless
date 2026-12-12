using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using Windows.UI.Core;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Settings › General: the tray, song notifications and system-wide hotkeys (Windows only).</summary>
public sealed partial class SettingsPage
{
    private static string GeneralSummary() => $"{T("Close to Tray")}, {T("Song Notifications")}, {T("Start with Windows")}, {T("Global Hotkeys")}";

    private void BuildGeneralPage()
    {
        var values = S.Settings.Values;
        Body.Children.Add(Header(T("Tray")));
        Body.Children.Add(Card("", T("Close to Tray"), F("Closing the window keeps {0} playing in the notification area. Quit from the tray icon's menu.", ProductInfo.Name),
            Toggle(values.CloseToTray, on => { values.CloseToTray = on; S.Settings.Save(); }, "CloseToTraySwitch")));
        Body.Children.Add(Card("", T("Minimize to Tray"), T("Minimizing hides the window to the notification area instead of the taskbar."),
            Toggle(values.MinimizeToTray, on => { values.MinimizeToTray = on; S.Settings.Save(); }, "MinimizeToTraySwitch")));

        Body.Children.Add(Header(T("Notifications")));
        Body.Children.Add(Card("", T("Song Notifications"), F("When the song changes while {0} is minimized or in the tray, show it in a notification.", ProductInfo.Name),
            Toggle(values.SongNotifications, on => { values.SongNotifications = on; S.Settings.Save(); }, "SongNotificationsSwitch")));

        BuildOverlaySection();
        BuildGameModeSection();
        BuildAutostart(values);

        Body.Children.Add(Header(T("Global Hotkeys")));
        var list = new StackPanel { Spacing = 4 };
        var allowed = GlobalHotkeys.Current?.Allowed ?? false;
        var caption = allowed
            ? F("Control {0} from any app with these keys, also while it's in the background. The media keys on your keyboard work without them.", ProductInfo.Name)
            : T("Off in demo runs.");
        Body.Children.Add(Card("", T("Global Hotkeys"), caption,
            Toggle(values.GlobalHotkeys, on =>
            {
                values.GlobalHotkeys = on;
                S.Settings.Save();
                list.Opacity = on ? 1 : 0.5;
            }, "GlobalHotkeysSwitch")));
        list.Opacity = values.GlobalHotkeys ? 1 : 0.5;
        foreach (var action in HotkeyGesture.Actions) list.Children.Add(HotkeyRow(action));
        Body.Children.Add(list);
    }

    private static string HotkeyTitle(HotkeyAction action) => action switch
    {
        HotkeyAction.PlayPause => T("Play or Pause"),
        HotkeyAction.Next => T("Next Song"),
        HotkeyAction.Previous => T("Previous Song"),
        HotkeyAction.Like => T("Like or Unlike"),
        HotkeyAction.VolumeUp => T("Volume Up"),
        HotkeyAction.VolumeDown => T("Volume Down"),
        HotkeyAction.WhatsPlaying => T("Show What's Playing"),
        HotkeyAction.Back10 => T("Back 10 Seconds"),
        HotkeyAction.Forward10 => T("Forward 10 Seconds"),
        HotkeyAction.Shuffle => T("Shuffle On or Off"),
        HotkeyAction.MiniPlayer => T("Mini Player"),
        _ => action.ToString(),
    };

    /// <summary>One action: its keys in a box that records the next combination pressed, and Reset.</summary>
    private FrameworkElement HotkeyRow(HotkeyAction action)
    {
        var values = S.Settings.Values;
        var name = HotkeyGesture.SettingName(action);
        string Current() => values.Hotkeys.TryGetValue(name, out var saved) ? saved : HotkeyGesture.Default(action).ToString();
        var status = new TextBlock { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap };
        var box = new TextBox { IsReadOnly = true, Width = 200, PlaceholderText = T("None"), IsSpellCheckEnabled = false };
        AutomationProperties.SetAutomationId(box, "Hotkey-" + name);
        AutomationProperties.SetName(box, HotkeyTitle(action));
        void Show()
        {
            box.Text = Shortcuts.KeysText(Current());
            var taken = GlobalHotkeys.Current?.Failures.ContainsKey(action) == true;
            status.Text = taken ? T("Another app uses these keys.") : T("Click the box, then press the keys. Backspace clears them.");
        }
        void Save(string text)
        {
            values.Hotkeys[name] = text;
            S.Settings.Save();
            Show();
        }
        // Our own hotkeys would swallow the keys being pressed: they're off while the box listens.
        box.GotFocus += (_, _) => GlobalHotkeys.Current?.Suspend();
        box.LostFocus += (_, _) => GlobalHotkeys.Current?.Resume();
        box.PreviewKeyDown += (_, e) =>
        {
            var key = (uint)e.Key;
            if (e.Key is VirtualKey.Tab) return;
            e.Handled = true;
            if (e.Key is VirtualKey.Back or VirtualKey.Delete)
            {
                Save("");
                return;
            }
            if (e.Key is VirtualKey.Escape || HotkeyGesture.IsModifierKey(key)) return;
            var mods = HotkeyModifiers.None;
            if (Down(VirtualKey.Control)) mods |= HotkeyModifiers.Control;
            if (Down(VirtualKey.Menu)) mods |= HotkeyModifiers.Alt;
            if (Down(VirtualKey.Shift)) mods |= HotkeyModifiers.Shift;
            if (Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows)) mods |= HotkeyModifiers.Windows;
            var gesture = new HotkeyGesture(mods, key);
            if (!gesture.IsValid)
            {
                status.Text = T("Use Ctrl, Alt, Shift or Win with a key.");
                return;
            }
            Save(gesture.ToString());
        };
        var reset = new Button { Content = T("Reset"), MinWidth = 72 };
        AutomationProperties.SetAutomationId(reset, "HotkeyReset-" + name);
        reset.Click += (_, _) =>
        {
            values.Hotkeys.Remove(name);
            S.Settings.Save();
            Show();
        };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(box);
        right.Children.Add(reset);
        Show();
        if (GlobalHotkeys.Current is { } hotkeys)
        {
            void Refresh() => DispatcherQueue.TryEnqueue(Show);
            hotkeys.Changed += Refresh;
            box.Unloaded += (_, _) => hotkeys.Changed -= Refresh;
        }
        return Card("", HotkeyTitle(action), status, right, "HotkeyRow-" + name);
    }

    private static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
}
