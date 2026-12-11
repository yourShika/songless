using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace OpenMusic.App.Pages;

/// <summary>A pill naming a service (its mark and name, or "All"), as the iPhone's ServiceChip: the artist and album
/// pages switch between services with a row of them. A chosen chip stays chosen until another one is.</summary>
public static class ServiceChip
{
    /// <param name="choose">Runs once the chip is chosen (a click, the keyboard or automation), after the event.</param>
    public static ToggleButton Make(string title, ProviderId? service, bool selected, bool loading, string automationId, Action choose)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (service is { } id) content.Children.Add(BrandMarks.For(id, 14));
        content.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
        if (loading) content.Children.Add(new ProgressRing { IsActive = true, Width = 12, Height = 12, MinWidth = 12, MinHeight = 12 });
        var chip = new ToggleButton
        {
            Content = content, IsChecked = selected,
            CornerRadius = new CornerRadius(16), Padding = new Thickness(12, 5, 14, 6),
        };
        AutomationProperties.SetAutomationId(chip, automationId);
        if (loading && service is { } s) AutomationProperties.SetName(chip, Strings.F("{0}, loading", s.DisplayName()));
        chip.Checked += (_, _) => chip.DispatcherQueue.TryEnqueue(() => choose());
        chip.Unchecked += (_, _) => chip.IsChecked = true;
        return chip;
    }
}
