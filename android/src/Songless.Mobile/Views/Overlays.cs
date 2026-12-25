using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Songless.Mobile.Views;

/// <summary>One line of a menu. A null text is the gap between groups.</summary>
public sealed record MenuLine(string? Text, string? Symbol = null, Action? Act = null, bool Destructive = false, bool Checked = false, Func<Task<IReadOnlyList<MenuLine>>>? More = null, bool IsHeader = false,
    bool IsOff = false)
{
    public static MenuLine Gap { get; } = new((string?)null);
}

/// <summary>iOS 26's menu: a glass panel growing out of what was touched, the rest of the app a little darker behind it.
/// A line with more behind it opens that in the panel's place.</summary>
public sealed class GlassMenu : Panel, IOverlay
{
    private const double Width0 = 264;
    private readonly Control _from;
    private readonly Border _shade = new() { Background = Brushes.Black, Opacity = 0 };
    private readonly Glass _pane;
    private readonly Panel _content = new() { ClipToBounds = true };
    private readonly Motion _motion;
    private readonly bool _dark;
    private bool _closing;

    public event Action? Closed;

    public GlassMenu(Control from, IReadOnlyList<MenuLine> lines, Control? header = null, bool dark = false)
    {
        (_from, _dark) = (from, dark);
        var ink = dark || Look.IsDark;
        _pane = new Glass
        {
            CornerRadius = 30, Blur = 26, HasShadow = true, AlwaysDark = dark, Child = _content,
            Tint = ink ? Color.FromArgb(0xB8, 0x24, 0x24, 0x28) : Color.FromArgb(0xD0, 0xFA, 0xFA, 0xFC),
        };
        _motion = new Motion(this, Place);
        Children.Add(_shade);
        Children.Add(_pane);
        _shade.PointerPressed += (_, e) => { e.Handled = true; Dismiss(); };
        Fill(lines, header);
    }

    private void Fill(IReadOnlyList<MenuLine> lines, Control? header)
    {
        var column = new Stack();
        _page++;
        if (header is not null)
        {
            // (Back from a line's own lines: it is still in the page before.)
            (header.Parent as Panel)?.Children.Remove(header);
            column.Children.Add(header);
            column.Children.Add(new Border { Height = 0.5, Background = _dark ? Look.White(0.16) : Look.Separator, Margin = new Thickness(20, 6) });
        }
        IBrush label = _dark ? Brushes.White : Look.Label;
        foreach (var line in lines)
        {
            if (line.Text is null)
            {
                if (column.Children.Count > 0) column.Children.Add(new Border { Height = 0.5, Background = _dark ? Look.White(0.16) : Look.Separator, Margin = new Thickness(20, 6) });
                continue;
            }
            if (line.IsHeader) { column.Children.Add(Ui.Text(line.Text, Style.Footnote, _dark ? Look.White(0.6) : Look.Secondary, Avalonia.Media.FontWeight.SemiBold, lines: 4).Pad(20, 8, 20, 4)); continue; }
            var color = line.IsOff ? _dark ? Look.White(0.35) : Look.Tertiary : line.Destructive ? Look.Red : label;
            var row = Ui.Row(12, new Panel { Width = 24, Children = { Ui.Icon(line.Checked ? "checkmark" : line.Symbol ?? "", 20, color).Center() } },
                Ui.Text(line.Text, Style.Body, color, lines: 3).Grow(),
                line.More is null ? null : Ui.Icon("chevron.right", 14, _dark ? Look.White(0.5) : Look.Tertiary)).Pad(18, 0, 18, 0);
            row.MinHeight = 44;
            row.Children[1].Margin = new Thickness(0, 5);
            column.Children.Add(new RowPress
            {
                Child = row, IsEnabled = !line.IsOff, DisabledOpacity = 1, IsChecked = line.Checked ? true : null,
                OnTap = () =>
                {
                    if (line.More is { } more)
                    {
                        Haptics.Selection();
                        Follow(more(), [new MenuLine(line.Text, "chevron.left", () => Fill(lines, header)), MenuLine.Gap], null);
                        return;
                    }
                    if (line.Symbol == "chevron.left") { line.Act?.Invoke(); return; }
                    Dismiss();
                    line.Act?.Invoke();
                },
            });
        }
        column.Margin = new Thickness(0, 8);
        _content.Children.Clear();
        _content.Children.Add(new ScrollViewer { Content = column, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden });
        InvalidateMeasure();
    }

    /// <summary>Lines that take a moment to find are seen to be under way after this long.</summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(250);
    private int _page;

