using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>win-flow: Settings › Playback › Flow (the iPhone's PlaybackSettingsView Flow section): on or off, the style
/// and length every song gets unless it has its own.</summary>
public sealed partial class SettingsPage
{
    private void BuildFlowSection()
    {
        var flow = S.Flow;
        Grid? styleCard = null;
        Body.Children.Add(Header(T("Flow")));
        var style = Combo(
            [.. TransitionStyles.All.Select(s => (s.RawValue(), FlowText.Title(s)))],
            flow.FlowDefault.Style.RawValue(),
            tag => Change(c => c with { Style = TransitionStyles.Parse(tag) ?? TransitionStyle.Auto }),
            "FlowStyleBox");
        var length = Combo(
            [.. TransitionChoice.BeatOptions.Select(n => (n.ToString(System.Globalization.CultureInfo.InvariantCulture), FlowText.Beats(n)))],
            flow.FlowDefault.Beats.ToString(System.Globalization.CultureInfo.InvariantCulture),
            tag => Change(c => c with { Beats = int.Parse(tag, System.Globalization.CultureInfo.InvariantCulture) }),
            "FlowLengthBox");
        styleCard = Card("\uE790", T("Style"), FlowText.Detail(flow.FlowDefault.Style), style);
        var lengthCard = Card("\uE916", T("Length"), "", length);
        style.IsEnabled = length.IsEnabled = flow.Flow;
        Body.Children.Add(Card("\uE8AB", T("Flow"),
            T("Songs flow into each other like a mix: Flow finds the beat at the end of one song and the start of the next, lines them up, bends the tempo a little and blends with filters. Each song can have its own transition in Playing Next."),
            Toggle(flow.Flow, on =>
            {
                flow.Flow = on;
                style.IsEnabled = length.IsEnabled = on;
                flow.Changed?.Invoke();
            }, "FlowSwitch")));
        Body.Children.Add(styleCard);
        Body.Children.Add(lengthCard);
        var values = S.Settings.Values;
        Body.Children.Add(Card("\uE9D2", T("Show Transitions on the Progress Bar"),
            T("The progress bar marks where the next song comes in and how long both play together."),
            Toggle(values.FlowMarker, on => { values.FlowMarker = on; S.Settings.Save(); }, "FlowMarkerSwitch")));
        if (!FlowHost.EffectsAvailable)
            Body.Children.Add(new TextBlock
            {
                Text = T("The equalizer can't run on this PC, so Flow crossfades without filters or echo."),
                TextWrapping = TextWrapping.Wrap,
                Style = Ui.Style("CaptionTextBlockStyle"),
                Margin = new Thickness(4, 4, 0, 0),
            });

        void Change(Func<TransitionChoice, TransitionChoice> edit)
        {
            flow.FlowDefault = edit(flow.FlowDefault);
            flow.Changed?.Invoke();
            // The style's description under its name.
            if (styleCard is not null && ((StackPanel)styleCard.Children[1]).Children is [_, TextBlock caption, ..]) caption.Text = FlowText.Detail(flow.FlowDefault.Style);
        }
    }
}
