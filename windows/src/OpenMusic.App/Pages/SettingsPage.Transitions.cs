using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Settings › Transitions (iOS CrossfadeSettingsPage): one choice, None, Crossfade or Flow, and below it only what
/// belongs to that choice; then what applies to all three.</summary>
public sealed partial class SettingsPage
{
    private void BuildCrossfadePage()
    {
        var place = new StackPanel { Spacing = 4 };
        var choices = new StackPanel { Spacing = 4 };
        foreach (var mode in Enum.GetValues<TransitionMode>())
        {
            var picked = mode;
            var name = new TextBlock { Text = TransitionTitle(mode) };
            var about = new TextBlock { Text = TransitionDetail(mode), Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap };
            var radio = new RadioButton { GroupName = "Transition", IsChecked = mode == TransitionMode, Content = new StackPanel { Children = { name, about } }, VerticalContentAlignment = VerticalAlignment.Top };
            AutomationProperties.SetAutomationId(radio, "Transition-" + mode.ToString().ToLowerInvariant());
            AutomationProperties.SetName(radio, $"{name.Text}. {about.Text}");
            radio.Checked += (_, _) =>
            {
                if (picked == TransitionMode) return;
                PickTransition(picked);
                Fill();
            };
            choices.Children.Add(radio);
        }
        Body.Children.Add(new Border { Style = Ui.Style("OpenMusicCardStyle"), CornerRadius = new CornerRadius(6), Padding = new Thickness(16, 12, 16, 12), Child = choices });
        Body.Children.Add(place);
        Fill();

        void Fill()
        {
            place.Children.Clear();
            var values = S.Settings.Values;
            var mode = TransitionMode;
            // Gapless Albums: with Flow Experimental it stands with that one's own settings.
            var gapless = new Border();
            if (mode == TransitionMode.Flow) BuildFlowSection(place, version => gapless.Child = version == FlowVersion.Experimental ? null : GaplessCard());
            if (mode == TransitionMode.Crossfade) BuildCrossfadeSection(place);
            place.Children.Add(Header(T("Options")));
            // Nothing overlaps without a transition.
            if (mode == TransitionMode.Crossfade) gapless.Child = GaplessCard();
            if (mode != TransitionMode.None) place.Children.Add(gapless);
            place.Children.Add(Card("\uE769", T("Fade on Play & Pause"), T("Play and pause fade in and out over a moment instead of cutting."),
                Toggle(values.FadeOnPause, on => { values.FadeOnPause = on; S.Settings.Save(); }, "FadeOnPauseSwitch")));
            place.Children.Add(Card("\uE74F", T("Skip Silence"), T("Songs start where their sound starts, and the next song (or the crossfade) begins where a long quiet ending starts."),
                Toggle(values.SkipSilence, on => { values.SkipSilence = on; S.Settings.Save(); }, "SkipSilenceSwitch")));
            var soft = T("Next fades the next song in over two seconds when it is already loaded. Otherwise it changes at once.");
            if (mode == TransitionMode.Flow) soft += " " + T("With Flow, the song you leave goes out through a filter while the next one opens up.");
            place.Children.Add(Card("\uE893", T("Soft Next"), soft,
                Toggle(values.SoftNext, on => { values.SoftNext = on; S.Settings.Save(); }, "SoftNextSwitch")));
        }
    }

    private static Grid GaplessCard() =>
        Card("\uE93C", T("Gapless Albums"), T("Songs from the same album follow each other without a crossfade."),
            Toggle(S.Settings.Values.GaplessAlbums, on => { S.Settings.Values.GaplessAlbums = on; S.Settings.Save(); }, "GaplessSwitch"));

    private static string TransitionTitle(TransitionMode mode) => mode switch
    {
        TransitionMode.Crossfade => T("Crossfade"),
        TransitionMode.Flow => T("Flow"),
        _ => T("No Transition"),
    };

    private static string TransitionDetail(TransitionMode mode) => mode switch
    {
        TransitionMode.Crossfade => T("The end of one song overlaps the start of the next."),
        TransitionMode.Flow => T("Songs flow into each other like a mix: Flow finds the beat at the end of one song and the start of the next, lines them up, bends the tempo a little and blends with filters. Each song can have its own transition in Playing Next."),
        _ => T("The next song starts when this one is over."),
    };

    /// <summary>Writes the two settings the choice stands for.</summary>
    private static void PickTransition(TransitionMode mode)
    {
        var values = S.Settings.Values;
        if (values.CrossfadeSeconds >= 1) values.CrossfadeLast = values.CrossfadeSeconds;
        var (flow, seconds) = mode.Settings(values.CrossfadeSeconds, values.CrossfadeLast);
        values.CrossfadeSeconds = seconds;
        S.Flow.Flow = flow;
        S.Flow.Changed?.Invoke();
        S.Settings.Save();
    }

    private static void BuildCrossfadeSection(StackPanel place)
    {
        var values = S.Settings.Values;
        place.Children.Add(Header(T("Crossfade")));
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, MinWidth = 44, TextAlignment = TextAlignment.Right };
        void Label(double v) => label.Text = F("{0} s", (int)Math.Round(v));
        var slider = new Slider { Minimum = 1, Maximum = PlayerController.MaxCrossfade, StepFrequency = 1, TickFrequency = 1, Value = values.CrossfadeSeconds, Width = 240, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(slider, "CrossfadeSlider");
        AutomationProperties.SetName(slider, T("Length"));
        slider.ValueChanged += (_, e) =>
        {
            values.CrossfadeSeconds = e.NewValue;
            S.Settings.Save();
            Label(e.NewValue);
        };
        Label(values.CrossfadeSeconds);
        place.Children.Add(Card("\uE916", T("Length"), T("How long the end of one song overlaps the start of the next."),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { slider, label } }));

        place.Children.Add(Header(T("Curve")));
        // Four next to each other, or two and two.
        var curves = new WrapGrid { ItemWidth = 186, Spacing = 8, Stretch = true, Paired = true };
        var current = CrossfadeCurves.Parse(values.CrossfadeCurve);
        foreach (var curve in CrossfadeCurves.All)
        {
            var radio = new RadioButton
            {
                GroupName = "Curve",
                IsChecked = curve == current,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Top,
                Content = new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        CurvePreview(curve),
                        new TextBlock { Text = CurveTitle(curve), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = CurveDetail(curve), Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap },
                    },
                },
            };
            AutomationProperties.SetAutomationId(radio, "Curve-" + curve.RawValue());
            AutomationProperties.SetName(radio, $"{CurveTitle(curve)}. {CurveDetail(curve)}");
            radio.Checked += (_, _) =>
            {
                values.CrossfadeCurve = curve.RawValue();
                S.Settings.Save();
            };
            curves.Children.Add(new Border { Padding = new Thickness(14, 12, 10, 12), CornerRadius = new CornerRadius(6), Child = radio }.AsCard());
        }
        place.Children.Add(curves);
    }
}
