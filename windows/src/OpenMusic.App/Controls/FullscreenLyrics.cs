using System.ComponentModel;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace OpenMusic.App.Controls;

/// <summary>
/// Full-screen lyrics (F11, or the button in Now Playing): the synced lyrics in huge type over the song's colors and,
/// when it has one, its Canvas clip, with the song's title in a corner. Esc or F11 leaves. The shell puts it over
/// everything and switches the window to full screen while it shows.
/// </summary>
internal sealed partial class FullscreenLyrics : Grid
{
    private readonly PaletteBackdrop _backdrop = new() { Dim = 0.35 };
    private readonly LyricsView _lyrics = new() { Anchor = 0.42 };
    private readonly TextBlock _title = new() { FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _artist = new() { FontSize = 15, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF)), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly CanvasLayer _canvas;
    private readonly PlayerViewModel _player = App.Services.PlayerViewModel;

    public event Action? CloseRequested;

    public FullscreenLyrics()
    {
        RequestedTheme = ElementTheme.Dark;
        Background = new SolidColorBrush(Microsoft.UI.Colors.Black);
        Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(this, "FullscreenLyrics");
        Children.Add(_backdrop);

        // The Canvas, under a scrim dark enough for white lyrics.
        var canvasHost = new Grid { Opacity = 0, IsHitTestVisible = false };
        var scrim = new Border { Opacity = 0, IsHitTestVisible = false, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0, 0, 0)) };
        var markText = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)) };
        var mark = new Border { Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x33, 0, 0, 0)), Visibility = Visibility.Collapsed, Child = markText };
        Children.Add(canvasHost);
        Children.Add(scrim);
        _canvas = new CanvasLayer(canvasHost, scrim, mark, markText);

        _lyrics.UseHugeType();
        _lyrics.Margin = new Thickness(96, 72, 96, 40);
        _lyrics.MaxWidth = 1400;
        Children.Add(_lyrics);

        var info = new StackPanel { Margin = new Thickness(40, 28, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, MaxWidth = 640, Spacing = 2 };
        info.Children.Add(_title);
        info.Children.Add(_artist);
        Children.Add(info);

        var close = new Button
        {
            Content = new FontIcon { Glyph = "", FontSize = 16 },
            Style = Ui.Style("BarIconButtonStyle"),
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 20, 24, 0),
        };
        var leave = Strings.T("Exit Full Screen");
        AutomationProperties.SetName(close, leave);
        AutomationProperties.SetAutomationId(close, "FullscreenLyricsClose");
        ToolTipService.SetToolTip(close, leave + " (Esc)");
        close.Click += (_, _) => CloseRequested?.Invoke();
        var corner = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        mark.VerticalAlignment = VerticalAlignment.Center;
        mark.Margin = new Thickness(0, 20, 0, 0);
        corner.Children.Add(mark);
        corner.Children.Add(close);
        Children.Add(corner);

        _player.PaletteChanged += p => _backdrop.Show(p, animate: true);
        _player.PropertyChanged += Player_PropertyChanged;
        UpdateTitle();
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    public void Open()
    {
        _backdrop.Show(_player.Palette, animate: false);
        UpdateTitle();
        Visibility = Visibility.Visible;
        _canvas.SetVisible(true);
        DispatcherQueue.TryEnqueue(() => _lyrics.ScrollTo(_player.CurrentLyricIndex, animate: false));
    }

    public void Close()
    {
        Visibility = Visibility.Collapsed;
        _canvas.SetVisible(false);
    }

    private void Player_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerViewModel.Title) or nameof(PlayerViewModel.Artist)) UpdateTitle();
    }

    private void UpdateTitle()
    {
        _title.Text = _player.Title;
        _artist.Text = _player.Artist;
    }
}
