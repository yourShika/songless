using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.Core;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Services;

/// <summary>win-flow: a song's transition into the next one (the iPhone's TransitionMenu): like all songs (or none when
/// Flow is off), a style of its own, and its length.</summary>
public static partial class MediaMenus
{
    private const string TransitionGlyph = ""; // Switch

    public static MenuFlyoutSubItem TransitionMenu(Track track)
    {
        var flow = S.Flow;
        var own = flow.TransitionAfter(track.Id);
        var current = own ?? flow.FlowDefault;
        var sub = new MenuFlyoutSubItem { Text = T("Transition After This Song"), Icon = new FontIcon { Glyph = TransitionGlyph } };
        AutomationProperties.SetAutomationId(sub, "MenuTransition");
        sub.Items.Add(Radio(flow.Flow ? T("Like All Songs") : T("No Transition"), own is null, "styles", "MenuTransitionDefault",
            () => flow.SetTransition(null, track.Id)));
        sub.Items.Add(new MenuFlyoutSeparator());
        foreach (var style in TransitionStyles.All)
        {
            var s = style;
            sub.Items.Add(Radio(FlowText.Title(s), own?.Style == s, "styles", "MenuTransition-" + s.RawValue(),
                () => flow.SetTransition(new TransitionChoice { Style = s, Beats = current.Beats }, track.Id)));
        }
        if (own is { Style: not TransitionStyle.Cut })
        {
            sub.Items.Add(new MenuFlyoutSeparator());
            sub.Items.Add(new MenuFlyoutItem { Text = T("Length"), IsEnabled = false });
            foreach (var beats in TransitionChoice.BeatOptions)
            {
                var n = beats;
                sub.Items.Add(Radio(FlowText.Beats(n), own.Beats == n, "beats", "MenuTransitionBeats-" + n,
                    () => flow.SetTransition(own with { Beats = n }, track.Id)));
            }
        }
        return sub;
    }

    private static RadioMenuFlyoutItem Radio(string text, bool on, string group, string id, Action run)
    {
        var item = new RadioMenuFlyoutItem { Text = text, IsChecked = on, GroupName = "transition-" + group };
        AutomationProperties.SetAutomationId(item, id);
        item.Click += (_, _) => run();
        return item;
    }
}
