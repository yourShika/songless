using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Songless.Mobile.PlayerViews;

/// <summary>The transition editor's one grid: where everything in the panel begins and ends, how far rows and groups are apart,
/// and how high its small controls are drawn (a finger has 48).</summary>
internal static class EditorGrid
{
    public const double Edge = 18, Row = 12, Group = 20, Control = 36, Corner = 10;
    public static readonly IBrush Fill = Look.White(0.1), Dim = Look.White(0.6);

    /// <summary>Beside a line and under the songs.</summary>
    public static Press Small(string text, Action tapped) => new Press
    {
        Shrink = 0.96, Height = Control, OnTap = () => { Haptics.Selection(); tapped(); },
        Child = Ui.Rounded(new Fit { Child = Ui.Text(text, Style.Subheadline, Brushes.White, FontWeight.Medium) }.Center(), Fill, Corner, new Thickness(14, 0)),
    }.Named(text).Reach(0, 6);

    /// <summary>Minus or plus: held down it goes on.</summary>
    /// <param name="step">False: no further until it is pressed anew.</param>
    public static Press Step(string icon, string name, Func<bool> step)
    {
        bool Go() { Haptics.Selection(); return step(); }
        return new Press
        {
            Shrink = 0.92, Width = 44, Height = Control, DisabledOpacity = 0.35, OnTap = () => Go(), OnHeld = Go,
            Child = Ui.Rounded(Ui.Icon(icon, 16, Brushes.White).Center(), Fill, Corner),
        }.Named(name).Reach(4, 6);
    }
}

/// <summary>What something is, and its control at the right edge; that below it where the words are too long.</summary>
internal sealed class EditorLine : Panel
{
    private const double Under = 8;
    private bool _below;

    public EditorLine(Control title, Control control) => Children.AddRange([title, control]);

    protected override Size MeasureOverride(Size available)
    {
        var (title, control) = (Children[0], Children[1]);
        control.Measure(available);
        title.Measure(Size.Infinity);
        _below = title.DesiredSize.Width + EditorGrid.Row + control.DesiredSize.Width > available.Width;
        if (_below) title.Measure(available);
        return new Size(available.Width, _below ? title.DesiredSize.Height + Under + control.DesiredSize.Height : Math.Max(EditorGrid.Control, Math.Max(title.DesiredSize.Height, control.DesiredSize.Height)));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (title, control) = (Children[0], Children[1]);
        var (a, b) = (title.DesiredSize, control.DesiredSize);
        title.Arrange(new Rect(0, _below ? 0 : (final.Height - a.Height) / 2, _below ? final.Width : a.Width, a.Height));
        control.Arrange(new Rect(_below ? 0 : final.Width - b.Width, _below ? a.Height + Under : (final.Height - b.Height) / 2, Math.Min(b.Width, final.Width), b.Height));
        return final;
    }
}

/// <summary>One of several ways to pick, or the way to one's own.</summary>
internal sealed class Chip : Press
{
    private const double Side = 10, Sign = 18, Gap = 8;
    private readonly Border _on = new() { CornerRadius = new CornerRadius(EditorGrid.Corner), Background = Look.AccentOnDark, Opacity = 0.16, IsVisible = false },
        _edge = new() { CornerRadius = new CornerRadius(EditorGrid.Corner), BorderBrush = Look.AccentOnDark, BorderThickness = new Thickness(1.5), IsVisible = false };

    private readonly TextBlock _words;
    private readonly double _size, _beside, _word;

    /// <summary>How small its words have to be drawn there so that the longest one doesn't break. 1: as they are.</summary>
    public double Fits(double wide) => Math.Min(1, (wide - _beside) / _word);
    public double Shrunk { set { if (_words.FontSize != _size * value) _words.FontSize = _size * value; } }

