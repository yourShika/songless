using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using Windows.System;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>The song's own start and end on a progress slider (iOS: TrimMarks): a small bracket above the track at each, to
/// drag or to move with the arrow keys. They show while the song has a start or end of its own, and for both ends once
/// Set on the Progress Bar was chosen in its menu; else there is nothing, as ever.</summary>
internal sealed class TrimHandles
{
    // WinUI's horizontal slider: the thumb's center runs from half its width to the width less that.
    private const double ThumbWidth = 18;

    private static string? _editing;
    private static event Action? EditingChanged;

    /// <summary>Both handles show for the song playing now, until another one plays.</summary>
    public static bool Editing => _editing is { } id && App.Services.Player is { CanSetTrim: true, Current: { } track } && SongKey.Of(track) == id;

    public static void Edit(bool on)
    {
        _editing = on && App.Services.Player is { CanSetTrim: true, Current: { } track } ? SongKey.Of(track) : null;
        EditingChanged?.Invoke();
    }

    private readonly Slider _slider;
    private readonly Canvas _canvas = new();
    private readonly Handle _start, _end;
    private readonly Border _bubble;
    private readonly TextBlock _time = new() { FontSize = 12 };
    private static PlayerController Player => App.Services.Player;

    public TrimHandles(Slider slider, Brush brush)
    {
        _slider = slider;
        _start = new Handle(this, true, brush);
        _end = new Handle(this, false, brush);
        _bubble = new Border
        {
            Padding = new Thickness(8, 4, 8, 5),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Background = (Brush)Application.Current.Resources["SolidBackgroundFillColorQuarternaryBrush"],
            BorderBrush = (Brush)Application.Current.Resources["SurfaceStrokeColorFlyoutBrush"],
            Child = _time,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        _canvas.Children.Add(_start);
        _canvas.Children.Add(_end);
        _canvas.Children.Add(_bubble);
        Attach();
        slider.SizeChanged += (_, _) => Update();
        slider.RegisterPropertyChangedCallback(RangeBase.MaximumProperty, (_, _) => Update());
        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is not nameof(PlayerController.CurrentTrim)) return;
            // Playing in sync began: the song plays in full there, and the handles don't come back by themselves after it.
            if (!Player.CanSetTrim) _editing = null;
            Update();
        }
        slider.Loaded += (_, _) =>
        {
            Attach();
            Player.PropertyChanged -= Changed;
            EditingChanged -= Update;
            Player.PropertyChanged += Changed;
            EditingChanged += Update;
            Update();
        };
        slider.Unloaded += (_, _) => { Player.PropertyChanged -= Changed; EditingChanged -= Update; };
        Update();
    }

    /// <summary>For the keyboard, after Set on the Progress Bar.</summary>
    public void FocusStart() => _start.Focus(FocusState.Keyboard);

    private void Attach()
    {
        if (_canvas.Parent is not null || VisualTreeHelper.GetParent(_slider) is not Grid grid) return;
        Grid.SetColumn(_canvas, Grid.GetColumn(_slider));
        Grid.SetRow(_canvas, Grid.GetRow(_slider));
        _canvas.Margin = _slider.Margin;
        grid.Children.Add(_canvas);
    }

    private double Length => _slider.Maximum;

    private double X(double seconds) => ThumbWidth / 2 + Math.Clamp(seconds / Length, 0, 1) * (_slider.ActualWidth - ThumbWidth);

    private double Seconds(double x) => Math.Clamp((x - ThumbWidth / 2) / Math.Max(1, _slider.ActualWidth - ThumbWidth), 0, 1) * Length;

    /// <summary>Where they are, or where the one being dragged would go (<paramref name="dragged"/>).</summary>
    private void Update() => Show(Player.CurrentTrim);

    private void Show(SongTrim trim)
    {
        var room = _slider.ActualWidth >= ThumbWidth * 2 && Length > SongTrim.MinLength && Player.CanSetTrim;
        Place(_start, trim.Start ?? (Editing ? 0 : null), room);
        Place(_end, trim.End ?? (Editing ? Length : null), room);
    }

    private void Place(Handle handle, double? at, bool room)
    {
        handle.Visibility = at is not null && room ? Visibility.Visible : Visibility.Collapsed;
        if (at is not { } seconds || !room) return;
        handle.Seconds = seconds;
        Canvas.SetLeft(handle, X(seconds) - handle.Width / 2);
        // Its foot on the track's upper edge, clear of the thumb.
        Canvas.SetTop(handle, _slider.ActualHeight / 2 - handle.Height + 2);
    }

    private static SongTrim Saved => Player.Current is { } track ? Player.TrimOf(track).FittedTo(Player.Duration) : SongTrim.None;

    private SongTrim Moved(Handle handle, double seconds) => handle.IsStart ? Saved.WithStart(seconds, Length) : Saved.WithEnd(seconds, Length);

    private void Preview(Handle handle, double x)
    {
        Show(Moved(handle, Seconds(x)));
        Bubble(handle);
    }

    private void Bubble(Handle? handle)
    {
        _bubble.Visibility = handle is null ? Visibility.Collapsed : Visibility.Visible;
        if (handle is null) return;
        _time.Text = ViewModels.Format.Time(handle.Seconds);
        _bubble.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(_bubble, X(handle.Seconds) - _bubble.DesiredSize.Width / 2);
        Canvas.SetTop(_bubble, _slider.ActualHeight / 2 - handle.Height - _bubble.DesiredSize.Height - 2);
    }

    private void Set(Handle handle, double seconds)
    {
        if (Player is { CanSetTrim: true, Current: { } track }) Player.SetTrim(track, Moved(handle, seconds));
        Update();
    }

    private void Remove(Handle handle)
    {
        if (Player is not { CanSetTrim: true, Current: { } track }) return;
        var trim = Saved;
        Player.SetTrim(track, handle.IsStart ? new SongTrim(null, trim.EndMs) : new SongTrim(trim.StartMs));
        Update();
    }

    /// <summary>One bracket: "[" for the start, "]" for the end.</summary>
    private sealed partial class Handle : UserControl
    {
        private readonly TrimHandles _owner;
        private bool _dragging;

        public bool IsStart { get; }
        public double Seconds { get; set; }
        public double Length => _owner.Length;

        public Handle(TrimHandles owner, bool isStart, Brush brush)
        {
            _owner = owner;
            IsStart = isStart;
            Width = 18;
            Height = 18;
            IsTabStop = true;
            UseSystemFocusVisuals = true;
            ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
            var grid = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            grid.Children.Add(new Rectangle { Width = 2.5, Height = 14, Fill = brush, RadiusX = 1, RadiusY = 1, VerticalAlignment = VerticalAlignment.Bottom });
            grid.Children.Add(new Rectangle
            {
                Width = 7, Height = 6, Fill = brush, RadiusX = 1.5, RadiusY = 1.5, VerticalAlignment = VerticalAlignment.Top,
                Margin = isStart ? new Thickness(5, 4, 0, 0) : new Thickness(0, 4, 5, 0),
            });
            Content = grid;
            AutomationProperties.SetName(this, isStart ? T("Start of Song") : T("End of Song"));
            AutomationProperties.SetAutomationId(this, isStart ? "TrimStart" : "TrimEnd");
            PointerPressed += (_, e) =>
            {
                _dragging = CapturePointer(e.Pointer);
                if (_dragging) _owner.Bubble(this);
                e.Handled = true;
            };
            PointerMoved += (_, e) =>
            {
                if (_dragging) _owner.Preview(this, e.GetCurrentPoint(_owner._slider).Position.X);
            };
            PointerReleased += (_, e) =>
            {
                e.Handled = true;
                if (!_dragging) return;
                _dragging = false;
                ReleasePointerCapture(e.Pointer);
                _owner.Bubble(null);
                _owner.Set(this, Seconds);
            };
            PointerCaptureLost += (_, _) =>
            {
                if (!_dragging) return;
                _dragging = false;
                _owner.Bubble(null);
                _owner.Update();
            };
            GotFocus += (_, _) => { if (FocusState == FocusState.Keyboard) _owner.Bubble(this); };
            LostFocus += (_, _) => _owner.Bubble(null);
            KeyDown += (_, e) =>
            {
                double? to = e.Key switch
                {
                    VirtualKey.Left or VirtualKey.Down => Seconds - 1,
                    VirtualKey.Right or VirtualKey.Up => Seconds + 1,
                    VirtualKey.PageDown => Seconds - 10,
                    VirtualKey.PageUp => Seconds + 10,
                    _ => null,
                };
                if (to is { } seconds) MoveTo(seconds);
                else if (e.Key is VirtualKey.Delete or VirtualKey.Back) _owner.Remove(this);
                else return;
                e.Handled = true;
            };
            var menu = new MenuFlyout();
            menu.Opening += (_, _) =>
            {
                menu.Items.Clear();
                menu.Items.Add(MediaMenus.RemoveTrimItem(Player.Current));
            };
            ContextFlyout = menu;
        }

        public void MoveTo(double seconds)
        {
            _owner.Set(this, seconds);
            if (FocusState == FocusState.Keyboard) _owner.Bubble(this);
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        /// <summary>A screen reader reads and moves it like a slider, in seconds.</summary>
        private sealed partial class Peer(Handle owner) : FrameworkElementAutomationPeer(owner), IRangeValueProvider, IValueProvider
        {
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
            protected override object GetPatternCore(PatternInterface pattern) =>
                pattern is PatternInterface.RangeValue or PatternInterface.Value ? this : base.GetPatternCore(pattern);
            double IRangeValueProvider.Value => owner.Seconds;
            public double Minimum => 0;
            public double Maximum => owner.Length;
            public double SmallChange => 1;
            public double LargeChange => 10;
            public bool IsReadOnly => false;
            void IRangeValueProvider.SetValue(double value) => owner.MoveTo(value);
            string IValueProvider.Value => ViewModels.Format.Time(owner.Seconds);
            void IValueProvider.SetValue(string value) => throw new InvalidOperationException();
        }
    }
}
