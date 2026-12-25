using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenMusic.Core;

namespace Songless.Mobile.Views;

/// <summary>A sheet that must not close by a swipe or a tap beside it right now (interactiveDismissDisabled).</summary>
public interface IStays
{
    bool Stays { get; }
    /// <summary>One of them was tried all the same.</summary>
    void Held() { }
}

/// <summary>A sheet with a form in it, as iOS shows one: the title in the middle, Cancel on the left, the button that takes
/// it on the right, and pages of its own behind rows.</summary>
public abstract class FormSheet : Panel, IPages
{
    private readonly List<(string Title, Action<Stack> Fill, double At)> _pages = [];
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
    private readonly Bar _bar = new() { Height = 44, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(16, 18, 16, 0) };
    private readonly Panel _float = new() { VerticalAlignment = VerticalAlignment.Bottom };
    private readonly Motion _slide;
    private Press? _done;
    private TextBlock? _title;
    private bool _canDone = true, _built;

    protected static AppModel Model => AppModel.Current;

    protected FormSheet()
    {
        _slide = new Motion(this, v => { _scroll.RenderTransform = new TranslateTransform(v * Bounds.Width * 0.3, 0); _scroll.Opacity = 1 - Math.Abs(v); });
        Children.Add(_scroll);
        Children.Add(new Border { Height = 70, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Background = Look.Sheet, OpacityMask = Fading() });
        Children.Add(_bar);
        Children.Add(_float);
    }

    private static LinearGradientBrush Fading() => new()
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = { new(Colors.Black, 0), new(Colors.Black, 0.6), new(Colors.Transparent, 1) },
    };

    protected abstract string Title { get; }
    /// <summary>The button on the right. Null: a check that only closes.</summary>
    protected virtual string? DoneText => null;
    protected virtual void Done() => Close();
    /// <summary>The button on the left of a sheet with <see cref="DoneText"/>.</summary>
    protected virtual void Cancel() => Close();
    protected abstract void Fill(Stack into);
    protected virtual double BottomRoom => 40;

    protected bool CanDone
    {
        get => _canDone;
        set
        {
            _canDone = value;
            if (_done is not null) _done.IsEnabled = value;
        }
    }

    /// <summary>What stays at the bottom over the form.</summary>
    protected void Float(Control? view)
    {
        _float.Children.Clear();
        if (view is null) return;
        _float.Children.Add(view);
        _float.Margin = new Thickness(0, 0, 0, 8 + Safe);
    }

    private static double Safe => Shell.Current?.Safe.Bottom ?? 0;
    protected bool IsOnFirstPage => _pages.Count <= 1;
    protected void Close() => Sheet.CloseFrom(this);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_built) return;
        _built = true;
        _pages.Add(("", Fill, 0));
        Write();
    }

    protected void Open(string title, Action<Stack> fill)
    {
        _pages[^1] = _pages[^1] with { At = _scroll.Offset.Y };
        _pages.Add((title, fill, 0));
        Write();
        _scroll.Offset = default;
        _slide.Set(0.9);
        _slide.Spring(0, 0.35, 1);
    }

    public virtual bool GoBack()
    {
        if (_pages.Count <= 1) return false;
        _pages.RemoveAt(_pages.Count - 1);
        Write();
        var at = _pages[^1].At;
        Dispatcher.UIThread.Post(() => _scroll.Offset = new Vector(0, at), DispatcherPriority.Loaded);
        _slide.Set(-0.9);
        _slide.Spring(0, 0.35, 1);
        return true;
    }

    /// <summary>Writes the page shown anew; it stays where it was scrolled to.</summary>
    protected void Write()
    {
        if (!_built) return;
        _bar.Children.Clear();
        var first = _pages.Count == 1;
        _title = Ui.Text(first ? Title : _pages[^1].Title, Style.Headline).Center();
        _bar.Children.Add(_title);
        _done = null;
        if (!first) _bar.Children.Add(Glassy.Circle("chevron.left", () => GoBack(), L.T("Back")).At(HorizontalAlignment.Left));
        else if (DoneText is { } text)
        {
            _bar.Children.Add(Glassy.Circle("xmark", Cancel, L.T("Cancel")).At(HorizontalAlignment.Left));
            if (text.Length > 0)
                _bar.Children.Add(_done = new Press
                {
                    Shrink = 0.94, HorizontalAlignment = HorizontalAlignment.Right, OnTap = Done, IsEnabled = _canDone,
                    Child = Ui.Rounded(Ui.Text(text, Style.Headline, Look.OnAccent).Center(), Look.Accent, 22, new Thickness(16, 0)).Frame(height: 44),
                }.Named(text));
        }
        else
            _bar.Children.Add(_done = new Press
            {
                Shrink = 0.92, HorizontalAlignment = HorizontalAlignment.Right, OnTap = Done,
                Child = Ui.Rounded(Ui.Icon("checkmark", 20, Look.OnAccent).Center(), Look.Accent, 22).Frame(44, 44),
            }.Named(L.T("Done")));
        var column = new Stack { Margin = new Thickness(16, 80, 16, BottomRoom + Safe) };
        _pages[^1].Fill(column);
        _scroll.Content = column;
    }

    protected void TitleChanged()
    {
        if (_title is not null && _pages.Count == 1) _title.Text = Title;
    }

    /// <summary>For screenshots.</summary>
    public void ScrollBy(double y) => _scroll.Offset = new Vector(0, Math.Max(0, _scroll.Offset.Y + y));
}

