using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Settings › General › Graphics: which card draws the app, or the processor. Windows keeps the pick.</summary>
public sealed partial class SettingsPage
{
    private void BuildGraphicsSection()
    {
        Body.Children.Add(Header(T("Graphics")));
        var pick = AppGraphics.Pick;
        var options = new List<(string Tag, string Text)> { (GraphicsPreference.Automatic, T("Automatic")) };
        options.AddRange(AppGraphics.Cards().Select(c => (c.Card.ToString(), c.Name)));
        options.Add((GraphicsCard.Processor.ToString(), T("Processor (CPU)")));
        // Picked in Windows' own settings, or a card that is out of the PC now.
        if (!options.Any(o => o.Tag == pick))
            options.Insert(1, (pick, pick switch
            {
                GraphicsPreference.Saving => T("Power Saving (Set in Windows)"),
                GraphicsPreference.Fast => T("High Performance (Set in Windows)"),
                _ => T("A card that isn't connected"),
            }));
        var restart = new InfoBar
        {
            Severity = InfoBarSeverity.Informational,
            Title = T("Restart Songless to switch the graphics."),
            IsClosable = false,
            IsOpen = pick != AppGraphics.Started,
            ActionButton = new Button { Content = T("Restart Now") },
        };
        ((Button)restart.ActionButton).Click += (_, _) => Restart(T("Close and open Songless again to switch the graphics."));
        ComboBox box = null!;
        box = Combo(options, pick, tag =>
        {
            if (tag == AppGraphics.Pick) return;
            if (!AppGraphics.Set(tag))
            {
                ShellPage.Current.ShowNotice(T("Windows didn't save this setting."), InfoBarSeverity.Error);
                box.SelectedIndex = Math.Max(0, options.FindIndex(o => o.Tag == AppGraphics.Pick));
            }
            restart.IsOpen = AppGraphics.Pick != AppGraphics.Started;
        }, "GraphicsBox");
        AutomationProperties.SetName(box, T("Graphics Card or CPU"));
        Body.Children.Add(Card("\uE7F4", T("Graphics Card or CPU"),
            T("Automatic leaves it to Windows. The processor draws without a graphics card, which can be slower with a Canvas or moving lyrics. It's the same setting as in Windows under Display, Graphics."), box));
        Body.Children.Add(restart);
    }
}