    public Chip(string text, string? icon, Action tapped)
    {
        (Shrink, MinHeight, IsChecked) = (0.97, 44, false);
        OnTap = () => { Haptics.Selection(); tapped(); };
        _words = Ui.Text(text, Style.Subheadline, Brushes.White, FontWeight.Medium, lines: 6);
        (_size, _beside) = (_words.FontSize, 2 * Side + (icon is null ? 0 : Sign + Gap));
        _word = Math.Ceiling(text.Split(' ').Max(word =>
        {
            var one = Ui.Text(word, Style.Subheadline, null, FontWeight.Medium);
            one.Measure(Size.Infinity);
            return one.DesiredSize.Width;
        })) + 1;
        Child = Ui.Layers(new Border { CornerRadius = new CornerRadius(EditorGrid.Corner), Background = EditorGrid.Fill }, _on, _edge,
            Ui.Row(Gap, icon is null ? null : new Panel { Width = Sign, Children = { Ui.Icon(icon, 16, Brushes.White).Center() } }, _words.Grow()).Pad(Side, 4, Side, 4));
        this.Named(text);
    }

    public bool IsOn { set => (_on.IsVisible, _edge.IsVisible, IsChecked) = (value, value, value); }
}

/// <summary>Chips in two columns of one width, those in a row equally high; in one where a word would break, or all of them would
/// have to be written much smaller.</summary>
internal sealed class ChipGrid : Panel
{
    private readonly Chip? _corner;

    /// <param name="corner">Stands at the end of the first row, however many follow.</param>
    public ChipGrid(IEnumerable<Chip> chips, Chip? corner = null)
    {
        _corner = corner;
        Children.AddRange(chips);
        if (corner is not null) Children.Add(corner);
    }

    private (List<Control[]> Rows, double Wide) Lay(double all)
    {
        var half = (all - EditorGrid.Row) / 2;
        var fits = Children.OfType<Chip>().Min(c => c.Fits(half));
        var columns = fits >= 0.88 ? 2 : 1;
        foreach (var chip in Children.OfType<Chip>()) chip.Shrunk = columns == 2 ? fits : 1;
        var chips = Children.Where(c => c.IsVisible && c != _corner).ToList();
        if (_corner is { IsVisible: true }) chips.Insert(Math.Min(columns - 1, chips.Count), _corner);
        return ([.. chips.Chunk(columns)], columns == 2 ? half : all);
    }

    protected override Size MeasureOverride(Size available)
    {
        var (rows, wide) = Lay(available.Width);
        foreach (var chip in rows.SelectMany(r => r)) chip.Measure(new Size(Math.Max(0, wide), double.PositiveInfinity));
        return new Size(available.Width, rows.Sum(r => r.Max(c => c.DesiredSize.Height)) + Math.Max(0, rows.Count - 1) * EditorGrid.Row);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (rows, wide) = Lay(final.Width);
        var y = 0.0;
        foreach (var row in rows)
        {
            var high = row.Max(c => c.DesiredSize.Height);
            for (var i = 0; i < row.Length; i++) row[i].Arrange(new Rect(i * (wide + EditorGrid.Row), y, Math.Max(0, wide), high));
            y += high + EditorGrid.Row;
        }
        return final;
    }
}

/// <summary>A row of the Position tab's table: what it is, its value, and minus and plus at the right edge. The whole table has its
/// names beside the values or above them (<see cref="IsTall"/>), so that every row looks the same.</summary>
internal sealed class EditorRow : Panel
{
    private const double Sign = 12, Beside = 6, Buttons = 44 + 8 + 44;
    private readonly TextBlock _name, _value = Ui.Text("", Style.Subheadline, Brushes.White, FontWeight.Medium);
    private readonly Fit _fit;
    private readonly Control _words;
    private readonly Spinner? _spinner;
    private readonly Press _minus, _plus;
    private bool _tall;

    /// <summary>For the rows whose value opens a menu.</summary>
    public Press? Opens { get; }

    /// <param name="range">Where TalkBack moves the value itself.</param>
    public EditorRow(string name, Press minus, Press plus, Action<Press>? opens = null, IStepRange? range = null)
    {
        (_minus, _plus) = (minus, plus);
        _name = Ui.Text(name, Style.Subheadline, Brushes.White);
        _fit = new Fit { Child = _value, Least = 0.5 };
        Control sign = opens is null ? _spinner = new Spinner { Foreground = EditorGrid.Dim, IsVisible = false } : Ui.Icon("chevron.up.chevron.down", Sign, EditorGrid.Dim);
        _words = new Words(this, new Fit { Child = _name, Least = 0.55 }, _fit, sign);
        if (opens is null) Children.Add(_words);
        else
        {
            var press = Opens = new ValuePress(range) { Shrink = 1, Dim = 0.6, DisabledOpacity = 0.5, Child = _words };
            press.OnTap = () => opens(press);
            Children.Add(press);
        }
        Children.Add(minus);
        Children.Add(plus);
    }

