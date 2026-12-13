using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace Songless.Mobile.PlayerViews;

/// <summary>Auto Mode on screen (AutoModeView.swift): the cover, the song in large letters and few, very large buttons. No
/// lyrics, no queue, no progress bar to aim for. Upright and sideways.</summary>
public sealed class AutoModeView : Panel, IOverlay
{
    private readonly AppModel _model;
    private readonly PlayerController _player;
    private readonly MeshBackdrop _mesh = new();
    private readonly Panel _stage = new();
    private readonly Motion _appear;
    private Size _built;
    private bool _closing;

    public event Action? Closed;

    public AutoModeView(AppModel model)
    {
        (_model, _player) = (model, model.Player);
        Background = Brushes.Black;
        _appear = new Motion(this, v => { Opacity = Math.Clamp(v, 0, 1); RenderTransform = v >= 1 ? null : new TranslateTransform(0, (1 - v) * 60); });
        if (!model.Settings.AutoModePlainBackground)
        {
            Children.Add(_mesh);
            Children.Add(new Border { Background = Look.Solid(Colors.Black.Fade(0.45)), IsHitTestVisible = false });
            this.OnPlayer(() => _mesh.Show(_player.Current?.Artwork), nameof(PlayerController.Current));
        }
        Children.Add(_stage);
        // Nothing behind is touched.
        PointerPressed += (_, e) => e.Handled = true;
        void Fit() => Build(force: true);
        this.While(() => Shell.Current.SafeAreaChanged += Fit, () => Shell.Current.SafeAreaChanged -= Fit);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Platform.Current.SetBars(darkPage: true);
        Platform.Current.AllowLandscape(true);
        _appear.Set(0);
        Dispatcher.UIThread.Post(() => _appear.Spring(1, 0.4, 1), DispatcherPriority.Loaded);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        var playing = Shell.Current.NowPlaying;
        Platform.Current.SetBars(playing.IsShown || Look.IsDark);
        Platform.Current.AllowLandscape(playing is { IsShown: true, IsRemote: false });
    }

