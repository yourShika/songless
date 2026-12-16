using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenMusic.Core.Library;
using Songless.Mobile.Lists;

namespace Songless.Mobile.Pages;

/// <summary>The Recap of a year as a story of full-screen pages that turn on their own, with snippets of the songs it names
/// behind them, each time a little different (<see cref="RecapMix"/>: another order, other words, colors and songs). Tap
/// right for the next page, left for the last one, hold to pause, or stop it with the button at the top
/// (RecapView.swift).</summary>
public sealed partial class RecapView : Panel, IOverlay
{
    private const double PageSeconds = 7;
    private static AppModel Model => AppModel.Current;

    private readonly RecapSpan _span;
    private RecapNumbers _numbers = null!;
    private IReadOnlyList<RecapPage> _pages = [];
    private RecapMix _mix = null!;
    private readonly PreviewPlayer _preview = new() { HoldsMain = true };
    private Press _soundButton = null!;
    private Symbol _sound = null!;
    private Confetti? _confetti;
    private readonly ColorMesh _mesh = new(RecapText.Palettes[0]);
    private readonly Panel _content = new();
    private readonly Progress _bars = new() { Height = 3 };
    private readonly Motion _appear;
    private int _index;
    private double _progress, _time;
    private TimeSpan? _last;
    private bool _held, _stopped, _closing, _ready;
    private long _pressed;
    private Point _from;
    private Symbol _pause = null!;
    /// <summary>What turns on the page shown (the record).</summary>
    private Action<double>? _turns;

    public event Action? Closed;

    public RecapView(RecapSpan span, IReadOnlyList<PlayLog.Play>? plays = null)
    {
        _span = span;
        Background = Brushes.Black;
        ClipToBounds = true;
        _appear = new Motion(this, v => { Opacity = Math.Clamp(v, 0, 1); RenderTransform = new TranslateTransform(0, (1 - v) * 60); });
        Children.Add(_mesh);
        Children.Add(new Border { Background = Look.Solid(Colors.Black.Fade(0.18)), IsHitTestVisible = false });
        Children.Add(_content);
        Children.Add(Top());
        PointerPressed += (_, e) => { e.Handled = true; (_held, _pressed, _from) = (true, Environment.TickCount64, e.GetPosition(this)); };
        PointerReleased += (_, e) =>
        {
            if (!_held) return;
            _held = false;
            e.Handled = true;
            var at = e.GetPosition(this);
            if (Environment.TickCount64 - _pressed > 250) return;
            if (Math.Abs(at.X - _from.X) < 20) Go(at.X < Bounds.Width * 0.3 ? -1 : 1);
        };
        PointerCaptureLost += (_, _) => _held = false;
        Count(plays);
    }

    /// <summary>The numbers are worked out off the screen's thread while the colors already show.</summary>
    private async void Count(IReadOnlyList<PlayLog.Play>? plays)
    {
        _content.Children.Add(new Spinner { Width = 30, Height = 30 }.Center());
        var all = plays ?? await Model.CountedPlaysAsync();
        _numbers = await Task.Run(() => new RecapNumbers(_span, all));
        _mix = new RecapMix(_numbers, (ulong)Random.Shared.NextInt64(1, long.MaxValue), RecapText.Palettes.Length, t => !ImportedSong.IsNameOnly(t));
        _pages = _mix.Pages;
        _bars.Count = _pages.Count;
        _soundButton.IsVisible = HasSongs;
        _ready = true;
        Show();
    }

    private Control Top()
    {
        _pause = Ui.Icon("pause.fill", 18, Brushes.White);
        static Press Round(Symbol icon, Action tapped) => new() { OnTap = tapped, Shrink = 0.9, Width = 44, Height = 44, Child = Ui.Rounded(icon.Center(), Look.White(0.2), 20).Frame(40, 40).Center() };
        var stop = Round(_pause, () => Stop(!_stopped)).Named(L.T("Pause"));
        _sound = Ui.Icon(Model.Settings.RecapSound ? "speaker.wave.2.fill" : "speaker.slash.fill", 18, Brushes.White);
        _soundButton = Round(_sound, ToggleSound).Named(L.T(Model.Settings.RecapSound ? "Snippets Off" : "Snippets On"));
        _soundButton.IsVisible = false;
        var top = Ui.Column(8, _bars, Ui.Row(2, Ui.Text($"Songless · {_span.Title()}", Style.Footnote, Look.White(0.8), FontWeight.Bold).Grow(), _soundButton, stop,
            Round(Ui.Icon("xmark", 17, Brushes.White), Dismiss).Named(L.T("Close")))).Top();
        void Room() => top.Margin = new Thickness(16, Shell.Current.Safe.Top + 8, 16, 0);
        top.While(() => { Shell.Current.SafeAreaChanged += Room; Room(); }, () => Shell.Current.SafeAreaChanged -= Room);
        return top;
    }

