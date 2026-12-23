using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>win-flow: Settings › Transitions with Flow chosen (the iPhone's FlowSettingsSection): which Flow, and below it only
/// what belongs to that one.</summary>
public sealed partial class SettingsPage
{
    /// <param name="switched">Told which Flow it is, now and when another is picked.</param>
    private static void BuildFlowSection(StackPanel place, Action<FlowVersion> switched)
    {
        var flow = S.Flow;
        place.Children.Add(Header(T("Flow")));
        var caption = new TextBlock { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap };
        var own = new StackPanel { Spacing = 4 };
        var version = Combo(
            [(nameof(FlowVersion.Classic), T("Flow Classic")), (nameof(FlowVersion.Experimental), T("Flow Experimental (Beta)"))],
            flow.Version.ToString(),
            tag =>
            {
                flow.Version = Enum.Parse<FlowVersion>(tag);
                flow.Changed?.Invoke();
                Log.Info($"flow: {flow.Version} picked");
                Fill();
            },
            "FlowVersionBox");
        AutomationProperties.SetName(version, T("Flow Version"));
        place.Children.Add(Card("\uE8AB", T("Flow Version"), caption, version));
        place.Children.Add(own);
        Fill();
        var values = S.Settings.Values;
        place.Children.Add(Card("\uE9D2", T("Show Transitions on the Progress Bar"),
            T("The progress bar marks where the next song comes in and how long both play together."),
            Toggle(values.FlowMarker, on => { values.FlowMarker = on; S.Settings.Save(); }, "FlowMarkerSwitch")));
        if (!FlowHost.EffectsAvailable)
            place.Children.Add(new TextBlock
            {
                Text = T("The equalizer can't run on this PC, so Flow crossfades without filters or echo."),
                TextWrapping = TextWrapping.Wrap,
                Style = Ui.Style("CaptionTextBlockStyle"),
                Margin = new Thickness(4, 4, 0, 0),
            });

        // The box stays (and keeps the keyboard's place), what is under it changes.
        void Fill()
        {
            var experimental = flow.Version == FlowVersion.Experimental;
            caption.Text = experimental
                ? T("A gentler way to mix: top, middle and bass change over at their own pace, without loud effects. Still being worked on. A change applies from the next transition.")
                : T("The mix as you know it. A change applies from the next transition.");
            own.Children.Clear();
            if (experimental) BuildFlowExperimental(own);
            else BuildFlowClassic(own);
            switched(flow.Version);
        }
    }

    /// <summary>What the listener wants of Flow Experimental. Each change counts from the next transition planned.</summary>
    private static void BuildFlowExperimental(StackPanel place)
    {
        var flow = S.Flow;
        void Change(Func<FlowTaste, FlowTaste> edit)
        {
            var taste = edit(flow.Taste);
            if (taste == flow.Taste) return;
            flow.Taste = taste;
            flow.Changed?.Invoke();
        }

        static string Character(FlowCharacter character) => character switch
        {
            FlowCharacter.Natural => T("As unnoticed as possible."),
            FlowCharacter.Balanced => T("Between unnoticed and mixed."),
            _ => T("Mixes more audibly and with more variety."),
        };
        var about = new TextBlock { Text = Character(flow.Taste.Character), Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap };
        var character = Combo(
            [(nameof(FlowCharacter.Natural), T("Natural")), (nameof(FlowCharacter.Balanced), T("Balanced")), (nameof(FlowCharacter.Creative), T("Creative"))],
            flow.Taste.Character.ToString(),
            tag =>
            {
                Change(t => t with { Character = Enum.Parse<FlowCharacter>(tag) });
                about.Text = Character(flow.Taste.Character);
            },
            "FlowCharacterBox");
        AutomationProperties.SetName(character, T("Character"));
        place.Children.Add(Card("\uE790", T("Character"), about, character));

        var length = Combo(
            [
                (nameof(FlowLength.Automatic), T("Automatic")), (nameof(FlowLength.Short), T("Short (up to 4 s)")),
                (nameof(FlowLength.Medium), T("Medium (4 to 10 s)")), (nameof(FlowLength.Long), T("Long (9 s and more)")),
            ],
            flow.Taste.Length.ToString(), tag => Change(t => t with { Length = Enum.Parse<FlowLength>(tag) }), "FlowTasteLengthBox");
        AutomationProperties.SetName(length, T("Length"));
        place.Children.Add(Card("\uE916", T("Length"), "", length));

        place.Children.Add(Card("\uE9E9", T("Effect Intensity"),
            T("How far apart top, middle and bass change over, and how much room a song leaves in. At 0 % only the volumes move."), Intensity()));

        var advanced = new StackPanel { Spacing = 16 };
        Option(T("Smart Bass Handover"), T("Only one song has the bass at a time."), t => t.BassHandover, (t, on) => t with { BassHandover = on }, "FlowBassSwitch");
        Option(T("Protect Vocals"), T("Doesn't cut lines off or let two voices sing at once. Needs synced lyrics."), t => t.ProtectVocals, (t, on) => t with { ProtectVocals = on }, "FlowVocalsSwitch");
        Option(T("Mind the Harmony"), T("Songs whose keys clash are together only briefly."), t => t.Harmony, (t, on) => t with { Harmony = on }, "FlowHarmonySwitch");
        Option(T("Even Out Loudness"), T("Looks for places where the music goes on without a dip or a jump."), t => t.EvenLoudness, (t, on) => t with { EvenLoudness = on }, "FlowLoudnessSwitch");
        Option(T("Prefer Natural Endings"), T("An ending that dies away is heard almost to its end."), t => t.NaturalOutros, (t, on) => t with { NaturalOutros = on }, "FlowOutrosSwitch");
        // The one switch there is for it; with Flow Classic it is under Options.
        Row(GaplessCard());
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { new FontIcon { Glyph = "\uE713", FontSize = 20 }, new TextBlock { Text = T("Advanced"), VerticalAlignment = VerticalAlignment.Center } } };
        var expander = new Expander
        {
            Header = header, Content = advanced, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 64,
        };
        AutomationProperties.SetAutomationId(expander, "FlowAdvanced");
        AutomationProperties.SetName(expander, T("Advanced"));
        expander.Loaded += (_, _) => AccessibleNames.NamePart(expander, "ExpanderHeader", T("Advanced"));
        place.Children.Add(expander);

        void Option(string title, string detail, Func<FlowTaste, bool> read, Func<FlowTaste, bool, FlowTaste> write, string id)
        {
            var toggle = Toggle(read(flow.Taste), on => Change(t => write(t, on)), id);
            AutomationProperties.SetName(toggle, title);
            Row(Card("", title, detail, toggle));
        }
        // A plain row in the expander, not a card in a card.
        void Row(Grid card)
        {
            card.Background = null;
            card.BorderThickness = new Thickness(0);
            card.Padding = new Thickness(0);
            card.MinHeight = 0;
            card.Children[0].Visibility = Visibility.Collapsed;
            card.ColumnSpacing = 0;
            ((FrameworkElement)card.Children[1]).Margin = new Thickness(0, 0, 16, 0);
            advanced.Children.Add(card);
        }

        StackPanel Intensity()
        {
            var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, MinWidth = 44, TextAlignment = TextAlignment.Right };
            void Label(double v) => label.Text = F("{0} %", (int)Math.Round(v));
            var slider = new Slider { Minimum = 0, Maximum = 100, StepFrequency = 5, SmallChange = 5, LargeChange = 20, Value = flow.Taste.Intensity, Width = 200, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(slider, "FlowIntensitySlider");
            AutomationProperties.SetName(slider, T("Effect Intensity"));
            Label(slider.Value);
            // Kept when it is let go (or a moment after the last key): no transition is planned anew on the way.
            var (held, moved) = (false, false);
            var wait = slider.DispatcherQueue.CreateTimer();
            (wait.Interval, wait.IsRepeating) = (TimeSpan.FromMilliseconds(400), false);
            void Keep()
            {
                wait.Stop();
                // Only what was moved here: the setting may have come from elsewhere meanwhile (a backup).
                if (!moved) return;
                moved = false;
                Change(t => t with { Intensity = (int)Math.Round(slider.Value) });
            }
            void LetGo()
            {
                if (!held) return;
                held = false;
                Keep();
            }
            wait.Tick += (_, _) => Keep();
            slider.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => held = true), true);
            slider.AddHandler(UIElement.PointerReleasedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => LetGo()), true);
            slider.AddHandler(UIElement.PointerCaptureLostEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => LetGo()), true);
            slider.ValueChanged += (_, e) =>
            {
                Label(e.NewValue);
                moved = true;
                if (!held) wait.Start();
            };
            slider.Unloaded += (_, _) => Keep();
            return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { slider, label } };
        }
    }

    /// <summary>Flow Classic: the style and length every song gets unless it has its own (Automatic first: Flow picks the
    /// length for each pair).</summary>
    private static void BuildFlowClassic(StackPanel place)
    {
        var flow = S.Flow;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        Grid? styleCard = null;
        ComboBox? length = null;
        // Under the length: what Automatic does (Flow (Automatic)'s own text already says it).
        var lengthCaption = new TextBlock { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap };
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
        place.Children.Add(styleCard);
        place.Children.Add(lengthCard);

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
            length.IsEnabled = c.Style != TransitionStyle.Cut;
            var tag = LengthTag(c);
            if ((length.SelectedItem as ComboBoxItem)?.Tag as string != tag)
                length.SelectedItem = length.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag as string == tag);
        }

        string LengthTag(TransitionChoice c) => (c.IsAutomaticLength ? TransitionChoice.AutomaticBeats : c.Beats).ToString(inv);
    }
}