/// <summary>A sheet's top: the title in the middle, as long as it fits between the buttons there; else in what is left.</summary>
public sealed class Bar : Panel
{
    protected override Size MeasureOverride(Size available)
    {
        double left = 0, right = 0;
        foreach (var child in Children.Skip(1))
        {
            child.Measure(available);
            if (child.HorizontalAlignment == HorizontalAlignment.Right) right = child.DesiredSize.Width + 10;
            else left = child.DesiredSize.Width + 10;
        }
        if (Children.Count > 0) Children[0].Measure(new Size(Math.Max(0, available.Width - left - right), available.Height));
        (_left, _right) = (left, right);
        return new Size(available.Width, 44);
    }

    private double _left, _right;

    protected override Size ArrangeOverride(Size final)
    {
        foreach (var child in Children.Skip(1)) child.Arrange(new Rect(final));
        if (Children.Count == 0) return final;
        var width = Children[0].DesiredSize.Width;
        var x = Math.Clamp((final.Width - width) / 2, _left, Math.Max(_left, final.Width - _right - width));
        Children[0].Arrange(new Rect(x, 0, width, final.Height));
        return final;
    }
}

/// <summary>The rows of iOS's grouped lists (the same look as Settings).</summary>
public static class Forms
{
    public static IBrush CardColor => Look.IsDark ? Look.Solid(Color.Parse("#2C2C2E")) : Look.Card;

    public static void Section(Stack into, string? header, string? footer, params Control?[] rows)
    {
        if (header is not null) into.Children.Add(Ui.Text(header, Style.Headline, Look.Secondary, lines: 2).Pad(16, 0, 16, 8));
        Card(into, rows);
        if (!string.IsNullOrEmpty(footer)) into.Children.Add(Ui.Text(footer, Style.Footnote, Look.Secondary, lines: 14).Pad(16, 8, 16, 0));
        into.Children.Add(new Border { Height = 28 });
    }

    /// <summary>Rows on one card, with lines between them.</summary>
    public static Stack Card(Stack into, params Control?[] rows)
    {
        var column = new Stack();
        foreach (var row in rows.OfType<Control>())
        {
            if (column.Children.Count > 0) column.Children.Add(Ui.Divider(16, 16));
            column.Children.Add(row);
        }
        if (column.Children.Count > 0)
            into.Children.Add(new Border { Background = CardColor, CornerRadius = new CornerRadius(26), ClipToBounds = true, Child = column });
        return column;
    }