    /// <summary>Which wording and move the page shows.</summary>
    private int Variant => _mix.Variants[Math.Min(_index, _mix.Variants.Count - 1)];

    private string Pick(params string[] keys) => L.T(keys[Variant % keys.Length]);

    /// <summary>The page's song, unless it plays already.</summary>
    private void PlaySnippet()
    {
        if (_closing || !Model.Settings.RecapSound || _mix.Songs[_index] is not { } song) return;
        _preview.Start(song);
    }

    private void ToggleSound()
    {
        var settings = Model.Settings;
        settings.RecapSound = !settings.RecapSound;
        settings.Save();
        _sound.Icon = settings.RecapSound ? "speaker.wave.2.fill" : "speaker.slash.fill";
        _soundButton.Named(L.T(settings.RecapSound ? "Snippets Off" : "Snippets On"));
        if (settings.RecapSound) PlaySnippet();
        else _preview.Close();
    }

    private void Stop(bool on)
    {
        _stopped = on;
        _pause.Icon = on ? "play.fill" : "pause.fill";
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Platform.Current.SetBars(darkPage: true);
        _appear.Set(0);
        Dispatcher.UIThread.Post(() => _appear.Spring(1, 0.4, 1), DispatcherPriority.Loaded);
        _last = null;
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(Step);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Platform.Current.SetBars(Look.IsDark);
        _preview.Close();
    }

    /// <summary>Thirty pictures a second are enough for the bars and the drifting colors.</summary>
    private void Step(TimeSpan now)
    {
        if (_closing || TopLevel.GetTopLevel(this) is not { } top) return;
        top.RequestAnimationFrame(Step);
        if (_last is { } last && (now - last).TotalSeconds < 1 / 40.0) return;
        var passed = Math.Min(0.1, (now - (_last ?? now)).TotalSeconds);
        _last = now;
        _time += passed;
        if (!Motion.Reduced)
        {
            _mesh.Drift(_time);
            _turns?.Invoke(_time);
            _confetti?.InvalidateVisual();
        }
        if (!_ready || _held || _stopped || _progress >= 1) return;
        _progress = Math.Min(1, _progress + passed / PageSeconds);
        _bars.Set(_index, _progress);
        if (_progress >= 1 && _index < _pages.Count - 1) Go(1);
    }

    public IReadOnlyList<RecapPage> Pages => _pages;

    /// <summary>Stands still on one page, for screenshots.</summary>
    public void GoTo(RecapPage page)
    {
        _index = Math.Max(0, _pages.ToList().IndexOf(page));
        Stop(true);
        Show();
    }

    private void Go(int step)
    {
        if (!_ready) return;
        var next = _index + step;
        if (next < 0) _progress = 0;
        if (next < 0 || next >= _pages.Count) return;
        _index = next;
        Haptics.Selection();
        Show();
    }

    private void Show()
    {
        _progress = 0;
        _bars.Set(_index, 0);
        _mesh.Show(RecapText.Palettes[_mix.Palettes[_index % _mix.Palettes.Count] % RecapText.Palettes.Length]);
        _turns = null;
        if (_confetti is not null)
        {
            Children.Remove(_confetti);
            _confetti = null;
        }
        foreach (var old in _content.Children.ToList())
        {
            old.IsHitTestVisible = false;
            var away = new Motion(_content, v => { old.Opacity = 1 - v; old.RenderTransform = new ScaleTransform(1 - 0.06 * v, 1 - 0.06 * v); });
            away.Ease(1, 0.25, () => _content.Children.Remove(old));
        }
        var page = Fit(Content(_pages[_index]), _pages[_index] == RecapPage.Intro);
        _content.Children.Add(page);
        // Pages come in a little differently each time: growing, from the side, or up from below.
        var way = Motion.Reduced ? -1 : Variant % 3;
        var come = new Motion(_content, v =>
        {
            page.Opacity = v;
            page.RenderTransform = way switch
            {
                1 => new TranslateTransform(90 * (1 - v), 0),
                2 => new TransformGroup { Children = { new ScaleTransform(0.92 + 0.08 * v, 0.92 + 0.08 * v), new TranslateTransform(0, 70 * (1 - v)) } },
                0 => new ScaleTransform(1.06 - 0.06 * v, 1.06 - 0.06 * v),
                _ => null,
            };
        });
        come.Set(0);
        come.Ease(1, 0.45);
        if (_pages[_index] == RecapPage.Summary && !Motion.Reduced)
        {
            _confetti = new Confetti(Variant);
            Children.Insert(Children.IndexOf(_content), _confetti);
        }
        PlaySnippet();
    }