    /// <summary>Puts <paramref name="lines"/> below <paramref name="before"/> once they are found, unless the menu shows
    /// something else by then.</summary>
    internal async void Follow(Task<IReadOnlyList<MenuLine>> lines, IReadOnlyList<MenuLine> before, Control? header)
    {
        var page = ++_page;
        if (await Task.WhenAny(lines, Task.Delay(Patience)) != lines && page == _page && before.Count > 0)
        {
            Fill([.. before, new MenuLine(L.T("Loading"), IsHeader: true)], header);
            page = _page;
        }
        var found = await lines;
        if (page == _page && !_closing) Fill([.. before, .. found], header);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Haptics.Impact();
        _motion.Set(0);
        Dispatcher.UIThread.Post(() => _motion.Spring(1, 0.32, 0.82), DispatcherPriority.Loaded);
    }

    private void Place(double v)
    {
        _shade.Opacity = Math.Clamp(v, 0, 1) * (Look.IsDark ? 0.34 : 0.16);
        _pane.Opacity = Math.Clamp(v * 1.6, 0, 1);
        var s = 0.35 + 0.65 * v;
        _pane.RenderTransform = new ScaleTransform(s, s);
    }

    protected override Size MeasureOverride(Size available)
    {
        _shade.Measure(available);
        _pane.Measure(new Size(Width0, Math.Min(available.Height * 0.62, 560)));
        return available;
    }

    protected override Size ArrangeOverride(Size final)
    {
        _shade.Arrange(new Rect(final));
        var size = new Size(Width0, _pane.DesiredSize.Height);
        var at = _from.TranslatePoint(default, this) ?? new Point(final.Width / 2, final.Height / 2);
        var box = new Rect(at, _from.Bounds.Size);
        var safe = Shell.Current.Safe;
        // A whole row or card: the menu starts at its leading edge; a button: the menu lines up with its nearer side.
        var small = box.Width < 100;
        var x = small && box.Center.X > final.Width / 2 ? box.Right - size.Width : box.X + (small ? 0 : 14);
        x = Math.Clamp(x, 12, Math.Max(12, final.Width - size.Width - 12));
        var below = box.Bottom + 8;
        var y = below + size.Height < final.Height - safe.Bottom - 12 ? below
            : box.Y - 8 - size.Height > safe.Top + 4 ? box.Y - 8 - size.Height
            : Math.Max(safe.Top + 4, final.Height - safe.Bottom - 12 - size.Height);
        _pane.Arrange(new Rect(new Point(x, y), size));
        _pane.RenderTransformOrigin = new RelativePoint(Math.Clamp((box.Center.X - x) / size.Width, 0, 1), y >= box.Y ? 0 : 1, RelativeUnit.Relative);
        return final;
    }

    public void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        IsHitTestVisible = false;
        _motion.Ease(0, 0.16, () => Closed?.Invoke());
    }
}

/// <summary>A sheet from the bottom, up to the status bar, dragged down to close. A short one stands only as high as its
/// content.</summary>
public sealed class Sheet : Panel, IOverlay
{
    private readonly Border _shade = new() { Background = Brushes.Black, Opacity = 0 };
    private readonly Border _panel;
    private readonly Motion _motion;
    private readonly bool _short;
    private bool _closing, _closed, _dragging;
    private double _from;
    private readonly Speed _speed = new();

    public event Action? Closed;
    private readonly Control _content;

    public bool GoBack() => _content is IPages pages && pages.GoBack();

    public Sheet(Control content, bool asHighAsContent = false)
    {
        _content = content;
        _short = asHighAsContent || content is IShortSheet;
        _panel = new Border { Background = Look.Sheet, CornerRadius = new CornerRadius(34, 34, 0, 0), ClipToBounds = true };
        var grabber = new Border { Width = 36, Height = 5, CornerRadius = new CornerRadius(2.5), Background = content is IDarkSheet ? Look.White(0.3) : Look.Tertiary, Margin = new Thickness(0, 6, 0, 0) }.At(HorizontalAlignment.Center, VerticalAlignment.Top);
        // The strip that is dragged: the top of the sheet, over its title.
        var handle = new Border { Background = Brushes.Transparent, Height = 30, VerticalAlignment = VerticalAlignment.Top };
        _panel.Child = Ui.Layers(content, grabber, handle);
        _motion = new Motion(this, Place);
        Children.Add(_shade);
        Children.Add(_panel);
        _shade.PointerPressed += (_, e) => { e.Handled = true; if (MayGo()) Dismiss(); };
        handle.PointerPressed += (_, e) => { _dragging = true; _from = e.GetPosition(this).Y; _speed.Start(_from); e.Pointer.Capture(handle); e.Handled = true; };
        handle.PointerMoved += (_, e) =>
        {
            if (!_dragging) return;
            var y = e.GetPosition(this).Y;
            _speed.Add(y);
            _motion.Set(1 - Math.Max(0, y - _from) / Math.Max(1, _panel.Bounds.Height));
        };
        handle.PointerReleased += (_, _) => Let();
        handle.PointerCaptureLost += (_, _) => Let();
    }

