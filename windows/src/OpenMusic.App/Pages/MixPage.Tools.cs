using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core.Library;
using static OpenMusic.App.Pages.PageParts;

namespace OpenMusic.App.Pages;

/// <summary>What a smart or linked playlist says about itself under its name.</summary>
public sealed partial class MixPage
{
    private static async void Opened(Mix mix)
    {
        _ = App.Services.Smart.OpenedAsync(mix.Id);
        if (await App.Services.Links.OpenedAsync(mix.Id) is { } outcome) MediaMenus.Tell(mix, outcome, always: false);
    }

    private static void AddLink(StackPanel text, Mix mix)
    {
        var links = App.Services.Links;
        if (links.Get(mix.Id) is not { } link) return;
        var looking = links.IsLooking(mix.Id);
        var parts = new List<string> { Strings.F("Linked with “{0}” on {1}", link.Source.Title, PlaylistLinks.ServiceName(link)) };
        if (looking) parts.Add(Strings.T("checking…"));
        else if (links.ErrorOf(mix.Id) is { } error) parts.Add(error);
        else if (link.Checked is { } at)
        {
            var when = DateTimeOffset.FromUnixTimeMilliseconds(at).ToLocalTime();
            parts.Add(Strings.F("checked {0}", when.ToString(when.Date == DateTimeOffset.Now.Date ? "t" : "g", System.Globalization.CultureInfo.CurrentCulture)));
        }
        var row = new Controls.FlowPanel { Spacing = 16 };
        row.Children.Add(new TextBlock { Text = string.Join(" · ", parts), Style = Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap });
        row.Children.Add(Link(Strings.T("Check Now"), "MixCheckLink", () => _ = MediaMenus.CheckLinkAsync(mix), !looking));
        row.Children.Add(Link(Strings.T("Options…"), "MixLinkOptions", () => _ = MediaMenus.LinkOptionsAsync(mix)));
        text.Children.Add(row);
        if (link.Gone is not { Count: > 0 and var gone }) return;
        var waiting = new Controls.FlowPanel { Spacing = 16 };
        waiting.Children.Add(new TextBlock { Text = gone == 1 ? Strings.T("1 song is no longer there.") : Strings.F("{0} songs are no longer there.", gone), Style = Style("BodyStrongTextBlockStyle") });
        waiting.Children.Add(Link(Strings.T("Keep or Remove…"), "MixLinkGone", () => _ = MediaMenus.GoneAsync(mix)));
        text.Children.Add(waiting);
    }

    private static HyperlinkButton Link(string text, string id, Action run, bool enabled = true)
    {
        var link = new HyperlinkButton { Content = text, Padding = new Thickness(0, 4, 0, 4), IsEnabled = enabled };
        AutomationProperties.SetAutomationId(link, id);
        link.Click += (_, _) => run();
        return link;
    }

    private static void AddRules(StackPanel text, Mix mix)
    {
        if (App.Services.Smart.Get(mix.Id) is not { } rules) return;
        if (!rules.IsUnderstood)
        {
            text.Children.Add(Secondary(Strings.T("A newer version of Songless fills this playlist. Here it keeps the songs last found.")));
            return;
        }
        var words = new TextBlock { Text = SmartText.Describe(rules), Style = Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var edit = Link(Strings.T("Edit Rules…"), "MixEditRules", () => ShellPage.Current.Navigate("smart", mix.Id.ToString()));
        edit.VerticalAlignment = VerticalAlignment.Center;
        var row = new Grid { ColumnSpacing = 16, HorizontalAlignment = HorizontalAlignment.Left };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(words);
        Grid.SetColumn(edit, 1);
        row.Children.Add(edit);
        text.Children.Add(row);
        if (App.Services.Smart.IsFilledElsewhere(mix.Id))
        {
            var elsewhere = new Controls.FlowPanel { Spacing = 16 };
            elsewhere.Children.Add(new TextBlock
            {
                Text = Strings.T("Another device fills this playlist: downloads, measured tempos and new songs aren't the same on every device."),
                Style = Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap,
            });
            elsewhere.Children.Add(Link(Strings.T("Fill on This Device"), "MixFillHere", () => _ = App.Services.Smart.FillHereAsync(mix.Id)));
            text.Children.Add(elsewhere);
        }
        if (mix.Tracks.Count == 0) text.Children.Add(Secondary(Strings.T("No song fits the rules right now. The playlist fills itself as soon as one does.")));
    }
}
