using System.Globalization;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core.Library;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Pages;

/// <summary>The Recaps on top of Stats: the year's banner, the last week and the last month beside each other, then older
/// years and a menu with earlier months and weeks.</summary>
public sealed partial class StatsPage
{
    /// <summary>Which Recaps there are.</summary>
    private sealed record Recaps(IReadOnlyList<int> Years, IReadOnlyList<RecapSpan> Months, IReadOnlyList<RecapSpan> Weeks)
    {
        public static Recaps In(IReadOnlyList<PlayLog.Play> plays) => new(ListeningStats.RecapYears(plays),
            RecapSpan.Past(RecapKind.Month, plays, DateTimeOffset.Now), RecapSpan.Past(RecapKind.Week, plays, DateTimeOffset.Now));
    }

    private void DrawRecaps(Recaps recaps)
    {
        _recaps.Children.Clear();
        if (recaps.Years.Count > 0) _recaps.Children.Add(RecapBanner(recaps.Years[0]));
        // The newest of each, if it isn't from long ago: the rest is in the menu.
        var now = DateTimeOffset.Now;
        var latest = new List<RecapSpan>();
        if (recaps.Weeks.Count > 0 && recaps.Weeks[0] == RecapSpan.Last(RecapKind.Week, now)) latest.Add(recaps.Weeks[0]);
        if (recaps.Months.Count > 0 && recaps.Months[0] == RecapSpan.Last(RecapKind.Month, now)) latest.Add(recaps.Months[0]);
        if (latest.Count > 0)
        {
            var cards = new Grid { ColumnSpacing = 8 };
            foreach (var span in latest)
            {
                cards.ColumnDefinitions.Add(new ColumnDefinition());
                var card = RecapCards.Card(span, $"Recap{span.Kind}");
                Grid.SetColumn(card, cards.Children.Count);
                cards.Children.Add(card);
            }
            _recaps.Children.Add(Motion.Rise(cards, 0.1));
        }
        // In lines that wrap: with imported years there are many.
        var older = new FlowPanel { Spacing = 8, LineSpacing = 8 };
        foreach (var year in recaps.Years.Skip(1)) older.Children.Add(YearButton(year));
        var months = recaps.Months.Except(latest).ToList();
        var weeks = recaps.Weeks.Except(latest).ToList();
        if (months.Count + weeks.Count > 0) older.Children.Add(EarlierButton(months, weeks));
        if (older.Children.Count > 0) _recaps.Children.Add(older);
    }

    private static StackPanel Labelled(string text) => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 8,
        Children = { new FontIcon { Glyph = "", FontSize = 14 }, new TextBlock { Text = text } },
    };

    private static Button YearButton(int year)
    {
        var button = new Button { Content = Labelled(Strings.F("Recap {0}", year.ToString(CultureInfo.InvariantCulture))) };
        AutomationProperties.SetAutomationId(button, $"Recap-{year}");
        button.Click += (_, _) => ShellPage.Current.ShowRecap(year);
        return button;
    }

    private static DropDownButton EarlierButton(IReadOnlyList<RecapSpan> months, IReadOnlyList<RecapSpan> weeks)
    {
        var menu = new MenuFlyout();
        foreach (var span in months.Concat(weeks))
        {
            if (menu.Items.Count == months.Count && months.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
            var item = new MenuFlyoutItem { Text = RecapText.Title(span) };
            AutomationProperties.SetAutomationId(item, "Recap-" + span.Id);
            item.Click += (_, _) => _ = ShellPage.Current.ShowRecapAsync(span);
            menu.Items.Add(item);
        }
        var button = new DropDownButton { Content = Labelled(Strings.T("Earlier Months and Weeks")), Flyout = menu };
        AutomationProperties.SetAutomationId(button, "RecapEarlier");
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
        text.Children.Add(PageParts.Secondary(Strings.T("At the start of a week and a month, Home offers the Recap of the last one. You can close it there.")));
        row.Children.Add(text);
        Grid.SetColumn(toggle, 1);
        row.Children.Add(toggle);
        return Box(Strings.T("Home"), row);
    }
}
