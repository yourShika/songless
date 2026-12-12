using OpenMusic.App.Interop;
using OpenMusic.App.Services;
using OpenMusic.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Settings › Playback › When Someone Speaks: how far the music goes down, and for which programs.</summary>
public sealed partial class SettingsPage
{
    private void BuildDucking(AppSettings.Data values)
    {
        Body.Children.Add(Header(T("When Someone Speaks")));
        var more = new StackPanel { Spacing = 4 };
        var toggle = Toggle(values.DuckingOn, on =>
        {
            values.DuckingOn = on;
            S.Settings.Save();
            more.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }, "DuckingSwitch");
        AutomationProperties.SetName(toggle, T("Lower the Music"));
        Body.Children.Add(Card("\uE720", T("Lower the Music"),
            T("While someone speaks in Discord, TeamSpeak or another program you choose, your music gets quieter and comes back afterwards. Songless only looks at how loud these programs are; it doesn't listen in."),
            toggle, "DuckingCard"));
        more.Visibility = values.DuckingOn ? Visibility.Visible : Visibility.Collapsed;
        Body.Children.Add(more);

        var label = new TextBlock { MinWidth = 48, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
        var slider = new Slider { Minimum = 0, Maximum = 90, StepFrequency = 5, Value = values.DuckingLevel, Width = 200, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(slider, "DuckingLevelSlider");
        AutomationProperties.SetName(slider, T("Volume While Someone Speaks"));
        void Label() => label.Text = F("{0}%", values.DuckingLevel);
        slider.ValueChanged += (_, e) =>
        {
            values.DuckingLevel = (int)e.NewValue;
            S.Settings.Save();
            Label();
        };
        Label();
        more.Children.Add(Card("\uE767", T("Volume While Someone Speaks"), T("Of the volume you set. Songs the Spotify app plays itself stay as they are."),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { slider, label } }));

        var programs = new StackPanel { Spacing = 4 };
        more.Children.Add(programs);
        void Save(Action change)
        {
            change();
            S.Settings.Save();
            DispatcherQueue.TryEnqueue(Draw);
        }
        void Draw()
        {
            programs.Children.Clear();
            foreach (var known in SpeechPrograms.Default)
            {
                var choice = known;
                var on = Toggle(values.DuckingPrograms.Contains(choice), yes =>
                {
                    values.DuckingPrograms.Remove(choice);
                    if (yes) values.DuckingPrograms.Add(choice);
                    S.Settings.Save();
                }, "Ducking-" + choice);
                AutomationProperties.SetName(on, SpeechPrograms.Title(choice));
                programs.Children.Add(Card("\uE8BD", SpeechPrograms.Title(choice), "", on));
            }
            foreach (var other in values.DuckingPrograms.Where(p => !SpeechPrograms.Default.Contains(p)).ToList())
            {
                var remove = new Button { Content = T("Remove"), MinWidth = 96 };
                AutomationProperties.SetName(remove, F("Remove {0}", other));
                remove.Click += (_, _) => Save(() => values.DuckingPrograms.Remove(other));
                programs.Children.Add(Card("\uE8BD", other, "", remove));
            }
            var add = new Button { Content = T("Add Program…"), MinWidth = 96 };
            AutomationProperties.SetAutomationId(add, "DuckingAdd");
            add.Click += async (_, _) =>
            {
                var menu = new MenuFlyout();
                foreach (var name in await Task.Run(RunningPrograms))
                {
                    if (SpeechPrograms.IsChosen(values.DuckingPrograms, name)) continue;
                    var item = new MenuFlyoutItem { Text = name };
                    item.Click += (_, _) => Save(() => values.DuckingPrograms.Add(SpeechPrograms.ChoiceFor(name)));
                    menu.Items.Add(item);
                }
                if (menu.Items.Count == 0) menu.Items.Add(new MenuFlyoutItem { Text = T("No other program is using the speakers"), IsEnabled = false });
                menu.ShowAt(add);
            };
            programs.Children.Add(Card("\uE710", T("Another Program"), T("Lists the programs that can be heard on this PC right now. Start yours first if it's missing."), add));
        }
        Draw();
    }

    private static IReadOnlyList<string> RunningPrograms()
    {
        try { return AudioSessions.Programs(); }
        catch (Exception e)
        {
            Log.Error($"ducking: couldn't list the programs: {e.GetType().Name}");
            return [];
        }
    }
}