    private void Let()
    {
        if (!_dragging) return;
        _dragging = false;
        if ((_speed.Value > 700 || _motion.Value < 0.6) && MayGo()) Dismiss();
        else _motion.Spring(1, 0.35, 0.86);
    }

    private bool MayGo()
    {
        if (_content is not IStays { Stays: true } stays) return true;
        stays.Held();
        return false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _motion.Set(0);
        Dispatcher.UIThread.Post(() => _motion.Spring(1, 0.42, 0.95), DispatcherPriority.Loaded);
        Shell.Current.KeyboardChanged += InvalidateMeasure;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Shell.Current.KeyboardChanged -= InvalidateMeasure;
        // The screen went while it slid away: no frame comes any more to finish that.
        if (_closing) Dispatcher.UIThread.Post(Finish);
    }

    private void Place(double v)
    {
        _shade.Opacity = Math.Clamp(v, 0, 1) * 0.4;
        _panel.RenderTransform = new TranslateTransform(0, (1 - Math.Min(v, 1)) * Math.Max(Bounds.Height, 1) * (_short ? 0.5 : 1));
        if (_short) _panel.Opacity = Math.Clamp(v * 3, 0, 1);
    }

    protected override Size MeasureOverride(Size available)
    {
        _shade.Measure(available);
        var room = available.Height - Shell.Current.Safe.Top - 8 - Shell.Current.KeyboardHeight;
        _panel.Measure(new Size(available.Width, _short ? room : double.PositiveInfinity));
        _height = _short ? Math.Min(room, _panel.DesiredSize.Height) : room;
        _panel.Measure(new Size(available.Width, _height));
        return available;
    }

    private double _height;

    protected override Size ArrangeOverride(Size final)
    {
        _shade.Arrange(new Rect(final));
        _panel.Arrange(new Rect(0, final.Height - _height - Shell.Current.KeyboardHeight, final.Width, _height));
        return final;
    }

    public void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        IsHitTestVisible = false;
        _motion.Ease(0, 0.22, Finish);
    }

    private void Finish()
    {
        if (_closed) return;
        _closed = true;
        Closed?.Invoke();
    }

    /// <summary>Closes the sheet a view is in.</summary>
    public static void CloseFrom(Control view)
    {
        for (StyledElement? at = view; at is not null; at = at.Parent)
            if (at is Sheet sheet) { sheet.Dismiss(); return; }
    }
}

/// <summary>A sheet that is dark whatever the theme.</summary>
public interface IDarkSheet;

/// <summary>A sheet no higher than what it shows.</summary>
public interface IShortSheet;

/// <summary>How fast a finger moves, from its last few places.</summary>
public sealed class Speed
{
    private readonly Queue<(long At, double Place)> _seen = [];

    public void Start(double place)
    {
        _seen.Clear();
        Add(place);
    }

    public void Add(double place)
    {
        _seen.Enqueue((Environment.TickCount64, place));
        while (_seen.Count > 1 && Environment.TickCount64 - _seen.Peek().At > 90) _seen.Dequeue();
    }

    /// <summary>Points a second.</summary>
    public double Value
    {
        get
        {
            if (_seen.Count < 2) return 0;
            var ((from, a), (to, b)) = (_seen.First(), _seen.Last());
            return Environment.TickCount64 - to > 120 || to <= from ? 0 : (b - a) * 1000 / (to - from);
        }
    }
}

/// <summary>A question with a few answers, in a card in the middle.</summary>
public sealed partial class Ask : Panel, IOverlay
{
    private readonly Border _shade = new() { Background = Brushes.Black, Opacity = 0 };
    private readonly Control _card;
    private readonly Motion _motion;
    private bool _closing;

    public event Action? Closed;

