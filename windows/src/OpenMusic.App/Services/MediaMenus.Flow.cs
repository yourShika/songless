using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.Core;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Services;

/// <summary>win-flow: a song's transition into the next one (the iPhone's TransitionMenu): like all songs (or none when
/// Flow is off), a style of its own, and its length (Automatic first: Flow picks it for each pair).</summary>
public static partial class MediaMenus
{
    private const string TransitionGlyph = ""; // Switch

    public static MenuFlyoutSubItem TransitionMenu(Track track)
    {
        var flow = S.Flow;
        // (as playback asks for it: a stand-in counts as the song it stands for)
        var id = MediaPlaybackEngine.FlowId(track);
        var own = flow.TransitionAfter(id);
        var current = own ?? flow.FlowDefault;
        var sub = new MenuFlyoutSubItem { Text = T("Transition After This Song"), Icon = new FontIcon { Glyph = TransitionGlyph } };
        AutomationProperties.SetAutomationId(sub, "MenuTransition");
        sub.Items.Add(Radio(flow.Flow ? T("Like All Songs") : T("No Transition"), own is null, "styles", "MenuTransitionDefault",
            () => flow.SetTransition(null, id)));
        sub.Items.Add(new MenuFlyoutSeparator());
        foreach (var style in TransitionStyles.All)
        {
            var s = style;
            sub.Items.Add(Radio(FlowText.Title(s), own?.Style == s, "styles", "MenuTransition-" + s.RawValue(),
                // Flow (Automatic) picks the length too; another style keeps the length as it was.
                () => flow.SetTransition(new TransitionChoice { Style = s, Beats = s == TransitionStyle.Auto ? TransitionChoice.AutomaticBeats : current.Beats }, id)));
        }
        if (own is { Style: not TransitionStyle.Cut })
        {
            sub.Items.Add(new MenuFlyoutSeparator());
            sub.Items.Add(new MenuFlyoutItem { Text = T("Length"), IsEnabled = false });
            foreach (var beats in TransitionChoice.LengthOptions)
            {
                var n = beats;
                var auto = n == TransitionChoice.AutomaticBeats;
                sub.Items.Add(Radio(FlowText.Length(n), auto ? own.IsAutomaticLength : own.Beats == n, "beats",
                    auto ? "MenuTransitionBeats-auto" : "MenuTransitionBeats-" + n,
                    () => flow.SetTransition(own with { Beats = n }, id)));
            }
        }
        return sub;
    }

    private static RadioMenuFlyoutItem Radio(string text, bool on, string group, string id, Action run)
    {
        // The group first: a check made before it joins the unnamed group and the length's check took the style's away.
        var item = new RadioMenuFlyoutItem { Text = text, GroupName = "transition-" + group, IsChecked = on };
        AutomationProperties.SetAutomationId(item, id);
        item.Click += (_, _) => run();
        return item;
    }
}