    /// <summary>A burst of paper falling over the summary, once.</summary>
    private sealed class Confetti(int seed) : Control
    {
        private readonly long _start = Environment.TickCount64;
        private static readonly Color[] Colors = [Avalonia.Media.Colors.White, Color.FromRgb(255, 214, 10), Color.FromRgb(255, 55, 95), Color.FromRgb(0, 199, 190),
            Color.FromRgb(255, 149, 0), Color.FromRgb(50, 173, 230)];

        public override void Render(DrawingContext context)
        {
            var t = (Environment.TickCount64 - _start) / 1000.0;
            if (t > 4.5) return;
            var random = new Random(seed);
            var (width, height) = (Bounds.Width, Bounds.Height);
            for (var i = 0; i < 70; i++)
            {
                var (x0, speed, drift, delay) = (random.NextDouble() * width, 160 + random.NextDouble() * 220, (random.NextDouble() - 0.5) * 90, random.NextDouble() * 0.8);
                var time = t - delay;
                var y = -20 + time * speed;
                if (time <= 0 || y > height + 20) continue;
                var x = x0 + Math.Sin(time * 3 + i) * 18 + drift * time;
                var turn = Matrix.CreateRotation((time * 220 * (i % 2 == 0 ? 1 : -1) + i * 23) * Math.PI / 180) * Matrix.CreateTranslation(x, y);
                using (context.PushTransform(turn))
                using (context.PushOpacity(Math.Clamp(4.5 - t, 0, 1)))
                    context.FillRectangle(new SolidColorBrush(Colors[i % Colors.Length]), new Rect(-4, -2.5, 8, 5));
            }
        }
    }

    /// <summary>In the middle of the screen, smaller when a small phone has no room for it.</summary>
    private static Control Fit(Control view, bool fills)
    {
        var safe = Shell.Current.Safe;
        var room = new Thickness(28, safe.Top + 70, 28, safe.Bottom + 24);
        if (fills) { view.Margin = room; return view; }
        view.Width = Math.Min(Shell.Current.Bounds.Width, 560) - 56;
        return new Viewbox { Child = view, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = room }.Center();
    }

    public void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        _preview.Close();
        IsHitTestVisible = false;
        _appear.Ease(0, 0.2, () => Closed?.Invoke());
    }

    /// <summary>The story's pages as thin lines: full, filling, empty.</summary>
    private sealed class Progress : Control
    {
        private int _at;
        private double _part;
        public int Count { get; set; } = 1;

        public void Set(int at, double part)
        {
            (_at, _part) = (at, part);
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            var wide = (Bounds.Width - 4 * (Count - 1)) / Count;
            for (var i = 0; i < Count; i++)
            {
                var box = new Rect(i * (wide + 4), 0, wide, 3);
                context.DrawRectangle(Look.White(0.3), null, new RoundedRect(box, 1.5));
                var full = i < _at ? 1 : i == _at ? _part : 0;
                if (full > 0) context.DrawRectangle(Brushes.White, null, new RoundedRect(box.WithWidth(Math.Max(3, wide * full)), 1.5));
            }
        }
    }

    /// <summary>Comes up into place, in from the side, or turning and growing, after a moment.</summary>
    private sealed class Rise : Decorator
    {
        private readonly Motion _motion;
        private readonly double _delay;

        public Rise(double delay, Control child, int side = 0, bool turns = false)
        {
            (_delay, Child) = (delay, child);
            _motion = new Motion(this, v =>
            {
                Opacity = Math.Clamp(v, 0, 1);
                var size = 0.3 + 0.7 * v;
                RenderTransform = turns ? new TransformGroup { Children = { new ScaleTransform(size, size), new RotateTransform(-120 * (1 - v)) } }
                    : new TranslateTransform(side * 60 * (1 - v), side == 0 ? 28 * (1 - v) : 0);
            });
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (Motion.Reduced) { _motion.Set(1); return; }
            _motion.Set(0);
            DispatcherTimer.RunOnce(() => _motion.Spring(1, 0.7, 0.75), TimeSpan.FromSeconds(_delay));
        }
    }
}
