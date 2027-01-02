using System.Globalization;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core.Library;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Pages;

/// <summary>The Recaps on top of Stats: the year's banner, then the older years. (Recaps are a year's only.)</summary>
public sealed partial class StatsPage
{
    /// <summary>Which Recaps there are.</summary>
    private sealed record Recaps(IReadOnlyList<int> Years)
    {
        public static Recaps In(IReadOnlyList<PlayLog.Play> plays) => new(ListeningStats.RecapYears(plays));
    }

    private void DrawRecaps(Recaps recaps)
    {
        _recaps.Children.Clear();
        if (recaps.Years.Count > 0) _recaps.Children.Add(RecapBanner(recaps.Years[0]));
        // In lines that wrap: with imported years there are many.
        var older = new FlowPanel { Spacing = 8, LineSpacing = 8 };
        foreach (var year in recaps.Years.Skip(1)) older.Children.Add(YearButton(year));
        if (older.Children.Count > 0) _recaps.Children.Add(older);
    }

    private static StackPanel Labelled(string text) => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 8,
        Children = { new FontIcon { Glyph = "", FontSize = 14 }, new TextBlock { Text = text } },
    };

    private static Button YearButton(int year)
    {
        var label = Strings.F("Recap {0}", year.ToString(CultureInfo.InvariantCulture));
        var button = new Button { Content = Labelled(label) };
        AutomationProperties.SetName(button, label);
        AutomationProperties.SetAutomationId(button, $"Recap-{year}");
        button.Click += (_, _) => ShellPage.Current.ShowRecap(year);
        return button;
    }

    /// <summary>At the end: whether Home shows the Recaps.</summary>
    private static FrameworkElement HomeSwitch()
    {
        var values = App.Services.Settings.Values;
        var toggle = new ToggleSwitch { IsOn = values.HomeStats, OnContent = "", OffContent = "", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(toggle, Strings.T("Recap on Home"));
        AutomationProperties.SetAutomationId(toggle, "HomeStatsSwitch");
        toggle.Toggled += (_, _) =>
        {
            values.HomeStats = toggle.IsOn;
            App.Services.Settings.Save();
        };
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = Strings.T("Recap on Home"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        text.Children.Add(PageParts.Secondary(Strings.T("In December, Home offers the year's Recap and a mix of your most played songs. You can close the Recap there.")));
        row.Children.Add(text);
        Grid.SetColumn(toggle, 1);
        row.Children.Add(toggle);
        return Box(Strings.T("Home"), row);
    }
}
