using System.Globalization;
using OpenMusic.App.Interop;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Settings › General › Overlay, the new song over other apps, and Game Mode.</summary>
public sealed partial class SettingsPage
{
    private void BuildOverlaySection()
    {
        var values = S.Settings.Values;
        Body.Children.Add(Header(T("Overlay at a Song Change")));
        var options = new StackPanel { Spacing = 4 };
        Body.Children.Add(Card("\uE7F4", T("Show the New Song over Games"),
            F("For a few seconds, over an app that fills the screen. Clicks go through it, and {0} changes nothing in the game. A game in exclusive full screen covers it: pick borderless window there, or another screen here.", ProductInfo.Name),
            Toggle(values.SongOverlay, on =>
            {
                values.SongOverlay = on;
                S.Settings.Save();
                options.Opacity = on ? 1 : 0.5;
            }, "SongOverlaySwitch")));
        options.Opacity = values.SongOverlay ? 1 : 0.5;
        options.Children.Add(Card("\uE737", T("Over Every App"), F("Also when the app in front doesn't fill the screen, unless it's {0} itself.", ProductInfo.Name),
            Toggle(values.SongOverlayEverywhere, on => { values.SongOverlayEverywhere = on; S.Settings.Save(); }, "SongOverlayEverywhereSwitch")));
        options.Children.Add(Card("\uE8E3", T("Position"), "", Named(T("Position"), Combo(
            SongOverlay.Positions.Select(p => (p, PositionName(p))).ToList(), SongOverlay.Position(values.SongOverlayPosition),
            p => { values.SongOverlayPosition = p; S.Settings.Save(); }, "SongOverlayPositionBox"))));
        options.Children.Add(Card("\uE7F8", T("Screen"), "", Named(T("Screen"), Combo(
            Screens(values.SongOverlayScreen), values.SongOverlayScreen, s => { values.SongOverlayScreen = s; S.Settings.Save(); }, "SongOverlayScreenBox"))));
        options.Children.Add(Card("\uE916", T("How Long"), "", Named(T("How Long"), Combo(
            SongOverlay.Durations.Select(d => (d.ToString(CultureInfo.InvariantCulture), F("{0} s", d))).ToList(),
            SongOverlay.Seconds(values.SongOverlaySeconds).ToString(CultureInfo.InvariantCulture),
            d => { values.SongOverlaySeconds = int.Parse(d, CultureInfo.InvariantCulture); S.Settings.Save(); }, "SongOverlaySecondsBox"))));
        var show = new Button { Content = T("Show It Now") };
        AutomationProperties.SetAutomationId(show, "SongOverlayShow");
        show.Click += (_, _) => SongOverlayHost.Current?.Show();
        options.Children.Add(Card("\uE768", T("Try It"), T("A global hotkey below can show it any time."), show));
        Body.Children.Add(options);

        static ComboBox Named(string name, ComboBox box)
        {
            AutomationProperties.SetName(box, name);
            return box;
        }
    }

    private void BuildGameModeSection()
    {
        var values = S.Settings.Values;
        Body.Children.Add(Header(T("Game Mode")));
        var canvas = Toggle(values.GameModeCanvas, on => { values.GameModeCanvas = on; S.Settings.Save(); }, "GameModeCanvasSwitch");
        canvas.IsEnabled = values.GameMode;
        var now = new TextBlock { Style = Ui.Style("OpenMusicSecondaryTextStyle"), TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap, Margin = new Microsoft.UI.Xaml.Thickness(4, 4, 4, 0) };
        AutomationProperties.SetAutomationId(now, "GameModeNow");
        AutomationProperties.SetLiveSetting(now, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        Body.Children.Add(Card("\uE7FC", T("Rest While a Game Runs"),
            F("While a game fills a screen, downloads wait, playlist tempos aren't measured, and Canvas and other animations in {0} stand still. The music plays on as before, and everything goes on when the game is over.", ProductInfo.Name),
            Toggle(values.GameMode, on =>
            {
                values.GameMode = on;
                S.Settings.Save();
                canvas.IsEnabled = on;
            }, "GameModeSwitch")));
        Body.Children.Add(Card("\uE7F4", T("Canvas on Another Screen"),
            F("When {0} is on another screen than the game, its Canvas goes on there. That takes some of the graphics card.", ProductInfo.Name), canvas));
        Body.Children.Add(now);

        void Show()
        {
            now.Text = GameMode.Program.Length > 0 ? F("On now: {0} is running.", GameMode.Program) : T("On now: a game is running.");
            now.Visibility = GameMode.Active ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        }
        Show();
        now.Loaded += (_, _) =>
        {
            GameMode.Changed += Show;
            Show();
        };
        now.Unloaded += (_, _) => GameMode.Changed -= Show;
    }

    private static string PositionName(string position) => position switch
    {
        "top" => T("Top, Centered"),
        "topright" => T("Top Right"),
        "bottomleft" => T("Bottom Left"),
        "bottom" => T("Bottom, Centered"),
        "bottomright" => T("Bottom Right"),
        _ => T("Top Left"),
    };

    /// <summary>The screens as they're connected now, numbered from left to right; one picked before and gone stays listed.</summary>
    private static List<(string, string)> Screens(string picked)
    {
        var list = new List<(string, string)> { ("", T("Where the App in Front Is")), ("primary", T("Main Screen")) };
        var screens = Desktop.Screens();
        if (screens.Count > 1) list.AddRange(screens.Select((s, i) => (s.Name, F("Screen {0} ({1} × {2})", i + 1, s.Bounds.Width, s.Bounds.Height))));
        if (list.All(o => o.Item1 != picked)) list.Add((picked, T("A screen that isn't connected")));
        return list;
    }
}
