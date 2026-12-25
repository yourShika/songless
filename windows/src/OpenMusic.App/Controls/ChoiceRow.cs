using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace OpenMusic.App.Controls;

/// <summary>A few things to pick one of, for the keyboard one stop with the arrows inside: side by side in one frame (tabs, a
/// switch), or as buttons on a grid. They stay the same elements, so the one that was just used keeps the focus.</summary>
public sealed partial class ChoiceRow<T> : UserControl where T : struct
{
    private readonly List<(T Value, RadioButton Button)> _buttons = [];
    private readonly Grid _grid = new() { TabFocusNavigation = KeyboardNavigationMode.Once };
    private readonly Action<T> _pick;
    private readonly bool _framed;
    private readonly double _spacing;
    private int _columns;
    private bool _showing;

    /// <param name="columns">0: side by side in one frame.</param>
    /// <param name="fills">In a frame: as wide as there is room, all alike.</param>
    public ChoiceRow(IEnumerable<(T Value, object Content, string Id)> choices, Action<T> pick, int columns = 0, bool fills = false)
    {
        (_pick, _framed, _spacing) = (pick, columns == 0, columns == 0 ? 0 : 8);
        IsTabStop = false;
        _grid.GettingFocus += Grid_GettingFocus;
        foreach (var (value, content, id) in choices)
        {
            var button = new RadioButton { Content = content, Style = Ui.Style(_framed ? "SegmentStyle" : "ChoiceStyle") };
            AutomationProperties.SetAutomationId(button, id);
            // Checked by the arrows, clicked by the pointer (also the one that is picked already).
            button.Checked += (_, _) => Picked(value);
            button.Click += (_, _) => Picked(value);
            _buttons.Add((value, button));
            _grid.Children.Add(button);
        }
        (_grid.ColumnSpacing, _grid.RowSpacing) = (_spacing, _spacing);
        if (_framed)
        {
            HorizontalAlignment = fills ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
            for (var i = 0; i < _buttons.Count; i++)
            {
                _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = fills ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
                Grid.SetColumn(_buttons[i].Button, i);
            }
            Content = new Border { Child = _grid, Style = Ui.Style("SegmentFrameStyle") };
        }
        else
        {
            Content = _grid;
            Columns = columns;
        }
    }

    /// <summary>How many beside each other on the grid, all as wide.</summary>
    public int Columns
    {
        get => _columns;
        set
        {
            if (_framed || value == _columns) return;
            _columns = value;
            _grid.ColumnDefinitions.Clear();
            _grid.RowDefinitions.Clear();
            for (var i = 0; i < value; i++) _grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (var i = 0; i < _buttons.Count; i++)
            {
                if (i % value == 0) _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(_buttons[i].Button, i / value);
                Grid.SetColumn(_buttons[i].Button, i % value);
            }
        }
    }

    public IEnumerable<RadioButton> Buttons => _buttons.Select(b => b.Button);

    /// <summary>Marks what is picked now; null: none of them.</summary>
    public void Show(T? picked)
    {
        _showing = true;
        foreach (var (value, button) in _buttons)
        {
            var on = picked is { } it && EqualityComparer<T>.Default.Equals(value, it);
            if (button.IsChecked != on) button.IsChecked = on;
        }
        _showing = false;
    }

    /// <summary>One that isn't there now; the others share its room.</summary>
    public void Hide(T value, bool hidden)
    {
        var at = _buttons.FindIndex(b => EqualityComparer<T>.Default.Equals(b.Value, value));
        _buttons[at].Button.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        _grid.ColumnDefinitions[at].Width = hidden ? new GridLength(0) : new GridLength(1, HorizontalAlignment == HorizontalAlignment.Stretch ? GridUnitType.Star : GridUnitType.Auto);
    }

    /// <summary>Tab comes in at the one that is picked, not at the first: the arrows go on from there.</summary>
    private void Grid_GettingFocus(UIElement sender, GettingFocusEventArgs e)
    {
        if (e.Direction is not (FocusNavigationDirection.Next or FocusNavigationDirection.Previous)
            || _buttons.Exists(b => ReferenceEquals(b.Button, e.OldFocusedElement))
            || _buttons.Find(b => b.Button.IsChecked == true).Button is not { } picked || ReferenceEquals(picked, e.NewFocusedElement)) return;
        e.TrySetNewFocusedElement(picked);
    }

    private void Picked(T value)
    {
        if (!_showing) _pick(value);
    }
}
