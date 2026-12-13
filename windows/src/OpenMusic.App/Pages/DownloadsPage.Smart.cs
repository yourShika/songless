using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Services;

namespace OpenMusic.App.Pages;

/// <summary>Smart Downloads on the Downloads page: what they use of their limit and what they're doing, and the way to
/// their settings. Off, one line says what they are.</summary>
public sealed partial class DownloadsPage
{
    private readonly SmartMeter _smartMeter = new();
    private readonly TextBlock _smartAbout = new() { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _smartButtonText = new();

    private Grid SmartCard()
    {
        var grid = new Grid { Style = Ui.Style("OpenMusicCardGridStyle"), Margin = new Thickness(0, 12, 0, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new FontIcon { Glyph = "\uE945", VerticalAlignment = VerticalAlignment.Center });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = Strings.T("Smart Downloads") });
        _smartAbout.Text = Strings.T("Keep what you'll probably hear next offline, up to a limit");
        text.Children.Add(_smartAbout);
        text.Children.Add(_smartMeter);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var open = new Button { Content = _smartButtonText, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(open, "DownloadsSmartSettings");
        open.Click += (_, _) => ShellPage.Current.Navigate("settings", "downloads");
        Grid.SetColumn(open, 2);
        grid.Children.Add(open);
        AutomationProperties.SetAutomationId(grid, "DownloadsSmartCard");
        return grid;
    }

    private void DrawSmart()
    {
        var smart = Center.Smart;
        var used = smart.Runs || smart.Count > 0;
        _smartAbout.Visibility = used ? Visibility.Collapsed : Visibility.Visible;
        _smartMeter.Visibility = used ? Visibility.Visible : Visibility.Collapsed;
        _smartButtonText.Text = smart.IsOn ? Strings.T("Settings") : Strings.T("Set Up");
        if (used) _smartMeter.Draw();
    }
}
