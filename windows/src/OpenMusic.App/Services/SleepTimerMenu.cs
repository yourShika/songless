using System.Globalization;
using OpenMusic.App.Interop;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Services;

/// <summary>The sleep timer's lengths and words, the same in the player bar's menu, the tray menu and Settings › Playback.</summary>
internal static class SleepTimerMenu
{
    public const string Glyph = "\uE708";
    public static readonly int[] Minutes = [5, 10, 15, 30, 45, 60, 90];

    private static PlayerController Player => App.Services.Player;

    public static bool IsOn => Player.SleepTimer.IsActive;

    public static void Start(int minutes)
    {
        App.Services.Settings.Values.SleepTimerMinutes = minutes;
        App.Services.Settings.Save();
        Player.SetSleepTimer(minutes);
    }

    /// <summary>"24 min", "45 s" in the last minute; nothing for End of Song or while it's off.</summary>
    public static string Remaining() => Player.SleepTimerRemaining is not { } left ? ""
        : SleepCountdown.Minutes(left) is { } minutes ? F("{0} min", minutes)
        : F("{0} s", (int)Math.Ceiling(left));

    /// <summary>What it does now, in a sentence; null while it's off.</summary>
    public static string? Status() => !IsOn ? null
        : Remaining() is { Length: > 0 } left ? F("Music stops in {0}.", left)
        : Player.SleepTimer.Kind == SleepTimerKind.EndOfList ? T("Music stops when the playlist or album ends.") : T("Music stops when this song ends.");

    /// <summary>End of Song or End of Playlist or Album, for a label; nothing for the other kinds.</summary>
    private static string AtEnd() => Player.SleepTimer.Kind == SleepTimerKind.EndOfList ? T("End of Playlist or Album") : T("End of Song");

    /// <summary>The bar's menu: what runs and Turn Off, then the lengths and End of Song.</summary>
    public static MenuFlyout Build()
    {
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Top };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            menu.Items.Add(new MenuFlyoutItem { Text = Status() ?? T("Sleep Timer"), Icon = new FontIcon { Glyph = Glyph }, IsEnabled = false });
            if (IsOn) menu.Items.Add(Item(T("Turn Off"), "SleepOff", Player.CancelSleepTimer));
            menu.Items.Add(new MenuFlyoutSeparator());
            foreach (var m in Minutes) menu.Items.Add(Item(F("{0} min", m), "Sleep-" + m.ToString(CultureInfo.InvariantCulture), () => Start(m)));
            menu.Items.Add(Item(T("End of Song"), "SleepEnd", Player.SetSleepTimerEndOfTrack));
            menu.Items.Add(Item(T("End of Playlist or Album"), "SleepEndOfList", Player.SetSleepTimerEndOfList));
        };
        return menu;
    }

    private static MenuFlyoutItem Item(string text, string id, Action run)
    {
        var item = new MenuFlyoutItem { Text = text };
        AutomationProperties.SetAutomationId(item, id);
        item.Click += (_, _) => run();
        return item;
    }

    /// <summary>The tray menu's entry, with the same choices below it.</summary>
    public static TrayIcon.MenuEntry TrayEntry()
    {
        var choices = new List<TrayIcon.MenuEntry>();
        if (IsOn)
        {
            choices.Add(new(T("Turn Off"), Player.CancelSleepTimer));
            choices.Add(TrayIcon.MenuEntry.Line);
        }
        choices.AddRange(Minutes.Select(m => new TrayIcon.MenuEntry(F("{0} min", m), () => Start(m))));
        choices.Add(new(T("End of Song"), Player.SetSleepTimerEndOfTrack, Player.Current is not null));
        choices.Add(new(T("End of Playlist or Album"), Player.SetSleepTimerEndOfList, Player.Current is not null));
        var left = Remaining();
        var text = !IsOn ? T("Sleep Timer") : $"{T("Sleep Timer")}: {(left.Length > 0 ? left : AtEnd())}";
        return new(text, () => { }, Children: choices);
    }
}
