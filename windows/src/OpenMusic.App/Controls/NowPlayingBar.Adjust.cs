using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace OpenMusic.App.Controls;

/// <summary>The bar's part of a song's own tempo, start and end: the handles on the scrubber, the tempo beside the
/// transport while it isn't 1x, and the tempo panel. Nothing of it shows otherwise.</summary>
public sealed partial class NowPlayingBar
{
    private TrimHandles? _trim;
    private TempoBadge? _tempo;
    private Flyout? _tempoPanel;

    private void InitAdjust()
    {
        _trim = new TrimHandles(Scrubber, _tint);
        // Over the transport's right end: nothing beside it moves when it comes and goes.
        _tempo = new TempoBadge(() => RemoteDevice is null)
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 30),
        };
        Grid.SetColumn(_tempo, 1);
        BarRoot.Children.Add(_tempo);
        // While another device's song shows, its tempo isn't this PC's.
        Center.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => _tempo.Update());
    }

    public void ShowTempo()
    {
        if (RemoteDevice is not null) return;
        _tempoPanel ??= TempoPanel.Build();
        _tempoPanel.ShowAt(PlayPauseButton, new FlyoutShowOptions { Placement = FlyoutPlacementMode.Top });
    }

    public void FocusTrim() => DispatcherQueue.TryEnqueue(() => _trim?.FocusStart());

#if DEBUG
    internal void ShowSongMenu() => MoreButton_Click(MoreButton, new RoutedEventArgs());
#endif
}
