using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Songless.Mobile.App;

/// <summary>One page of a tab: its backdrop, what scrolls, and iOS 26's top bar: no bar at all, only glass buttons, the
/// content fading into a blur behind them, and the small title once the large one has scrolled away.</summary>
public abstract class Page : Panel
{
    private readonly Panel _backdrop = new() { IsHitTestVisible = false };
    private readonly EdgeBlur _edge = new() { VerticalAlignment = VerticalAlignment.Top };
    private readonly Panel _bar = new() { VerticalAlignment = VerticalAlignment.Top };
    private TextBlock? _small;
    private bool _built;
    private double _last;

    public NavStack? Stack { get; set; }
    public bool IsRoot { get; set; }
    public event Action<double, double>? Scrolled;

    protected static AppModel Model => AppModel.Current;
    protected ScrollViewer Scroll { get; } = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        IsScrollInertiaEnabled = true,
    };
    /// <summary>The page's content, top to bottom.</summary>
    protected Stack Body { get; } = new();

    protected Page()
    {
        Background = Look.Background;
        Scroll.Content = Body;
        Children.Add(_backdrop);
        Children.Add(Scroll);
        Children.Add(_edge);
        Children.Add(_bar);
        Scroll.ScrollChanged += (_, _) =>
        {
            var y = Scroll.Offset.Y;
            Place(y);
            if (Math.Abs(y - _last) > 0.5) Scrolled?.Invoke(y, y - _last);
            _last = y;
        };
    }

    /// <summary>The title in the bar.</summary>
    protected virtual string Title => "";
    /// <summary>How far the page has scrolled when the small title comes in.</summary>
    protected virtual double TitleAfter => 44;
    /// <summary>Roots show it large above their content.</summary>
    protected virtual bool HasLargeTitle => false;
    /// <summary>The glass buttons at the right end.</summary>
    protected virtual IEnumerable<Control> Actions() => [];
    protected virtual Control? MakeBackdrop() => null;
    /// <summary>Space above the content: 44 for the bar's buttons; 0 lets a picture reach the top.</summary>
    protected virtual double TopRoom => 52;
    protected abstract void Build();

    protected void SetBackdrop(Control? backdrop)
    {
        _backdrop.Children.Clear();
        if (backdrop is not null) _backdrop.Children.Add(backdrop);
    }

    protected Panel BackdropHost => _backdrop;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Shell.Current.SafeAreaChanged += Room;
        if (!_built)
        {
            _built = true;
            SetBackdrop(MakeBackdrop());
            BuildBar();
            BuildAll();
        }
        Model.Player.PropertyChanged += OnPlayer;
        Room();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Shell.Current.SafeAreaChanged -= Room;
        Model.Player.PropertyChanged -= OnPlayer;
    }

    private void OnPlayer(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OpenMusic.Core.PlayerController.Current)) Room();
    }

    private void BuildAll()
    {
        Body.Children.Clear();
        if (HasLargeTitle)
            Body.Children.Add(Ui.Text(Title, Style.LargeTitle, weight: FontWeight.Bold).Pad(Ui.Gutter, 0, 160, 8).Do(t => { t.Height = 44; t.LineHeight = 44; }));
        Build();
    }

    private void BuildBar()
    {
        _bar.Children.Clear();
        _small = Ui.Text(Title, Style.Headline).Center();
        _small.MaxWidth = 230;
        _small.Opacity = 0;
        _bar.Children.Add(_small);
        if (!IsRoot)
            _bar.Children.Add(Glassy.On(_edge, Glassy.Circle("chevron.left", () => Stack?.Pop(), L.T("Back"))).At(HorizontalAlignment.Left).Pad(16, 0, 0, 0));
        var actions = Actions().ToList();
        if (actions.Count > 0) _bar.Children.Add(Glassy.On(_edge, Glassy.Group(actions)).At(HorizontalAlignment.Right).Pad(0, 0, 16, 0));
    }

    /// <summary>The title became known after the page opened.</summary>
    protected void TitleChanged()
    {
        if (_small is not null) _small.Text = Title;
    }

    protected void ActionsChanged() => BuildBar();

    private void Room()
    {
        var safe = Shell.Current.PageSafe;
        _bar.Height = 44;
        _bar.Margin = new Thickness(0, safe.Top + 4, 0, 0);
        _edge.Height = safe.Top + 44 + 26;
        Body.Margin = new Thickness(0, (TopRoom > 0 ? safe.Top : 0) + (HasLargeTitle ? 4 : TopRoom), 0, Shell.Current.BottomRoom + 12);
        Place(Scroll.Offset.Y);
    }

    protected virtual void Place(double y)
    {
        _edge.Strength = Math.Clamp(y / 30, 0, 1);
        if (_small is not null) _small.Opacity = Math.Clamp((y - TitleAfter) / 20, 0, 1);
    }

    /// <summary>For screenshots.</summary>
    public void ScrollBy(double y) => Scroll.Offset = new Vector(0, Math.Max(0, Scroll.Offset.Y + y));

    public void ToTop()
    {
        var motion = new Motion(this, v => Scroll.Offset = new Vector(0, v));
        motion.Set(Scroll.Offset.Y);
        motion.Ease(0, 0.35);
    }

    /// <summary>Writes the page anew (another language, another account).</summary>
    public virtual void Reload()
    {
        if (!_built) return;
        BuildBar();
        BuildAll();
    }
}

/// <summary>Glass buttons of the bars.</summary>
public static class Glassy
{
    public static Control Circle(string icon, Action tapped, string name, double size = 44, double iconSize = 20) => new Press
    {
        OnTap = tapped, Shrink = 0.92, Dim = 1,
        Child = new Glass { CornerRadius = size / 2, HasShadow = true, Width = size, Height = size, Child = Ui.Icon(icon, iconSize).Center() },
    }.Named(name);

    /// <summary>A button lying on a bar's edge, whose blur it shares.</summary>
    public static Control On(EdgeBlur edge, Control button)
    {
        if ((button as Glass ?? (button as Press)?.Child as Glass) is { } glass) glass.From = edge;
        return button;
    }

    /// <summary>Buttons sharing one capsule.</summary>
    public static Control Group(IReadOnlyList<Control> buttons) =>
        new Glass { CornerRadius = 22, HasShadow = true, Height = 44, Child = Ui.Row(0, [.. buttons]) };

    public static Press Item(string icon, Action<Control> tapped, string name, double size = 20)
    {
        Press? press = null;
        press = new Press { Shrink = 0.86, Width = 46, Height = 44, Child = Ui.Icon(icon, size).Center(), OnTap = () => tapped(press!) };
        return press.Named(name);
    }
}

public static class Live
{
    /// <summary>Runs <paramref name="changed"/> while the view is on screen: at once, and for each change of the player
    /// it names (none: all).</summary>
    public static T OnPlayer<T>(this T view, Action changed, params string[] what) where T : Control
    {
        void Handle(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (what.Length == 0 || e.PropertyName is null || what.Contains(e.PropertyName)) changed();
        }
        return view.While(() => { AppModel.Current.Player.PropertyChanged += Handle; changed(); }, () => AppModel.Current.Player.PropertyChanged -= Handle);
    }

    public static T While<T>(this T view, Action start, Action stop) where T : Control
    {
        view.AttachedToVisualTree += (_, _) => start();
        view.DetachedFromVisualTree += (_, _) => stop();
        return view;
    }
}
