using OpenMusic.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace OpenMusic.App.Controls;

public sealed partial class LyricsView : UserControl
{
    private ScrollViewer? _scroller;

    public PlayerViewModel ViewModel { get; } = App.Services.PlayerViewModel;

    /// <summary>Large type, for Now Playing.</summary>
    public bool Large
    {
        get => Lines.ItemTemplate == Resources["LargeLineTemplate"];
        set => Lines.ItemTemplate = (DataTemplate)Resources[value ? "LargeLineTemplate" : "LineTemplate"];
    }

    /// <summary>Full-screen type (F11): huge, centered lines.</summary>
    public void UseHugeType() => Lines.ItemTemplate = (DataTemplate)Resources["HugeLineTemplate"];

    /// <summary>Where the current line sits, as a fraction of the visible height.</summary>
    public double Anchor { get; set; } = 0.3;

    public LyricsView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ViewModel.LyricIndexChanged += OnLyricIndexChanged;
            ScrollTo(ViewModel.CurrentLyricIndex, animate: false);
        };
        Unloaded += (_, _) => ViewModel.LyricIndexChanged -= OnLyricIndexChanged;
        Lines.ContainerContentChanging += (_, args) =>
        {
            if (args.ItemContainer is not { } container || container.ContentTemplateRoot is not TextBlock line) return;
            ApplyLook(line);
            if (container.Tag is null)
            {
                container.Tag = true;
                container.PointerEntered += (_, _) => Hover(container, true);
                container.PointerExited += (_, _) => Hover(container, false);
                container.PointerCanceled += (_, _) => Hover(container, false);
            }
        };
        Loaded += (_, _) => LookChanged += Refresh;
        Unloaded += (_, _) => LookChanged -= Refresh;
        // Shown or resized (Now Playing opening, the pane switching tabs): put the current line back in place.
        Lines.SizeChanged += (_, _) => ScrollTo(ViewModel.CurrentLyricIndex, animate: false);
    }

    /// <summary>Settings › Appearance › Lyrics changed the size or alignment: every lyrics view lays out again.</summary>
    public static event Action? LookChanged;

    public static void NotifyLookChanged() => LookChanged?.Invoke();

    private void Refresh()
    {
        var template = Lines.ItemTemplate;
        Lines.ItemTemplate = null;
        Lines.ItemTemplate = template;
        DispatcherQueue.TryEnqueue(() => ScrollTo(ViewModel.CurrentLyricIndex, animate: false));
    }

    /// <summary>Hovering a line (a click jumps there): it lights up and leans in a little, eased.</summary>
    private static void Hover(Microsoft.UI.Xaml.Controls.Primitives.SelectorItem container, bool on)
    {
        if (container.ContentTemplateRoot is not TextBlock line) return;
        var row = container.Content as LyricRow;
        var center = App.Services.Settings.Values.LyricsAlign == "center";
        line.Opacity = on ? 1 : row is null ? 0.66 : LineOpacity(row.IsCurrent, row.IsPast);
        line.CenterPoint = new System.Numerics.Vector3((float)line.ActualWidth / 2, (float)line.ActualHeight / 2, 0);
        line.Scale = on && center ? new System.Numerics.Vector3(1.03f, 1.03f, 1) : System.Numerics.Vector3.One;
        line.Translation = on && !center ? new System.Numerics.Vector3(8, 0, 0) : System.Numerics.Vector3.Zero;
    }

    /// <summary>The template's own size, scaled by Settings › Lyrics Size, and the chosen alignment.</summary>
    private static void ApplyLook(TextBlock line)
    {
        line.OpacityTransition ??= new ScalarTransition { Duration = TimeSpan.FromMilliseconds(220) };
        line.TranslationTransition ??= new Vector3Transition { Duration = TimeSpan.FromMilliseconds(220) };
        line.ScaleTransition ??= new Vector3Transition { Duration = TimeSpan.FromMilliseconds(220) };
        var values = App.Services.Settings.Values;
        if (line.Tag is not double[] baseSize)
        {
            baseSize = [line.FontSize, line.LineHeight];
            line.Tag = baseSize;
        }
        var scale = values.LyricsSize switch { "small" => 0.82, "large" => 1.2, "huge" => 1.45, _ => 1.0 };
        line.FontSize = baseSize[0] * scale;
        if (baseSize[1] > 0) line.LineHeight = baseSize[1] * scale;
        var center = values.LyricsAlign == "center";
        line.TextAlignment = center ? TextAlignment.Center : TextAlignment.Left;
        line.HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Left;
    }

    public static double LineOpacity(bool isCurrent, bool isPast) => isCurrent ? 1.0 : isPast ? 0.56 : 0.66;

    public static Visibility StatusVisibility(bool hasLyrics, string status) =>
        status.Length > 0 && !hasLyrics ? Visibility.Visible : Visibility.Collapsed;

    private void Lines_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LyricRow row) ViewModel.SeekToLyric(row);
    }

    private void OnLyricIndexChanged(int index)
    {
        if (Visibility == Visibility.Visible) ScrollTo(index, animate: true);
    }

    /// <summary>Scrolls so line <paramref name="index"/> sits at <see cref="Anchor"/> of the view.</summary>
    public void ScrollTo(int index, bool animate)
    {
        if (index < 0 || index >= ViewModel.LyricLines.Count) return;
        _scroller ??= FindScroller(Lines);
        if (_scroller is null || _scroller.ViewportHeight <= 0) return;
        if (Lines.ContainerFromIndex(index) is not UIElement container)
        {
            Lines.ScrollIntoView(ViewModel.LyricLines[index], ScrollIntoViewAlignment.Leading);
            Lines.UpdateLayout();
            if (Lines.ContainerFromIndex(index) is not UIElement retry) return;
            container = retry;
        }
        var top = container.TransformToVisual((UIElement)_scroller.Content).TransformPoint(default).Y;
        var target = Math.Max(0, top - _scroller.ViewportHeight * Anchor);
        _scroller.ChangeView(null, target, null, !animate);
    }

    private static ScrollViewer? FindScroller(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            if (FindScroller(child) is { } found) return found;
        }
        return null;
    }
}
