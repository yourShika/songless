using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Services;

/// <summary>The keys a song list handles itself (Controls/TrackList), for the overview.</summary>
public static partial class Shortcuts
{
    public static IReadOnlyList<(string Action, string Keys)> InLists { get; } =
    [
        ("Play", "Enter"),
        ("Play Next", "Ctrl+Enter"),
        ("Add to Queue", "Alt+Enter"),
        ("Add to Playlist", "Ctrl+Shift+P"),
        ("Remove from the List", "Delete"),
        ("Select Several Songs", "Shift+Down"),
        ("Select All", "Ctrl+A"),
    ];

    private static void AddListKeys(StackPanel list)
    {
        list.Children.Add(new TextBlock
        {
            Text = Strings.T("In Song Lists"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], Margin = new Thickness(0, 14, 0, 4),
        });
        foreach (var (action, keys) in InLists) list.Children.Add(Row(Strings.T(action), KeyCap(KeysText(keys))));
    }

    private static Grid Row(string action, Border keys)
    {
        var row = new Grid { ColumnSpacing = 24, Padding = new Thickness(0, 3, 0, 3) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = action, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(keys, 1);
        row.Children.Add(keys);
        return row;
    }
}
