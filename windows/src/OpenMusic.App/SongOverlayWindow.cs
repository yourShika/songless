using OpenMusic.App.Controls;
using OpenMusic.App.Interop;
using OpenMusic.App.Services;
using OpenMusic.Core.Support;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace OpenMusic.App;

/// <summary>
/// The song that just started, over whatever is in front for a few seconds: an ordinary window that stays on top, lets
/// every click through, never takes the focus and is listed nowhere. Nothing of another program is touched, so a game
/// that has the screen for itself (exclusive full screen) simply covers it.
/// </summary>
public sealed partial class SongOverlayWindow : Window
{
    private const int CardWidth = 340, CardHeight = 84, Edge = 24;

    private readonly ArtworkView _art = new() { Width = 60, Height = 60, CornerRadius = new CornerRadius(6) };
    private readonly TextBlock _title = new() { FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
    private readonly TextBlock _artist = new() { FontSize = 13, Opacity = 0.8, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
    private readonly TextBlock _more = new() { FontSize = 11, Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
    private readonly IntPtr _hwnd;
    private readonly DispatcherTimer _hide = new();
    private readonly DispatcherTimer _fade = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private double _opacity, _target;

    public SongOverlayWindow()
    {
        Title = OpenMusic.Core.ProductInfo.Name;
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1, Children = { _title, _artist, _more } };
        Grid.SetColumn(texts, 1);
        var card = new Grid
        {
            // Always dark: it lies over a game, not over Songless.
            RequestedTheme = ElementTheme.Dark,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x18, 0x18, 0x1B)),
            Padding = new Thickness(12), ColumnSpacing = 12, IsHitTestVisible = false,
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() },
            Children = { _art, texts },
        };
        AutomationProperties.SetAutomationId(card, "SongOverlay");
        Content = card;
        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = presenter.IsMaximizable = presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        // Also keeps it out of the taskbar and Alt+Tab (AppWindow.IsShownInSwitchers asks Explorer, which can refuse).
        Desktop.MakeUntouchable(_hwnd);
        _hide.Tick += (_, _) =>
        {
            _hide.Stop();
            FadeTo(0);
        };
        _fade.Tick += (_, _) =>
        {
            _opacity = _target > _opacity ? Math.Min(_target, _opacity + 0.1) : Math.Max(_target, _opacity - 0.07);
            Desktop.SetOpacity(_hwnd, _opacity);
            if (_opacity != _target) return;
            _fade.Stop();
            if (_target == 0) Desktop.Hide(_hwnd);
        };
        Closed += (_, _) =>
        {
            _hide.Stop();
            _fade.Stop();
        };
    }

    internal IntPtr Handle => _hwnd;

    /// <param name="area">The screen it goes on, and its scale.</param>
    internal ScreenRect Show(string title, string artist, string more, Uri? artwork, ScreenRect area, double scale, string position, TimeSpan time)
    {
        _title.Text = title;
        _artist.Text = artist;
        _artist.Visibility = artist.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _more.Text = more;
        _more.Visibility = more.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _art.Source = artwork;
        var place = SongOverlay.Place(area, (int)Math.Round(CardWidth * scale), (int)Math.Round(CardHeight * scale), position, (int)Math.Round(Edge * scale));
        // Twice: the first one takes it to the screen, whose scale may make Windows size it again.
        Desktop.PlaceOnTop(_hwnd, place);
        Desktop.PlaceOnTop(_hwnd, place);
        FadeTo(0.94);
        _hide.Interval = time;
        _hide.Stop();
        _hide.Start();
        return place;
    }

    private void FadeTo(double opacity)
    {
        _target = opacity;
        if (Motion.Enabled)
        {
            _fade.Start();
            return;
        }
        _fade.Stop();
        _opacity = opacity;
        Desktop.SetOpacity(_hwnd, opacity);
        if (opacity == 0) Desktop.Hide(_hwnd);
    }
}