    /// <summary>The most there could be to read: the table keeps its shape, and minus and plus stay under the finger, whatever is
    /// picked.</summary>
    public string Longest { get; set; } = "";
    public string Value { get => _value.Text ?? ""; set => _value.Text = value; }
    /// <summary>The beat there is being measured.</summary>
    public bool Waits { set { if (_spinner is { } spinner) spinner.IsVisible = value; } }

    /// <summary>The width it needs with everything beside each other. (A little too narrow, the value is drawn smaller.)</summary>
    public double Least
    {
        get
        {
            _name.Measure(Size.Infinity);
            var longest = Ui.Text(Longest, Style.Subheadline, null, FontWeight.Medium);
            longest.Measure(Size.Infinity);
            return _name.DesiredSize.Width + EditorGrid.Row + longest.DesiredSize.Width * 0.9 + Beside + Sign + EditorGrid.Row + Buttons;
        }
    }

    /// <summary>The name above the value.</summary>
    public bool IsTall
    {
        get => _tall;
        set
        {
            if (_tall == value) return;
            _tall = value;
            var like = Ui.Text("", value ? Style.Footnote : Style.Subheadline);
            (_name.FontSize, _name.LineHeight, _name.LetterSpacing, _name.Foreground) = (like.FontSize, like.LineHeight, like.LetterSpacing, value ? EditorGrid.Dim : Brushes.White);
            InvalidateMeasure();
            _words.InvalidateMeasure();
        }
    }

    protected override Size MeasureOverride(Size available)
    {
        _minus.Measure(Size.Infinity);
        _plus.Measure(Size.Infinity);
        Children[0].Measure(new Size(Math.Max(0, available.Width - Buttons - EditorGrid.Row), double.PositiveInfinity));
        return new Size(available.Width, Math.Max(EditorGrid.Control, Children[0].DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        Children[0].Arrange(new Rect(0, 0, Math.Max(0, final.Width - Buttons - EditorGrid.Row), final.Height));
        var y = (final.Height - EditorGrid.Control) / 2;
        _minus.Arrange(new Rect(final.Width - Buttons, y, 44, EditorGrid.Control));
        _plus.Arrange(new Rect(final.Width - 44, y, 44, EditorGrid.Control));
        return final;
    }

    private sealed class ValuePress(IStepRange? range) : Press
    {
        protected override Avalonia.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => range is null ? base.OnCreateAutomationPeer() : new StepperPeer(this, range);
    }

    private sealed class Words : Panel
    {
        private readonly EditorRow _row;
        private readonly Control _sign;

        public Words(EditorRow row, Control name, Control value, Control sign)
        {
            (_row, _sign) = (row, sign);
            Children.AddRange([name, value, sign]);
        }

        protected override Size MeasureOverride(Size available)
        {
            var (name, value) = (Children[0], Children[1]);
            name.Measure(new Size(available.Width, double.PositiveInfinity));
            _sign.Measure(new Size(Sign, Sign));
            value.Measure(new Size(Math.Max(0, available.Width - Beside - Sign - (_row.IsTall ? 0 : name.DesiredSize.Width + EditorGrid.Row)), double.PositiveInfinity));
            return new Size(available.Width, _row.IsTall ? name.DesiredSize.Height + value.DesiredSize.Height : Math.Max(name.DesiredSize.Height, value.DesiredSize.Height));
        }

        protected override Size ArrangeOverride(Size final)
        {
            var (a, b) = (Children[0].DesiredSize, Children[1].DesiredSize);
            // Beside its name every value ends on one edge; below it every one begins at the left.
            var (x, top) = _row.IsTall ? (0.0, (final.Height - a.Height - b.Height) / 2) : (final.Width - Beside - Sign - b.Width, 0.0);
            Children[0].Arrange(new Rect(0, _row.IsTall ? top : (final.Height - a.Height) / 2, a.Width, a.Height));
            var y = _row.IsTall ? top + a.Height : (final.Height - b.Height) / 2;
            Children[1].Arrange(new Rect(x, y, b.Width, b.Height));
            _sign.Arrange(new Rect(x + b.Width + Beside, y + (b.Height - Sign) / 2, Sign, Sign));
            return final;
        }
    }
}
