using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.ViewModels;

namespace OpenMusic.App.Pages;

/// <summary>A page's grid of cards at any width: as many columns as fit at 156 px or more, widened to fill the row (about Home's
/// 172 px at most window sizes), 16 px apart.</summary>
internal sealed class CardFit
{
    private const double Gap = 16, MinimumArt = 156, TextHeight = 72, RowGap = 24;

    private readonly GridView _grid;
    private double _art = 172;

    private CardFit(GridView grid) => _grid = grid;

    public static void Attach(GridView grid)
    {
        var fit = new CardFit(grid);
        grid.SizeChanged += (_, e) => fit.Fit(e.NewSize.Width);
        grid.ContainerContentChanging += (_, args) =>
        {
            // The panel exists only once items arrive: fit it the first time it's there.
            if (grid.ItemsPanelRoot is ItemsWrapGrid { ItemWidth: double.NaN }) fit.Fit(grid.ActualWidth);
            fit.Size(args.ItemContainer as GridViewItem, args.Item);
            // A card used again for another item gets the template's own corners once more after this event.
            if (args is { Phase: 0, InRecycleQueue: false }) args.RegisterUpdateCallback((_, later) => fit.Size(later.ItemContainer as GridViewItem, later.Item));
        };
    }

    private void Fit(double width)
    {
        var usable = width - _grid.Padding.Left - _grid.Padding.Right;
        if (usable <= 0) return;
        // Each cell is a card plus the 16 px gap on its right (the panel lays out whole cells, the last gap too).
        var columns = Math.Max(2, Math.Floor(usable / (MinimumArt + Gap)));
        var cell = Math.Floor(usable / columns);
        _art = cell - Gap;
        if (_grid.ItemsPanelRoot is ItemsWrapGrid panel)
        {
            panel.ItemWidth = cell;
            panel.ItemHeight = _art + TextHeight + RowGap;
            foreach (var child in panel.Children) Size(child as GridViewItem, (child as GridViewItem)?.Content);
        }
    }

    private void Size(GridViewItem? item, object? content)
    {
        if (item?.ContentTemplateRoot is not StackPanel card || card.Children.FirstOrDefault() is not FrameworkElement art) return;
        card.Width = _art;
        art.Width = art.Height = _art;
        // An artist's picture stays a circle at the widened size (win-6: a fixed 86 px radius made it a rounded square).
        if (content is CardItem { IsArtist: true } && art is Grid round) round.CornerRadius = new CornerRadius(_art / 2);
    }
}
