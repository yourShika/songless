using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Controls;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Services;

/// <summary>The song playing now at its own tempo, and where a song starts and ends (iOS: AdjustMenu).</summary>
public static partial class MediaMenus
{
    internal const string TempoGlyph = "\uEC4A"; // SpeedHigh
    private const string TrimGlyph = "\uE7A8"; // Crop

    private static bool IsPlayingNow(Track track) => S.Player.Current is { } current && SongKey.Of(current) == SongKey.Of(track);

    /// <summary>Tempo &amp; Pitch and Start and End for the song playing now; another song with a start or end of its own
    /// can have them removed.</summary>
    private static void AddAdjustItems(MenuFlyout menu, Track track)
    {
        var now = IsPlayingNow(track);
        // While the bar shows another device's song there is no place for this PC's tempo and handles on it.
        var onBar = ShellPage.Current.ShowsOwnSong;
        if (now && onBar && S.Player.CanSetTempo)
        {
            var tempo = Item(T("Tempo & Pitch"), TempoGlyph, "MenuTempo", () => ShellPage.Current.ShowTempo());
            if (S.Player.Rate != 1) tempo.KeyboardAcceleratorTextOverride = TempoPanel.Label(S.Player.Rate);
            menu.Items.Add(tempo);
        }
        var trim = S.Player.TrimOf(track);
        // In sync the song plays in full on every device: no start and end to set here, as with the tempo.
        if (!now || !S.Player.CanSetTrim)
        {
            if (!trim.IsEmpty) menu.Items.Add(RemoveTrimItem(track));
            return;
        }
        var sub = new MenuFlyoutSubItem { Text = T("Start and End"), Icon = new FontIcon { Glyph = TrimGlyph } };
        AutomationProperties.SetAutomationId(sub, "MenuTrim");
        // Where the song was when the menu opened, as it says beside them.
        var at = S.Player.CurrentTime;
        var start = Item(T("Start Here"), "\uE76B", "MenuStartHere", () => TrimHere(track, at, start: true));
        var end = Item(T("End Here"), "\uE76C", "MenuEndHere", () => TrimHere(track, at, start: false));
        start.KeyboardAcceleratorTextOverride = end.KeyboardAcceleratorTextOverride = Time(at);
        sub.Items.Add(start);
        sub.Items.Add(end);
        if (onBar || !trim.IsEmpty) sub.Items.Add(new MenuFlyoutSeparator());
        if (onBar)
        {
            var handles = new ToggleMenuFlyoutItem { Text = T("Set on the Progress Bar"), IsChecked = TrimHandles.Editing };
            AutomationProperties.SetAutomationId(handles, "MenuTrimHandles");
            handles.Click += (_, _) => ShellPage.Current.EditTrim(!TrimHandles.Editing);
            sub.Items.Add(handles);
        }
        if (!trim.IsEmpty) sub.Items.Add(RemoveTrimItem(track));
        menu.Items.Add(sub);
    }

#if DEBUG
    internal static string DescribeAdjustItems(Track track)
    {
        var menu = new MenuFlyout();
        AddAdjustItems(menu, track);
        return string.Join(" | ", menu.Items.Select(i => i is MenuFlyoutSubItem sub
            ? $"{sub.Text}: {string.Join(", ", sub.Items.OfType<MenuFlyoutItem>().Select(s => s.Text))}" : (i as MenuFlyoutItem)?.Text));
    }
#endif

    internal static MenuFlyoutItem RemoveTrimItem(Track? track) => Item(T("Remove Start and End"), RemoveGlyph, "MenuRemoveTrim", () =>
    {
        TrimHandles.Edit(false);
        if (track is not null) ChangeTrim(track, () => S.Player.SetTrim(track, SongTrim.None) ? T("The song plays from start to end again.") : null);
    });

    internal static void TrimHere(Track track, double at, bool start)
    {
        // The song may have changed while the menu was open.
        if (!IsPlayingNow(track) || !S.Player.CanSetTrim) return;
        ChangeTrim(track, () => start
            ? S.Player.StartHere(at) is { } from ? F("From now on this song starts at {0}.", Time(from)) : null
            : S.Player.EndHere(at) is { } to ? F("From now on this song ends at {0}.", Time(to)) : null);
    }

    private static string Time(double seconds) => ViewModels.Format.Time(seconds);

    /// <param name="change">Returns what to say about it; null when nothing changed.</param>
    private static void ChangeTrim(Track track, Func<string?> change)
    {
        var before = S.Player.TrimOf(track);
        if (change() is not { } text) return;
        ShellPage.Current.ShowNotice(text, InfoBarSeverity.Success, T("Undo"), () => S.Player.SetTrim(track, before));
    }
}