    /// <summary>A row that does something: its text in the accent color.</summary>
    public static Control Button(string text, Action tapped, string? icon = null, IBrush? color = null, bool enabled = true) => new RowPress
    {
        OnTap = tapped, MinHeight = 52, IsEnabled = enabled,
        Child = Ui.Row(12, icon is null ? null : Ui.Icon(icon, 20, color ?? Look.Accent), Ui.Text(text, Style.Body, color ?? Look.Accent, lines: 2).Grow()).Pad(16, 8, 16, 8),
    }.Named(text);

    /// <summary>A row that opens something.</summary>
    public static Control Opens(string title, string? subtitle, Action tapped, Control? leading = null, string? value = null) => new RowPress
    {
        OnTap = tapped, MinHeight = 54,
        Child = Ui.Row(12, leading, Ui.Column(1, Ui.Text(title, lines: 2), string.IsNullOrEmpty(subtitle) ? null : Ui.Text(subtitle, Style.Footnote, Look.Secondary, lines: 3)).Grow(),
            value is null ? null : Ui.Text(value, Style.Body, Look.Secondary), Ui.Icon("chevron.right", 14, Look.Tertiary)).Pad(16, 8, 16, 8),
    }.Named(title);

    public static Control Switch(string title, bool on, Action<bool> set, string? subtitle = null)
    {
        var toggle = new Pages.Toggle(on) { Changed = set };
        return new Press
        {
            Shrink = 1, Dim = 1, MinHeight = 54, OnTap = toggle.Flip,
            Child = Ui.Row(12, Ui.Column(1, Ui.Text(title, lines: 3), string.IsNullOrEmpty(subtitle) ? null : Ui.Text(subtitle, Style.Footnote, Look.Secondary, lines: 8)).Grow(), toggle).Pad(16, 8, 16, 8),
        }.Named(title);
    }

    public static Control Words(string text, IBrush? color = null) => Ui.Text(text, Style.Body, color, lines: 12).Pad(16, 14, 16, 14);

    /// <summary>One of a few, chosen in a menu: the label, what is chosen, and the two small arrows.</summary>
    public static Control Picker<T>(string label, IReadOnlyList<(T Value, string Text)> all, T picked, Action<T> pick)
    {
        var same = EqualityComparer<T>.Default;
        var shown = Ui.Text(all.FirstOrDefault(a => same.Equals(a.Value, picked)).Text ?? "", Style.Body, Look.Secondary);
        Press? value = null;
        value = new Press { Shrink = 1, Dim = 0.5, Child = Ui.Row(5, shown, Ui.Icon("chevron.up.chevron.down", 14, Look.Secondary)), OnTap = Choose };
        return new RowPress { OnTap = Choose, MinHeight = 52, Child = Ui.Row(12, Ui.Text(label, lines: 2).Grow(), value).Pad(16, 8, 16, 8) }.Named(label);

        void Choose() => Menus.Show(value!, [.. all.Select(a => new MenuLine(a.Text, null, () =>
        {
            if (same.Equals(a.Value, picked)) return;
            picked = a.Value;
            shown.Text = a.Text;
            pick(a.Value);
        }, Checked: same.Equals(a.Value, picked)))]);
    }

