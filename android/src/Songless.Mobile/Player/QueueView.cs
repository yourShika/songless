using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenMusic.Core;

namespace Songless.Mobile.PlayerViews;

/// <summary>The queue (QueueView.swift): shuffle, repeat and autoplay on top, what was played folded away, then what comes
/// next: a tap jumps there, the handle moves a song, a swipe to the left takes it out.</summary>
public sealed partial class QueueView : Panel
{
    private const double RowHeight = 58;

    private readonly AppModel _model;
    private readonly PlayerController _player;
    private readonly Stack _column = new() { Margin = new Thickness(0, 12, 0, 28) };
    private readonly ScrollViewer _scroll;
    private readonly Panel _toggles = new();
    private Control? _shuffle;
    private bool _before, _moving;
    /// <summary>The row a finger drags now.</summary>
    private QueueRow? _dragged;
    /// <summary>One list: the song the list was last scrolled to. Another song, or the queue opened again, scrolls to it;
    /// a queue that only changed (Autoplay added songs) stays where it was scrolled.</summary>
    private Guid? _placedFor;
    /// <summary>How many of the songs before the current one show above it after scrolling there.</summary>
    private const int EarlierInView = 3;

    public QueueView(AppModel model)
    {
        (_model, _player) = (model, model.Player);
        _scroll = new ScrollViewer
        {
            Content = _column, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            OpacityMask = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = { new(Colors.Transparent, 0), new(Colors.Black, 0.035), new(Colors.Black, 0.93), new(Colors.Transparent, 1) },
            },
        };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { _toggles, _scroll } };
        Grid.SetRow(_scroll, 1);
        Children.Add(grid);
        AttachedToVisualTree += (_, _) => (_placedFor, _shown) = (null, null);
        // Its name only: DiscoverRests is told with every change of the queue.
        this.OnPlayer(() => _shuffle?.Named(_model.ShuffleName), nameof(PlayerController.DiscoverRests));
        this.OnPlayer(Toggles, nameof(PlayerController.Shuffle), nameof(PlayerController.ShuffleMode), nameof(PlayerController.RepeatMode), nameof(PlayerController.Autoplay));
        this.OnPlayer(Follow, nameof(PlayerController.Queue), nameof(PlayerController.CurrentIndex), nameof(PlayerController.Current), nameof(PlayerController.Autoplay), nameof(PlayerController.RepeatsPlaylist));
        FollowSkips();
    }

    private void Toggles()
    {
        static Control One(string icon, string name, bool on, Action tapped) => new Press
        {
            Shrink = 0.94, OnTap = () => { Haptics.Selection(); tapped(); }, IsChecked = on,
            Child = Ui.Rounded(Ui.Icon(icon, 20, on ? Brushes.Black : Brushes.White).Center(), on ? Look.White(0.92) : Look.White(0.14), 18).Frame(height: 36),
        }.Reach(0, 6).Named(name).Grow();
        _toggles.Children.Clear();
        _shuffle = One(_player.ShuffleMode == ShuffleMode.Discover ? "sparkles" : "shuffle", _model.ShuffleName, _player.Shuffle, _model.NextShuffle);
        _toggles.Children.Add(Ui.Row(10, _shuffle,
            One(_player.RepeatMode == RepeatMode.One ? "repeat.1" : "repeat", L.T("Repeat"), _player.RepeatMode != RepeatMode.Off,
                _model.NextRepeat),
            One("infinity", L.T("Autoplay"), _player.Autoplay, () => { _player.Autoplay = !_player.Autoplay; _model.Settings.Autoplay = _player.Autoplay; _model.Settings.Save(); })).Pad(24, 6, 24, 4));
    }

    private void Write(bool settles = false)
    {
        (_shown, _settles, _own) = (Shown(), settles, 0);
        _column.Children.Clear();
        var earlier = _player.PreviousEntries;
        // The queue is the list being played: one list of all its songs with the current one in it (it opens there),
        // instead of Played Before and Playing Next apart. Autoplay's songs follow at its end.
        if (_player.CurrentEntry is { } current)
        {
            OneList(earlier, current);
            return;
        }
        if (earlier.Count > 0)
        {
            _column.Children.Add(new RowPress
            {
                Height = 44, OnTap = () => { _before = !_before; Write(); },
                Child = Ui.Row(8, Ui.Text(L.T("Played Before"), Style.Headline, Brushes.White), Ui.Text(earlier.Count.ToString(), Style.Subheadline, Look.White(0.5)).Grow(),
                    Ui.Icon(_before ? "chevron.down" : "chevron.right", 15, Look.White(0.5))).PadX(24),
            });
            if (_before)
                _column.Children.Add(new Lazy(earlier.Count, i => new RowPress
                {
                    OnTap = () => _model.Jump(earlier[i].Uid),
                    Child = Ui.Row(12, new ArtworkView(earlier[i].Track.Artwork) { CornerRadius = 5, Width = 36, Height = 36 }, Words(earlier[i])).PadX(24).Do(r => r.Opacity = 0.7),
                }) { Extent = 48 });
        }
        var next = _player.UpNext;
        var context = next.FirstOrDefault()?.Context ?? _player.CurrentContext;
        var from = _player.CurrentEntry?.IsDiscovery == true ? L.T("Discovered for you") : next.Count > 0 && next[0].IsAutoplay ? L.T("Autoplay: similar music") : context is { Title.Length: > 0, Kind: not PlaybackContextKind.Autoplay } ? L.F("From %@", context.Title) : null;
        _column.Children.Add(Ui.Row(8, Ui.Column(1, Ui.Text(L.T("Playing Next"), Style.Headline, Brushes.White), from is null ? null : Ui.Text(from, Style.Subheadline, Look.White(0.6))).Grow(),
            TransitionButton(),
            new Press { Width = 40, Height = 40, Shrink = 0.86, Child = Ui.Icon("ellipsis", 21, Look.White(0.8)).Center() }.Do(p => p.OnTap = () => QueueMenu(p)).Named(L.T("More"))).Pad(24, 10, 14, 8));
        if (next.Count == 0)
        {
            _column.Children.Add(NothingNext());
            return;
        }
        Coming(next);
    }

    private Control NothingNext() => Ui.Text(L.T(_player.RepeatsPlaylist ? "The playlist starts over after this song."
        : _player.Autoplay ? "Autoplay picks similar songs when the queue ends." : "Nothing playing next."), Style.Subheadline, Look.White(0.6), lines: 3).Pad(24, 8, 24, 8);

    /// <summary>The songs to come. The next one that plays has a row of its own (and those before it that will be skipped): it
    /// is taller while it says how the transition into it goes, and the list's rows are all of one height.</summary>
    private void Coming(IReadOnlyList<QueueEntry> next)
    {
        _own = Next(next) + 1;
        for (var i = 0; i < _own; i++) _column.Children.Add(new QueueRow(this, next[i], i));
        if (next.Count > _own) _column.Children.Add(new Lazy(next.Count - _own, i => new QueueRow(this, next[i + _own], i + _own)) { Extent = RowHeight });
    }

    private void OneList(IReadOnlyList<QueueEntry> earlier, QueueEntry current)
    {
        var next = _player.UpNext;
        var context = _player.CurrentContext;
        var from = context is { Title.Length: > 0, Kind: not PlaybackContextKind.Autoplay } ? L.F("From %@", context.Title) : null;
        _column.Children.Add(Ui.Row(8, Ui.Column(1, Ui.Text(L.T("Queue"), Style.Headline, Brushes.White), from is null ? null : Ui.Text(from, Style.Subheadline, Look.White(0.6))).Grow(),
            TransitionButton(),
            new Press { Width = 40, Height = 40, Shrink = 0.86, Child = Ui.Icon("ellipsis", 21, Look.White(0.8)).Center() }.Do(p => p.OnTap = () => QueueMenu(p)).Named(L.T("More"))).Pad(24, 10, 14, 8));
        if (earlier.Count > 0)
            _column.Children.Add(new Lazy(earlier.Count, i => new RowPress
            {
                Height = RowHeight, OnTap = () => _model.Jump(earlier[i].Uid),
                Child = Ui.Row(12, new ArtworkView(earlier[i].Track.Artwork) { CornerRadius = 6, Width = 44, Height = 44 }, Words(earlier[i])).PadX(24).Do(r => r.Opacity = 0.6),
            }) { Extent = RowHeight });
        var now = Ui.Rounded(Ui.Row(12, new ArtworkView(current.Track.Artwork) { CornerRadius = 6, Width = 44, Height = 44 },
            Ui.Column(1, Ui.Text(current.Track.DisplayTitle, Style.Body, Brushes.White, weight: FontWeight.SemiBold), Ui.Text(current.Track.ArtistLine, Style.Subheadline, Look.White(0.7))).Grow(),
            Ui.Icon("speaker.wave.2.fill", 17, Look.White(0.85)).Named(L.T("Now Playing"))), Look.White(0.1), 12, new Thickness(10, 7)).PadX(14);
        _column.Children.Add(now);
        if (next.Count > 0) Coming(next);
        else _column.Children.Add(NothingNext());
        // The current song near the top, a few before it above in view and the rest in reach by scrolling back.
        // A song already in sight from the top stays there: the heading with its menu stays in view.
        if (_placedFor == current.Uid) return;
        _placedFor = current.Uid;
        Dispatcher.UIThread.Post(() =>
        {
            if (now.TranslatePoint(default, _column) is not { } at) return;
            var inSight = at.Y + now.Bounds.Height <= _scroll.Viewport.Height * 0.7;
            _scroll.Offset = new Vector(0, inSight ? 0 : Math.Max(0, at.Y - RowHeight * Math.Min(earlier.Count, EarlierInView) - 8));
        }, DispatcherPriority.Loaded);
    }

    /// <summary>The transition out of the song playing now.</summary>
    private Press TransitionButton()
    {
        var icon = Ui.Icon("arrow.triangle.merge", 20, Look.White(0.8));
        var press = new Press { Width = 44, Height = 44, Shrink = 0.86, Child = icon.Center() }.Named(L.T("Transition into the Next Song"));
        press.OnTap = () => { if (_player.Current is { } track) Menus.Show(press, Menus.Transitions(track), dark: true); };
        void Now()
        {
            press.IsVisible = _player.Current is not null;
            if (_player.Current is { } track) icon.Icon = Menus.Transition(track, _player.NextEntry?.Track).Symbol!;
        }
        // (Repeat All: the first song follows the last one.)
        return press.While(() => _model.FlowChanged += Now, () => _model.FlowChanged -= Now).OnPlayer(Now, nameof(PlayerController.RepeatMode));
    }

    private void QueueMenu(Control from) => Menus.Show(from,
    [
        .. Earlier(),
        new(L.T("Save Queue as Playlist"), "music.note.list", () => Ask.ForText(L.T("New Playlist"), L.T("Playlist Name"), _player.CurrentContext?.Title ?? "", L.T("Create"),
            // Autoplay's songs only when there is nothing else (Autoplay alone, a radio).
            name => _model.CreateMix(name, _player.Queue.Any(e => !e.IsAutoplay) ? [.. _player.Queue.Where(e => !e.IsAutoplay).Select(e => e.Track)]
                : [.. _player.Queue.Select(e => e.Track)]))),
        MenuLine.Gap,
        new(L.T("Clear Queue"), "trash", () =>
        {
            if (_player.ClearUpNext(includingAutoplay: true) is { } cleared) _model.Show(L.T("Queue cleared"), "trash", () => _player.RestoreUpNext(cleared));
        }, Destructive: true),
    ], dark: true);

    /// <summary>Earlier Queues: what something new replaced, each one brought back with its place and position.</summary>
    private IEnumerable<MenuLine> Earlier()
    {
        if (_player.EarlierQueues.Count == 0) yield break;
        yield return new(L.T("Earlier Queues"), "clock.arrow.circlepath", More: () => Task.FromResult<IReadOnlyList<MenuLine>>(
        [
            .. _player.EarlierQueues.Select(q => new MenuLine(Name(q), null, () => _model.PlayEarlierQueue(q.Id))),
            MenuLine.Gap,
            new(L.T("Clear Earlier Queues"), "trash", _player.ClearEarlierQueues, Destructive: true),
        ]));

        // "Chill Mix · Blinding Lights": where it came from and the song it was left at.
        static string Name(EarlierQueue queue)
        {
            var song = queue.Current?.Track.DisplayTitle ?? "";
            return queue.Source is { Kind: not PlaybackContextKind.Autoplay, Title.Length: > 0 } source
                ? (source.Kind == PlaybackContextKind.Radio ? OpenMusic.Core.Support.TitleNoise.Display(source.Title) : source.Title) + " · " + song : song;
        }
    }

    private void Remove(QueueEntry entry, int at)
    {
        _player.Remove(entry.Uid);
        _model.Show(L.F("Removed “%@”", entry.Track.DisplayTitle), "minus.circle", () => _player.InsertAtUpNextOffset([entry.Track], at, entry.Context));
    }

    /// <summary>One song to come.</summary>
    private sealed class QueueRow : Panel
    {
        private readonly QueueView _queue;
        private readonly QueueEntry _entry;
        private readonly int _at;
        private readonly Motion _side, _lift;
        private readonly Control _row;
        private readonly Border _bin;
        private readonly FlowQueueLine? _flow;
        private readonly TranslateTransform? _beside, _below;
        private readonly SkipWords _skip;
        private bool _down, _swiping, _dragging;
        private Point _start;
        /// <summary>How far the list scrolled under the finger while dragging, and how fast it scrolls at an edge.</summary>
        private double _scrolled, _pace, _finger;
        private DateTime? _edgeSince;
        private DateTime _ticked;
        private double _owed;
        private bool _framing;

        public QueueRow(QueueView queue, QueueEntry entry, int at)
        {
            (_queue, _entry, _at) = (queue, entry, at);
            ClipToBounds = false;
            Height = RowHeight;
            var art = new ArtworkView(entry.Track.Artwork) { CornerRadius = 6, Width = 44, Height = 44 };
            _skip = new SkipWords(this, art);
            var words = Words(entry, _skip);
            if (at == queue._own - 1)
            {
                (_beside, _below) = (new(), new());
                art.RenderTransform = _beside;
                _flow = new FlowQueueLine(entry.Track.Id, entry.Track.DisplayTitle, arrives: queue._settles);
                _flow.Resized = () => Height = RowHeight + _flow.Tall;
                _flow.Opened = Open;
                Height = RowHeight + _flow.Tall;
                words = Ui.Column(2, words.Grow(0), _flow).Grow();
            }
            var handle = new Border { Width = 44, Background = Brushes.Transparent, Child = Ui.Icon("line.3.horizontal", 20, Look.White(0.4)).Center(), RenderTransform = _beside };
            _bin = new Border { Background = Look.Solid(Color.Parse("#FF453A")), Child = Ui.Icon("trash", 22, Brushes.White).At(HorizontalAlignment.Right).Pad(0, 0, 28, 0), Opacity = 0 };
            _row = new RowPress
            {
                OnTap = () => queue._model.Jump(entry.Uid), OnHold = from => Menus.Show(from, MediaItem.Of(entry.Track), () => queue.Remove(entry, at), "Remove from Queue", dark: true,
                    second: queue._player.IsPassedOver(entry.Uid) && !entry.Track.IsOwn ? Menus.Versions(entry.Track) : null, more: [Menus.Transition(entry.Track, queue._player.EntryAfter(entry.Uid)?.Track)]),
                Child = Ui.Row(12, art, words, handle).Pad(24, 0, 12, 0),
            }.Named(entry.Track.DisplayTitle);
            Children.Add(_bin);
            Children.Add(_row);
            _side = new Motion(this, v =>
            {
                _row.RenderTransform = new TranslateTransform(v, 0);
                _bin.Opacity = Math.Clamp(-v / 60, 0, 1);
            });
            _lift = new Motion(this, v => RenderTransform = new TranslateTransform(0, v));
            Skips();
            AttachedToVisualTree += (_, _) => Skips();

            AddHandler(PointerPressedEvent, (_, e) => { (_down, _swiping, _start) = (true, false, e.GetPosition(_queue)); }, RoutingStrategies.Tunnel);
            AddHandler(PointerMovedEvent, (_, e) =>
            {
                if (!_down || _dragging) return;
                var d = e.GetPosition(_queue) - _start;
                if (!_swiping && d.X < -14 && Math.Abs(d.X) > Math.Abs(d.Y) * 1.5) { _swiping = true; e.Pointer.Capture(this); }
                if (_swiping) { _side.Set(Math.Min(0, d.X)); e.Handled = true; }
            }, RoutingStrategies.Tunnel);
            AddHandler(PointerReleasedEvent, (_, _) => Let(), RoutingStrategies.Tunnel, handledEventsToo: true);
            PointerCaptureLost += (_, _) => Let();

            handle.PointerPressed += (_, e) =>
            {
                _dragging = _queue._moving = true;
                _queue._dragged = this;
                (_start, _scrolled) = (e.GetPosition(_queue), 0);
                ZIndex = 5;
                (Parent as Control)?.SetValue(ZIndexProperty, 5);
                if (Parent is Lazy list) list.Holding = _at - _queue._own;
                Haptics.Impact();
                // The list must not take a finger on the handle for a scroll (as in Edit Playlist, DragList).
                e.PreventGestureRecognition();
                e.Pointer.Capture(handle);
                e.Handled = true;
                _row.Opacity = 0.9;
            };
            handle.PointerMoved += (_, e) =>
            {
                if (!_dragging) return;
                _finger = e.GetPosition(_queue).Y;
                _lift.Set(_finger - _start.Y + _scrolled);
                Edge(e.GetPosition(_queue._scroll).Y);
            };
            handle.PointerReleased += (_, _) => Drop();
            handle.PointerCaptureLost += (_, _) => Drop();
        }

        /// <summary>The song will be skipped, or won't be any more.</summary>
        public void Skips()
        {
            var since = _queue._skipped.TryGetValue(_entry.Uid, out var at) ? at : (DateTime?)null;
            _skip.Follow(since);
            var title = _entry.Track.DisplayTitle;
            if (since is not null) AutomationProperties.SetName(_row, $"{title}, {L.F("Will be skipped: %@", _queue._model.WhySkipped(_entry))}");
            else if (_flow is null) AutomationProperties.SetName(_row, title);
        }

        /// <summary>The transition's line comes or goes: the row has its new height already, and what was moved by that slides
        /// there, the cover and the handle (in the row's middle) half as far as the rows below.</summary>
        private void Open(double open)
        {
            var closed = (1 - open) * _flow!.Tall;
            (_beside!.Y, _below!.Y) = (-closed / 2, -closed);
            if (Parent is not Panel column) return;
            for (var i = column.Children.IndexOf(this) + 1; i < column.Children.Count; i++) column.Children[i].RenderTransform = closed > 0 ? _below : null;
        }

        private void Let()
        {
            _down = false;
            if (!_swiping) return;
            _swiping = false;
            if (_side.Value < -90) { Haptics.Impact(); _side.Ease(-Bounds.Width, 0.16, () => _queue.Remove(_entry, _at)); }
            else _side.Spring(0, 0.3, 0.9);
        }

        /// <summary>Held at the top or the bottom of the list, it scrolls on, and the song with it: hardly at first, faster
        /// the longer and the deeper, as Android's own lists do it (ItemTouchHelper: up to full speed in two seconds), so a
        /// finger only passing by moves nothing.</summary>
        private void Edge(double y)
        {
            var room = _queue._scroll.Bounds.Height;
            var zone = Math.Min(48, room * 0.15);
            var depth = y < zone ? y - zone : y > room - zone ? y - room + zone : 0;
            _pace = Math.Clamp(depth / zone, -1.3, 1.3) * 700;
            if (_pace == 0) { _edgeSince = null; return; }
            if (_edgeSince is not null) return;
            (_edgeSince, _ticked, _owed) = (DateTime.UtcNow, DateTime.UtcNow, 0);
            if (_framing) return;
            _framing = true;
            TopLevel.GetTopLevel(this)?.RequestAnimationFrame(Frame);
        }

        /// <summary>One frame of scrolling at the edge, while the finger stays there.</summary>
        private void Frame(TimeSpan _)
        {
            if (!_dragging || _edgeSince is not { } since || TopLevel.GetTopLevel(this) is not { } top) { _framing = false; return; }
            var now = DateTime.UtcNow;
            var held = (now - since).TotalSeconds;
            var dt = Math.Min(0.1, (now - _ticked).TotalSeconds);
            _ticked = now;
            _owed += _pace * dt * Math.Pow(Math.Min(1, held / 2), 5);
            if (Math.Abs(_owed) >= 1)
            {
                var scroll = _queue._scroll;
                var before = scroll.Offset.Y;
                scroll.Offset = new Vector(0, Math.Clamp(before + Math.Truncate(_owed), 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height)));
                _owed -= Math.Truncate(_owed);
                if (scroll.Offset.Y != before)
                {
                    _scrolled += scroll.Offset.Y - before;
                    _lift.Set(_finger - _start.Y + _scrolled);
                }
            }
            top.RequestAnimationFrame(Frame);
            // Asks for the next frame also when nothing moved yet.
            InvalidateVisual();
        }

        /// <summary>The queue changed under the finger (another song began): the edge waits anew.</summary>
        public void Changed()
        {
            if (_edgeSince is not null) _edgeSince = DateTime.UtcNow;
        }

        private void Drop()
        {
            if (!_dragging) return;
            _dragging = _queue._moving = false;
            _queue._dragged = null;
            _edgeSince = null;
            if (Parent is Lazy list) list.Holding = -1;
            ZIndex = 0;
            _row.Opacity = 1;
            // The first row is taller by its transition's line: that much of the way down is its own.
            var lift = _lift.Value > 0 ? Math.Max(0, _lift.Value - (_flow?.Tall ?? 0)) : _lift.Value;
            var by = (int)Math.Round(lift / RowHeight);
            _lift.Set(0);
            // The song by its place now: another may have started meanwhile, and the queue moved up by one.
            var next = _queue._player.UpNext;
            var at = -1;
            for (var i = 0; i < next.Count; i++) if (next[i].Uid == _entry.Uid) { at = i; break; }
            var to = Math.Clamp(at + by, 0, next.Count - 1);
            // A move names the place before which the song goes, as SwiftUI's lists do.
            if (at >= 0 && to != at) _queue._player.MoveUpNext([at], to > at ? to + 1 : to);
            _queue.Write();
        }
    }
}
