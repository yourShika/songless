using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

namespace OpenMusic.App.Pages;

/// <summary>A long list drawn in code, only as much of it as is in view (as Convert Playlist's check): the header with what
/// the page is about, then a row for each item.</summary>
internal static class SongRows
{
    public static ListView Make(string name, string automationId, object source, FrameworkElement header, Func<object, UIElement?> draw)
    {
        var list = new ListView
        {
            ItemsSource = source,
            SelectionMode = ListViewSelectionMode.None,
            Header = header,
            Padding = new Thickness(36, 20, 36, 12),
            // Tab goes through each row's buttons, not from the whole list to what's after it.
            TabFocusNavigation = Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Local,
            ItemContainerTransitions = [],
            ItemTemplate = (DataTemplate)XamlReader.Load("""<DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><Border /></DataTemplate>"""),
            ItemContainerStyle = (Style)XamlReader.Load("""
                <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="ListViewItem" BasedOn="{StaticResource DefaultListViewItemStyle}">
                  <Setter Property="HorizontalContentAlignment" Value="Stretch" />
                  <Setter Property="Padding" Value="0" />
                  <Setter Property="IsTabStop" Value="False" />
                </Style>
                """),
        };
        AutomationProperties.SetAutomationId(list, automationId);
        AutomationProperties.SetName(list, name);
        list.ContainerContentChanging += (_, e) =>
        {
            if (e.ItemContainer.ContentTemplateRoot is Border border) border.Child = e.InRecycleQueue ? null : draw(e.Item);
            e.Handled = true;
        };
        return list;
    }

    /// <summary>The list, and a bar of buttons that stays under it.</summary>
    public static Grid WithBar(ListView list, params UIElement[] buttons)
    {
        var bar = new Controls.FlowPanel { Spacing = 12, LineSpacing = 8, Margin = new Thickness(36, 12, 36, 16) };
        foreach (var button in buttons) bar.Children.Add(button);
        var edge = ConvertParts.Themed<Border>("<Border BorderThickness='0,1,0,0' BorderBrush='{ThemeResource DividerStrokeColorDefaultBrush}'/>");
        edge.Child = bar;
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(list);
        Grid.SetRow(edge, 1);
        root.Children.Add(edge);
        return root;
    }

    /// <summary>A button with a glyph and words.</summary>
    public static Button Button(string glyph, string text, string automationId, Action run, bool accent = false)
    {
        var button = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new FontIcon { Glyph = glyph, FontSize = 12 }, new TextBlock { Text = text } } },
        };
        if (accent) button.Style = PageParts.Style("AccentButtonStyle");
        AutomationProperties.SetAutomationId(button, automationId);
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => run();
        return button;
    }
}