    /// <summary>A few choices side by side (a segmented picker).</summary>
    public static Control Segments<T>(IReadOnlyList<(T Value, string Text)> all, T picked, Action<T> pick)
    {
        var row = new Grid();
        var marks = new List<(Border Back, TextBlock Text)>();
        void Show()
        {
            for (var i = 0; i < all.Count; i++)
            {
                var on = EqualityComparer<T>.Default.Equals(all[i].Value, picked);
                marks[i].Back.Background = !on ? Brushes.Transparent : Look.IsDark ? Look.Solid(Color.Parse("#636366")) : Brushes.White;
                marks[i].Text.FontWeight = on ? FontWeight.SemiBold : FontWeight.Medium;
            }
        }
        for (var i = 0; i < all.Count; i++)
        {
            var (value, text) = all[i];
            var word = Ui.Text(text, Style.Footnote).Center();
            var back = new Border { CornerRadius = new CornerRadius(15), Margin = new Thickness(2), Padding = new Thickness(6, 0), Child = word };
            marks.Add((back, word));
            var press = new Press
            {
                Shrink = 1, Dim = 0.7, Child = back,
                OnTap = () =>
                {
                    if (EqualityComparer<T>.Default.Equals(value, picked)) return;
                    picked = value;
                    Haptics.Selection();
                    Show();
                    pick(value);
                },
            }.Named(text);
            row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            Grid.SetColumn(press, i);
            row.Children.Add(press);
        }
        Show();
        return new Border { Background = Look.Fill, CornerRadius = new CornerRadius(17), Height = 34, Child = row };
    }

    /// <summary>A line to type in.</summary>
    public static Field Line(string placeholder, string? text, Action<string> changed, bool isName = false)
    {
        var field = new Field(placeholder) { Text = text, Background = Brushes.Transparent, Padding = new Thickness(16, 14) };
        if (!isName) TextInputOptions.SetAutoCapitalization(field, false);
        field.TextChanged += (_, _) => changed(field.Text ?? "");
        return field.Named(placeholder);
    }

    /// <summary>A number on the right of its label, taken as it is typed; empty is no number.</summary>
    public static Control Number(string label, string empty, double? value, Action<double?> changed)
    {
        var field = new Field(empty)
        {
            Text = value is { } v ? Lists.SmartText.Number(v) : "", Background = Brushes.Transparent, Padding = new Thickness(0, 14, 16, 14), TextAlignment = TextAlignment.Right, Width = 130,
        };
        TextInputOptions.SetContentType(field, TextInputContentType.Number);
        field.TextChanged += (_, _) => changed(Read(field.Text));
        return new Press { Shrink = 1, Dim = 1, OnTap = () => field.Focus(), Child = Ui.Row(12, Ui.Text(label, lines: 2).Grow(), field).Pad(16, 0, 0, 0) }.Named(label);
    }

    private static double? Read(string? text) =>
        double.TryParse((text ?? "").Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number)
            && double.IsFinite(number) && number >= 0 ? number : null;

    public const double SongHeight = 58;

    /// <summary>A song in a list that only shows it: cover, title, artist and its service, with something on the right.</summary>
    public static Control Song(Track track, Control? trailing = null, Control? leading = null, double gutter = 16) =>
        Ui.Row(12, leading, new ArtworkView(track.Artwork) { CornerRadius = 6, Width = 44, Height = 44 },
            Ui.Column(2, Ui.Text(track.DisplayTitle), Ui.Row(5, Parts.ServiceTag(track.Provider), Ui.Text(track.ArtistLine, Style.Subheadline, Look.Secondary))).At(HorizontalAlignment.Stretch).Grow(),
            trailing).PadX(gutter).Frame(height: SongHeight);

    /// <summary>The round check in front of something chosen from a list.</summary>
    public static Symbol Check(bool on) => Ui.Icon(on ? "checkmark.circle.fill" : "circle", 22, on ? Look.Accent : Look.Secondary);

    /// <summary>A song with a check in front; the whole row switches it.</summary>
    public static Control CheckedSong(Track track, bool on, Action<bool> set, string note = "", double gutter = 16)
    {
        var mark = Check(on);
        return new Press
        {
            Shrink = 1, Dim = 0.7, Height = SongHeight, Child = Song(track, note.Length == 0 ? null : Ui.Text(note, Style.Caption, Look.Secondary, lines: 2).Do(t => t.MaxWidth = 90), mark, gutter),
            OnTap = () =>
            {
                on = !on;
                Haptics.Selection();
                mark.Icon = on ? "checkmark.circle.fill" : "circle";
                mark.Foreground = on ? Look.Accent : Look.Secondary;
                set(on);
            },
        }.Named(track.DisplayTitle);
    }

