using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace OpenMusic.App.Services;

/// <summary>
/// Names for screen readers where WinUI makes none (BUG-23): a button whose content is an icon and a word in a panel
/// has an empty name, though "Pause" with plain text has one. Such a button is labelled by its word, the TextBlock
/// itself, so a word that changes later (Play and Pause, Save and Saved) is read as it is now.
/// </summary>
internal static class AccessibleNames
{
    /// <summary>Walks what <see cref="Strings.Localize"/> walks; buttons made in code get <see cref="Label"/>.</summary>
    public static void Fill(object? node)
    {
        switch (node)
        {
            case ButtonBase button:
                Label(button);
                if (button is Button { Flyout: Flyout flyout }) Fill(flyout.Content);
                break;
            case ContentControl content:
                Fill(content.Content);
                break;
            case UserControl user:
                Fill(user.Content);
                break;
            case Panel panel:
                foreach (var child in panel.Children) Fill(child);
                break;
            case Border border:
                Fill(border.Child);
                break;
            case Viewbox viewbox:
                Fill(viewbox.Child);
                break;
            case ListViewBase list:
                Fill(list.Header);
                Fill(list.Footer);
                break;
            case ItemsControl items when items is not Selector:
                foreach (var item in items.Items) Fill(item);
                break;
        }
    }

    /// <summary>The button's first word in its content as its name, when it has none of its own.</summary>
    public static T Label<T>(T button) where T : ContentControl
    {
        if (button.Content is string || AutomationProperties.GetName(button).Length > 0 || AutomationProperties.GetLabeledBy(button) is not null)
            return button;
        if (FirstText(button.Content) is { } text) AutomationProperties.SetLabeledBy(button, text);
        return button;
    }

    /// <summary>The row's title for a choice in a settings row (a ComboBox has no name of its own).</summary>
    public static void Name(FrameworkElement control, string title)
    {
        if (control is Control and not ContentControl && AutomationProperties.GetName(control).Length == 0 && AutomationProperties.GetLabeledBy(control) is null)
            AutomationProperties.SetName(control, title);
    }

    /// <summary>Names a part of a control's template (an Expander's header toggle), once it is there.</summary>
    public static void NamePart(DependencyObject control, string part, string name)
    {
        if (Find(control, part) is { } found && AutomationProperties.GetName(found).Length == 0) AutomationProperties.SetName(found, name);
    }

    private static DependencyObject? Find(DependencyObject parent, string name)
    {
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement { Name: var n } && n == name) return child;
            if (Find(child, name) is { } deeper) return deeper;
        }
        return null;
    }

    private static TextBlock? FirstText(object? content) => content switch
    {
        TextBlock text => text,
        Panel panel => panel.Children.Select(FirstText).FirstOrDefault(t => t is not null),
        Border border => FirstText(border.Child),
        Viewbox viewbox => FirstText(viewbox.Child),
        _ => null,
    };
}