    private Ask(string title, string? message, Control? field, IReadOnlyList<(string Text, bool Destructive, Action? Act)> answers)
    {
        var column = Ui.Column(8, Ui.Text(title, Style.Headline, lines: 4), message is null ? null : Ui.Text(message, Style.Subheadline, Look.Secondary, lines: 12), field?.Pad(0, 6, 0, 0));
        var buttons = Ui.Column(8);
        foreach (var (text, destructive, act) in answers)
            buttons.Children.Add(new Press
            {
                Shrink = 0.97, OnTap = () => { Dismiss(); act?.Invoke(); },
                Child = Ui.Rounded(Ui.Text(text, Style.Body, destructive ? Look.Red : act is null ? Look.Label : Look.Accent, FontWeight.SemiBold).Center(), Look.Fill, 24).Frame(height: 48),
            });
        column.Children.Add(buttons.Pad(0, 12, 0, 0));
        column.Margin = new Thickness(22);
        _card = new Border
        {
            Background = Look.Sheet, CornerRadius = new CornerRadius(32), Child = Shade.Under(column, 32, (40, 10, Color.FromArgb(0x60, 0, 0, 0))), MaxWidth = 340, Margin = new Thickness(28, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _motion = new Motion(this, v =>
        {
            _shade.Opacity = v * 0.4;
            _card.Opacity = Math.Clamp(v * 1.4, 0, 1);
            _card.RenderTransform = new ScaleTransform(1.08 - 0.08 * v, 1.08 - 0.08 * v);
        });
        Children.Add(_shade);
        Children.Add(_card);
        _shade.PointerPressed += (_, e) => { e.Handled = true; Dismiss(); };
    }

    public static void Show(string title, string? message, params (string Text, bool Destructive, Action? Act)[] answers) =>
        Shell.Current.Present(new Ask(title, message, null, answers));

    /// <summary>Asks for a name.</summary>
    public static void ForText(string title, string placeholder, string start, string done, Action<string> then)
    {
        var field = new Field(placeholder) { Text = start };
        Shell.Current.Present(new Ask(title, null, field, [(done, false, () => { if (field.Text?.Trim() is { Length: > 0 } text) then(text); }), (L.T("Cancel"), false, null)]));
        Dispatcher.UIThread.Post(() => field.Focus(), DispatcherPriority.Background);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _motion.Set(0);
        Dispatcher.UIThread.Post(() => _motion.Spring(1, 0.3, 0.9), DispatcherPriority.Loaded);
    }

    protected override Size ArrangeOverride(Size final)
    {
        _shade.Arrange(new Rect(final));
        _card.Arrange(new Rect(0, 0, final.Width, final.Height - Shell.Current.KeyboardHeight));
        return final;
    }

    public void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        IsHitTestVisible = false;
        _motion.Ease(0, 0.16, () => Closed?.Invoke());
    }
}

/// <summary>A round text field, as in iOS search bars.</summary>
public class Field : TextBox
{
    protected override Type StyleKeyOverride => typeof(TextBox);

    public Field(string placeholder)
    {
        PlaceholderText = placeholder;
        FontSize = 17;
        LetterSpacing = Ui.Tracking(17);
        Foreground = Look.Label;
        PlaceholderForeground = Look.Secondary;
        CaretBrush = Look.Accent;
        SelectionBrush = Look.Solid(Look.Accent.Color.Fade(0.4));
        Background = Look.Fill;
        BorderThickness = new Thickness(0);
        Padding = new Thickness(14, 11);
        VerticalContentAlignment = VerticalAlignment.Center;
        Template = new Avalonia.Controls.Templates.FuncControlTemplate<TextBox>((box, scope) =>
        {
            var presenter = new TextPresenter
            {
                Name = "PART_TextPresenter", CaretBrush = Look.Accent, SelectionBrush = box.SelectionBrush, VerticalAlignment = VerticalAlignment.Center,
                [!!TextPresenter.TextProperty] = box[!!TextProperty],
                [!!TextPresenter.CaretIndexProperty] = box[!!CaretIndexProperty],
                [!TextPresenter.SelectionStartProperty] = box[!SelectionStartProperty],
                [!TextPresenter.SelectionEndProperty] = box[!SelectionEndProperty],
                [!TextPresenter.PasswordCharProperty] = box[!PasswordCharProperty],
                [!TextPresenter.TextAlignmentProperty] = box[!TextAlignmentProperty],
            };
            var hint = new TextBlock { Text = box.PlaceholderText, Foreground = Look.Secondary, TextAlignment = box.TextAlignment, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, IsVisible = string.IsNullOrEmpty(box.Text) };
            box.TextChanged += (_, _) => hint.IsVisible = string.IsNullOrEmpty(box.Text);
            var scroll = new ScrollViewer { Name = "PART_ScrollViewer", HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = presenter };
            scope.Register(presenter.Name, presenter);
            scope.Register(scroll.Name, scroll);
            return new Border { Background = box.Background, CornerRadius = new CornerRadius(22), Padding = box.Padding, Child = new Panel { Children = { hint, scroll } } };
        });
    }
}

/// <summary>Short notes, gone after a few seconds; some can be taken back. They come up 8 above the mini player (or the
/// tabs, or the keyboard), clear of titles, Back and search fields; over the open player or a sheet they come from the top.
/// The action goes under the words when both don't fit in one line.</summary>
public sealed class ToastHost : Panel
{
    private readonly DispatcherTimer _gone;
    private Control? _shown;
    private readonly Motion _motion;
    private bool _below;