    public void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        _appear.Ease(0, 0.2, () => Closed?.Invoke());
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Dispatcher.UIThread.Post(() => Build(force: false));
    }

    // MARK: Building

    private bool HasRow => _model.Settings.AutoModeLike || _model.Settings.AutoModeButton != AutoModeButton.None;

    private void Build(bool force)
    {
        if (Bounds.Width < 1 || (!force && _built == Bounds.Size)) return;
        _built = Bounds.Size;
        var safe = Shell.Current.Safe;
        var room = new Thickness(Math.Max(20, safe.Left), safe.Top + 8, Math.Max(20, safe.Right), Math.Max(safe.Bottom, 8) + 8);
        var size = new Size(Math.Max(1, _built.Width - room.Left - room.Right), Math.Max(1, _built.Height - room.Top - room.Bottom));
        var sideways = _built.Width > _built.Height && _built.Height < 560;
        _stage.Children.Clear();
        _stage.Children.Add((sideways ? Sideways(size) : Upright(size)).Do(c => c.Margin = room));
    }

    private Control Upright(Size size)
    {
        // The cover takes what the words and buttons leave.
        var side = Math.Max(120, Math.Min(size.Width, size.Height - (HasRow ? 400 : 300)));
        var top = Ui.Layers(Cover(side).Center(), CloseButton().At(HorizontalAlignment.Right, VerticalAlignment.Top).Pad(0, 8, 8, 0));
        return Ui.Column(18, top, new Songs(_player, centered: true).Grow(), Transport(), HasRow ? Row() : null);
    }

    private Control Sideways(Size size)
    {
        var side = Math.Max(100, Math.Min(size.Height, size.Width * 0.4));
        return Ui.Row(24, Cover(side).Center(), Ui.Column(12, Ui.Row(12, new Songs(_player, centered: false).Grow(), CloseButton().At(HorizontalAlignment.Right, VerticalAlignment.Top)).Grow(), Transport(), HasRow ? Row() : null).Grow());
    }

    private Press CloseButton() => new Press
    {
        Shrink = 0.92, Width = 60, Height = 60, OnTap = Dismiss, Child = Ui.Rounded(Ui.Icon("xmark", 26, Brushes.White).Center(), Look.Solid(Colors.Black.Fade(0.45)), 30),
    }.Named(L.T("Close Auto Mode"));

    private Control Cover(double side)
    {
        var art = new ArtworkView(null) { CornerRadius = 18, Width = side, Height = side };
        art.OnPlayer(() => art.Artwork = _player.Current?.Artwork, nameof(PlayerController.Current));
        return Shade.Under(art, 18, (20, 10, Colors.Black.Fade(0.4)));
    }

    private Control Transport()
    {
        Press Skip(string icon, string name, Action tapped) => new Press
        {
            Shrink = 0.9, Height = 116, OnTap = () => { Haptics.Impact(); tapped(); }, Child = new Panel { Background = Brushes.Transparent, Children = { Ui.Icon(icon, 54, Brushes.White).Center() } },
        }.Named(name);
        var symbol = Ui.Icon("play.fill", 56, Brushes.Black);
        var ring = new LoadingRing { Width = 128, Height = 128, IsVisible = false };
        var play = new Press
        {
            Shrink = 0.94, Dim = 1, Width = 128, Height = 128,
            Child = Ui.Layers(new Border { Width = 116, Height = 116, CornerRadius = new CornerRadius(58), Background = Brushes.White, Child = symbol.Center() }.Center(), ring),
            OnTap = () =>
            {
                Haptics.Impact();
                // Nothing in the queue yet: the liked songs or the downloads.
                if (_player.Current is null) Anything();
                else _player.TogglePlayPause();
            },
        };
        play.OnPlayer(() =>
        {
            symbol.Icon = _player.IsPlaying ? "pause.fill" : "play.fill";
            ring.IsVisible = _player.State is PlaybackState.Loading or PlaybackState.Buffering && _player.IsPlaying;
            play.Named(L.T(_player.IsPlaying ? "Pause" : "Play"));
        }, nameof(PlayerController.State), nameof(PlayerController.IsPlaying));
        return Ui.Row(0, Skip("backward.fill", L.T("Previous"), _player.Previous).Grow(), play, Skip("forward.fill", L.T("Next"), () => _player.Next()).Grow());
    }

    private async void Anything()
    {
        try { if (await _model.PlayAnythingAsync() is { } said) _model.Show(said.Text, said.Symbol); }
        catch (Exception e) { _model.Report(e); }
    }

    private Control Row()
    {
        var settings = _model.Settings;
        var (text, icon) = settings.AutoModeButton switch
        {
            AutoModeButton.Liked => ("Shuffle Liked Songs", "heart.circle.fill"), AutoModeButton.Radio => ("Start Radio", "dot.radiowaves.left.and.right"), AutoModeButton.None => ("", ""),
            _ => ("Shuffle Downloads", "arrow.down.circle.fill"),
        };
        var like = settings.AutoModeLike ? Heart() : null;
        if (text.Length == 0) return like is null ? new Panel() : Ui.Row(0, like.Grow());
        var words = Ui.Text(L.T(text), Style.Title3, Brushes.White, FontWeight.Bold, lines: 2);
        words.TextAlignment = TextAlignment.Center;
        var wide = new Press
        {
            Shrink = 0.95, Height = 84, DisabledOpacity = 0.4, OnTap = () => { Haptics.Impact(); _model.RunAutoButton(settings.AutoModeButton); },
            Child = Ui.Rounded(Ui.Row(10, Ui.Icon(icon, 28, Brushes.White), words).Center(), Look.White(0.16), 24, new Thickness(14, 0)),
        }.Named(L.T(text));
        if (settings.AutoModeButton == AutoModeButton.Radio) wide.OnPlayer(() => wide.IsEnabled = _player.Current is not null, nameof(PlayerController.Current));
        return Ui.Row(14, like?.Frame(width: 96), wide.Grow());
    }

    private Press Heart()
    {
        var icon = Ui.Icon("heart", 42, Brushes.White);
        var press = new Press
        {
            Shrink = 0.9, Height = 84, DisabledOpacity = 0.4, Child = Ui.Rounded(icon.Center(), Look.White(0.16), 24),
            OnTap = () => { if (_player.Current is { } t) { Haptics.Success(); _model.ToggleLike(t); } },
        };
        void Now()
        {
            press.IsEnabled = _player.Current is not null;
            var liked = _player.Current is { } t && _model.IsLiked(t);
            icon.Icon = liked ? "heart.fill" : "heart";
            icon.Foreground = liked ? Look.Solid(Color.Parse("#FF375F")) : Brushes.White;
            press.Named(L.T(liked ? "Unlike" : "Like"));
        }
        void Liked(string _) => Now();
        press.OnPlayer(() => { Now(); if (_player.Current is { } t) _ = _model.CheckLikedAsync(t); }, nameof(PlayerController.Current));
        press.While(() => _model.LikeChanged += Liked, () => _model.LikeChanged -= Liked);
        return press;
    }

    /// <summary>Title and artist in the middle of what is free, as large as two lines and one allow.</summary>
    private sealed class Songs : Panel
    {
        private readonly TextBlock _title, _artist;
        private readonly Stack _column;

        public Songs(PlayerController player, bool centered)
        {
            _title = Ui.Text("", Style.LargeTitle, Brushes.White, FontWeight.Bold, lines: 2);
            _artist = Ui.Text("", Style.Title2, Look.White(0.8), FontWeight.SemiBold);
            _title.TextAlignment = _artist.TextAlignment = centered ? TextAlignment.Center : TextAlignment.Left;
            _title.LineHeight = _artist.LineHeight = double.NaN;
            Children.Add(_column = Ui.Column(4, _title, _artist).At(HorizontalAlignment.Stretch, centered ? VerticalAlignment.Center : VerticalAlignment.Top));
            this.OnPlayer(() =>
            {
                _title.Text = player.Current?.DisplayTitle ?? L.T("Nothing is playing");
                _artist.Text = player.IsWaitingForConnection ? L.T("Waiting for connection") : player.Current?.ArtistLine ?? "";
                InvalidateMeasure();
            }, nameof(PlayerController.Current), nameof(PlayerController.IsWaitingForConnection));
        }

        protected override Size MeasureOverride(Size available)
        {
            if (available.Width is > 0 and < double.PositiveInfinity)
            {
                _title.FontSize = Fitting(_title, 34, 20, 2, available.Width);
                _artist.FontSize = Fitting(_artist, 24, 17, 1, available.Width);
            }
            _column.Measure(available);
            return _column.DesiredSize;
        }

        private static double Fitting(TextBlock text, double most, double least, int lines, double wide)
        {
            for (var size = most; size > least; size -= 2)
            {
                var words = new FormattedText(text.Text ?? "", L.Culture, FlowDirection.LeftToRight, new Typeface(text.FontFamily, weight: text.FontWeight), size, null) { MaxTextWidth = wide };
                if (words.Height <= size * 1.5 * lines && words.Width <= wide) return size;
            }
            return least;
        }
    }
}
