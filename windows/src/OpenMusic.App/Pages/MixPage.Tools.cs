using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core.Library;
using static OpenMusic.App.Pages.PageParts;

namespace OpenMusic.App.Pages;

/// <summary>What a smart playlist says about itself under its name.</summary>
public sealed partial class MixPage
{
    private static void AddRules(StackPanel text, Mix mix)
    {
        if (App.Services.Smart.Get(mix.Id) is not { } rules) return;
        if (!rules.IsUnderstood)
        {
            text.Children.Add(Secondary(Strings.T("A newer version of Songless fills this playlist. Here it keeps the songs last found.")));
            return;
        }
        var words = new TextBlock { Text = SmartText.Describe(rules), Style = Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var edit = new HyperlinkButton { Content = Strings.T("Edit Rules…"), Padding = new Thickness(8, 4, 8, 4), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(edit, "MixEditRules");
        edit.Click += (_, _) => ShellPage.Current.Navigate("smart", mix.Id.ToString());
        var row = new Grid { ColumnSpacing = 8, HorizontalAlignment = HorizontalAlignment.Left };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(words);
        Grid.SetColumn(edit, 1);
        row.Children.Add(edit);
        text.Children.Add(row);
        if (mix.Tracks.Count == 0) text.Children.Add(Secondary(Strings.T("No song fits the rules right now. The playlist fills itself as soon as one does.")));
    }
}