    /// <summary>The words of a glass capsule at the bottom of a sheet.</summary>
    public static Control Pill(params Control?[] content) => new Glass
    {
        CornerRadius = 22, HasShadow = true, MinHeight = 44, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(20, 0), Child = Ui.Row(10, content).Pad(18, 11, 18, 11).Center(),
    };

    /// <summary>The large button across the bottom of a sheet, with a line under it.</summary>
    public static (Control View, Press Button, TextBlock Text, TextBlock Note) BigButton(string text, Action tapped, string note = "")
    {
        var word = Ui.Text(text, Style.Headline, Look.OnAccent).Center();
        var press = new Press { Shrink = 0.97, OnTap = tapped, Child = Ui.Rounded(word, Look.Accent, 25).Frame(height: 50) }.Named(text);
        var line = Ui.Text(note, Style.Footnote, Look.Secondary, lines: 2).Centered();
        return (new Border { Background = Look.Sheet, Margin = new Thickness(0, 0, 0, -60), Padding = new Thickness(20, 10, 20, 60), Child = Ui.Column(6, press, line) }, press, word, line);
    }
}

/// <summary>Several lines to type or paste into.</summary>
public sealed class TextArea : TextBox
{
    protected override Type StyleKeyOverride => typeof(TextBox);

    public TextArea(string placeholder)
    {
        PlaceholderText = placeholder;
        AcceptsReturn = true;
        TextWrapping = TextWrapping.Wrap;
        FontSize = 17;
        Foreground = Look.Label;
        CaretBrush = Look.Accent;
        SelectionBrush = Look.Solid(Look.Accent.Color.Fade(0.4));
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        Padding = new Thickness(16, 14);
        TextInputOptions.SetMultiline(this, true);
        Template = new Avalonia.Controls.Templates.FuncControlTemplate<TextBox>((box, scope) =>
        {
            var presenter = new TextPresenter
            {
                Name = "PART_TextPresenter", CaretBrush = Look.Accent, SelectionBrush = box.SelectionBrush, TextWrapping = TextWrapping.Wrap,
                [!!TextPresenter.TextProperty] = box[!!TextProperty],
                [!!TextPresenter.CaretIndexProperty] = box[!!CaretIndexProperty],
                [!TextPresenter.SelectionStartProperty] = box[!SelectionStartProperty],
                [!TextPresenter.SelectionEndProperty] = box[!SelectionEndProperty],
            };
            var hint = new TextBlock { Text = box.PlaceholderText, FontSize = 17, Foreground = Look.Secondary, IsHitTestVisible = false, TextWrapping = TextWrapping.Wrap, IsVisible = string.IsNullOrEmpty(box.Text) };
            box.TextChanged += (_, _) => hint.IsVisible = string.IsNullOrEmpty(box.Text);
            var scroll = new ScrollViewer { Name = "PART_ScrollViewer", HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = presenter };
            scope.Register(presenter.Name, presenter);
            scope.Register(scroll.Name, scroll);
            return new Border { Background = box.Background, Padding = box.Padding, Child = new Panel { Children = { hint, scroll } } };
        });
    }
}

public sealed partial class Ask
{
    /// <summary>A question with yes and Cancel; going away without an answer is a no.</summary>
    public static Task<bool> YesNoAsync(string title, string? message, string yes, bool destructive = false)
    {
        var answer = new TaskCompletionSource<bool>();
        var ask = new Ask(title, message, null, [(yes, destructive, () => answer.TrySetResult(true)), (L.T("Cancel"), false, null)]);
        // Closed comes a moment after the answer.
        ask.Closed += () => answer.TrySetResult(false);
        Shell.Current.Present(ask);
        return answer.Task;
    }
}
