using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Songless.Mobile.Views;

/// <summary>iOS's segmented control: a few choices side by side, the thumb sliding to the one taken.</summary>
public sealed class Segments : Panel
{
    private readonly Border _thumb = new() { CornerRadius = new CornerRadius(16), Background = Look.IsDark ? Look.Solid(Color.Parse("#636366")) : Brushes.White, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, Margin = new Thickness(2) };
    private readonly Motion _slide;
    private readonly int _count;
    private int _at;

    public Segments(IReadOnlyList<string> names, int at, Action<int> changed, bool dark = false)
    {
        (_count, _at) = (names.Count, at);
        if (dark) _thumb.Background = Look.Solid(Color.Parse("#636366"));
        Height = 36;
        _slide = new Motion(this, v => _thumb.RenderTransform = new TranslateTransform(v * Bounds.Width / _count, 0));
        _slide.Set(at);
        var row = new Avalonia.Controls.Primitives.UniformGrid { Rows = 1 };
        for (var i = 0; i < names.Count; i++)
        {
            var mine = i;
            row.Children.Add(new Press
            {
                Shrink = 1, IsChecked = i == at, OnTap = () =>
                {
                    if (_at == mine) return;
                    Haptics.Selection();
                    _slide.Spring(_at = mine, 0.3, 0.9);
                    for (var n = 0; n < row.Children.Count; n++) ((Press)row.Children[n]).IsChecked = n == mine;
                    changed(mine);
                },
                Child = new Fit { Child = Ui.Text(names[i], Style.Subheadline, dark ? Brushes.White : null, FontWeight.SemiBold) }.Center().PadX(10),
            }.Named(names[i]));
        }
        Children.Add(new Border { CornerRadius = new CornerRadius(18), Background = dark ? Look.White(0.12) : Look.Fill });
        Children.Add(_thumb);
        Children.Add(row);
    }

    protected override Size ArrangeOverride(Size final)
    {
        _thumb.Width = Math.Max(0, final.Width / _count - 4);
        var size = base.ArrangeOverride(final);
        _thumb.RenderTransform = new TranslateTransform(_slide.Value * final.Width / _count, 0);
        return size;
    }
}