    public ToastHost()
    {
        // Without a background only the card takes taps; the rest of the screen goes on working below it.
        _motion = new Motion(this, v =>
        {
            if (_shown is null) return;
            _shown.RenderTransform = new TranslateTransform(0, (1 - v) * (_below ? 40 : -90));
            _shown.Opacity = Math.Clamp(v * 1.5, 0, 1);
        });
        _gone = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.4) };
        _gone.Tick += (_, _) => Hide();
    }

    public void Show(Toast toast)
    {
        Children.Clear();
        var shell = Shell.Current;
        _below = shell.IsQuiet;
        var text = Ui.Text(toast.Text, Style.Subheadline, weight: FontWeight.Medium, lines: 4);
        Control? action = toast.Undo is null ? null : new Press
        {
            MinHeight = 48, Shrink = 1, OnTap = () => { Hide(); toast.Undo(); },
            Child = Ui.Text(toast.Action ?? L.T("Undo"), Style.Subheadline, Look.Accent, FontWeight.SemiBold).Do(t => t.VerticalAlignment = VerticalAlignment.Center),
        }.Named(toast.Action ?? L.T("Undo"));
        // Room for the words: the card's width less its edges and the symbol.
        var room = Math.Max(120, Math.Min(440, shell.Bounds.Width - 40) - 36 - 19 - 9);
        text.Measure(Size.Infinity);
        action?.Measure(Size.Infinity);
        var side = action is not null && text.DesiredSize.Width + 12 + action.DesiredSize.Width <= room;
        Control words = action is null ? text : side ? Ui.Row(12, text.Grow(), action) : Ui.Column(0, text, action.Do(a => { a.HorizontalAlignment = HorizontalAlignment.Left; a.Margin = new Thickness(0, 2, 0, -12); }));
        var row = Ui.Row(9, Ui.Icon(toast.Symbol, 19, Look.Accent).Do(i => i.VerticalAlignment = VerticalAlignment.Top).Do(i => i.Margin = new Thickness(0, 1, 0, 0)), words.Grow());
        row.Margin = new Thickness(18, action is null || !side ? 12 : 0, 18, action is null ? 12 : side ? 0 : 6);
        if (side) row.MinHeight = 48;
        _shown = new Press { Child = new Glass { CornerRadius = 24, HasShadow = true, Blur = 24, Child = row }, OnTap = Hide, Shrink = 1, Dim = 1, MaxWidth = 440 };
        _shown.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (_below)
        {
            _shown.VerticalAlignment = VerticalAlignment.Bottom;
            _shown.Margin = new Thickness(20, 0, 20, shell.KeyboardHeight > 0 ? shell.KeyboardHeight + 8 : shell.ToastRoom);
        }
        else
        {
            _shown.VerticalAlignment = VerticalAlignment.Top;
            _shown.Margin = new Thickness(20, shell.Safe.Top + 8, 20, 0);
        }
        Children.Add(_shown);
        _gone.Stop();
        // Time to read it, and to reach its button; as on the iPhone.
        var seconds = Math.Max(toast.Undo is null && toast.Text.Length < 60 ? 2.4 : 4.5, Math.Min(8, toast.Text.Length / 15.0));
        _gone.Interval = TimeSpan.FromSeconds(Platform.Current.NoticeSeconds(seconds, toast.Undo is not null));
        Platform.Current.Say(toast.Text);
        _gone.Start();
        _motion.Set(0);
        _motion.Spring(1, 0.4, 0.78);
    }

    private void Hide()
    {
        _gone.Stop();
        _motion.Ease(0, 0.2, Children.Clear);
    }
}
