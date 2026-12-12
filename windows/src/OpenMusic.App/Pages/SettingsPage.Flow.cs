using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>win-flow: Settings › Playback › Flow (the iPhone's PlaybackSettingsView Flow section): on or off, the style
/// and length every song gets unless it has its own (Automatic first: Flow picks the length for each pair).</summary>
public sealed partial class SettingsPage
{
    private void BuildFlowSection()
    {
        var flow = S.Flow;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        Grid? styleCard = null;
        ComboBox? length = null;
        // Under the length: what Automatic does (Flow (Automatic)'s own text already says it).
        var lengthCaption = new TextBlock { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap };
        Body.Children.Add(Header(T("Flow")));
        var style = Combo(
            [.. TransitionStyles.All.Select(s => (s.RawValue(), FlowText.Title(s)))],
            flow.FlowDefault.Style.RawValue(),
            tag => Change(c =>
            {
                // Flow (Automatic) picks the length too.
                var picked = TransitionStyles.Parse(tag) ?? TransitionStyle.Auto;
                return c with { Style = picked, Beats = picked == TransitionStyle.Auto ? TransitionChoice.AutomaticBeats : c.Beats };
            }),
            "FlowStyleBox");
        length = Combo(
            [.. TransitionChoice.LengthOptions.Select(n => (n.ToString(inv), FlowText.Length(n)))],
            LengthTag(flow.FlowDefault),
            tag =>
            {
                var beats = int.Parse(tag, inv);
                if (beats != (flow.FlowDefault.IsAutomaticLength ? TransitionChoice.AutomaticBeats : flow.FlowDefault.Beats))
                    Change(c => c with { Beats = beats });
            },
            "FlowLengthBox");
        styleCard = Card("\uE790", T("Style"), FlowText.Detail(flow.FlowDefault.Style), style);
        var lengthCard = Card("\uE916", T("Length"), lengthCaption, length);
        ShowLength();
        style.IsEnabled = flow.Flow;
        Body.Children.Add(Card("\uE8AB", T("Flow"),
            T("Songs flow into each other like a mix: Flow finds the beat at the end of one song and the start of the next, lines them up, bends the tempo a little and blends with filters. Each song can have its own transition in Playing Next."),
            Toggle(flow.Flow, on =>
            {
                flow.Flow = on;
                style.IsEnabled = on;
                ShowLength();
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
            ShowLength();
        }

        // The length as the default has it (Automatic again after picking Flow (Automatic)), off for a cut.
        void ShowLength()
        {
            var c = flow.FlowDefault;
            lengthCaption.Text = c.IsAutomaticLength && c.Style is not (TransitionStyle.Auto or TransitionStyle.Cut) ? FlowText.AutomaticLengthDetail : "";
            lengthCaption.Visibility = lengthCaption.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (length is null) return;
            length.IsEnabled = flow.Flow && c.Style != TransitionStyle.Cut;
            var tag = LengthTag(c);
            if ((length.SelectedItem as ComboBoxItem)?.Tag as string != tag)
                length.SelectedItem = length.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag as string == tag);
        }

        string LengthTag(TransitionChoice c) => (c.IsAutomaticLength ? TransitionChoice.AutomaticBeats : c.Beats).ToString(inv);
    }
}
