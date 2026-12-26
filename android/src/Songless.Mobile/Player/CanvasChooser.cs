using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube;

namespace Songless.Mobile.PlayerViews;

/// <summary>Choose Canvas…: videos for the song (the search can be narrowed to AMVs, edits, the official video or a concert;
/// it asks only when told to, and each search once), then the stretch of one of them, its length and which part of a wide
/// picture. (CanvasChooser.swift)</summary>
public sealed class CanvasChooser : FormSheet
{
    /// <summary>Search words, the same in every language.</summary>
    private static readonly string[] Words = ["AMV", "Edit", "MV", "Live"];

    private readonly Track _song;
    private readonly Field _query = new(L.T("Search YouTube"));
    private readonly Dictionary<string, IReadOnlyList<Track>> _asked = [];
    private IReadOnlyList<Track>? _found;
    private string? _word, _problem;
    private bool _busy, _isShown;
    private CanvasEditor? _editor;

    public CanvasChooser(Track song)
    {
        _song = song;
        // Without "(feat. …)" and the like, which keep YouTube from finding the official video.
        _query.Text = CanvasMatching.Query(song);
        _query.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
            Search();
        };
        this.While(() => { _isShown = true; if (_found is null && !_busy) Search(); }, () => { _isShown = false; _editor?.Close(); _editor = null; });
    }

    protected override string Title => L.T("Choose Canvas");

    private string Wanted => string.Join(' ', new[] { _query.Text?.Trim(), _word }.Where(w => !string.IsNullOrEmpty(w)));

    private async void Search()
    {
        var wanted = Wanted;
        if (wanted.Length == 0) return;
        _problem = null;
        if (!_asked.TryGetValue(wanted, out var known))
        {
            _busy = true;
            Write();
            try
            {
                // The ones that fit the song first.
                known = _asked[wanted] = await CanvasMatching.SearchAsync(wanted, _song, Model.Canvases.SearchAsync, () => _isShown && wanted == Wanted);
            }
            catch (Exception e)
            {
                _problem = AppModel.Describe(e);
            }
            _busy = false;
        }
        _found = known ?? [];
        Write();
    }

    protected override void Fill(Stack into)
    {
        (_query.Parent as Panel)?.Children.Remove(_query);
        into.Children.Add(_query);
        var words = Ui.Row(8, [.. Words.Select(word => (Control)new Press
        {
            Shrink = 0.94, OnTap = () => { Haptics.Selection(); _word = _word == word ? null : word; Search(); },
            Child = Ui.Rounded(Ui.Text(word, Style.Subheadline, _word == word ? Look.OnAccent : Look.Label, FontWeight.SemiBold).Center(), _word == word ? Look.Accent : Look.Fill, 17, new Thickness(16, 0)).Frame(height: 34),
        }.Named(word))]);
        into.Children.Add(words.Pad(0, 12, 0, 8));
        into.Children.Add(Ui.Text(L.T("Adds a word to the search: AMV and Edit find fan-made clips, MV the official music video, Live a concert."), Style.Footnote, Look.Secondary, lines: 4).Pad(4, 0, 4, 18));
        Forms.Section(into, null, null, _busy ? [new Spinner { Width = 24, Height = 24, Foreground = Look.Secondary }.Center().Pad(0, 18, 0, 18)]
            : _problem is not null ? [Forms.Words(_problem)]
            : _found is null or { Count: 0 } ? [Forms.Words(L.T("No videos found"))]
            : [.. _found.Select(Row)]);
    }

    private Control Row(Track video)
    {
        var picture = new ArtworkView(video.Artwork) { CornerRadius = 8, Width = 96, Height = 54 };
        var official = video.Extra.GetValueOrDefault("musicVideoType") == CanvasMatching.Official
            ? Ui.Rounded(Ui.Text(L.T("Official"), Style.Caption2, Look.Accent, FontWeight.Bold), Look.Solid(Look.Accent.Color.Fade(0.16)), 7, new Thickness(6, 2)) : null;
        var detail = string.Join(" · ", new[] { video.Duration is { } d ? Ui.Clock(d) : "", video.ArtistLine }.Where(s => s.Length > 0));
        return new RowPress
        {
            OnTap = () => Edit(video), MinHeight = 74,
            Child = Ui.Row(12, picture, Ui.Column(4, Ui.Text(video.Title, Style.Subheadline, weight: FontWeight.Medium, lines: 2), Ui.Row(6, official, Ui.Text(detail, Style.Footnote, Look.Secondary)))
                .Do(c => c.VerticalAlignment = VerticalAlignment.Center).Grow(), Ui.Icon("chevron.right", 14, Look.Tertiary)).Pad(12, 10, 16, 10),
        }.Named(video.Title);
    }

    private void Edit(Track video)
    {
        _editor?.Close();
        _editor = new CanvasEditor(_song, video, Close);
        Open(video.Title, _editor.Fill);
    }

    public override bool GoBack()
    {
        _editor?.Close();
        _editor = null;
        return base.GoBack();
    }
}

/// <summary>Picks the stretch of one video: it loops in a portrait frame as it will behind Now Playing, the strip below shows
/// the whole video with a frame to drag.</summary>
internal sealed class CanvasEditor
{
    private static AppModel Model => AppModel.Current;
    private static ICanvasScreen Screen => Platform.Current.CanvasScreen!;

    private readonly Track _song;
    private readonly Action _done;
    private readonly CancellationTokenSource _work = new();
    private readonly CanvasHole _hole = new() { IsShaded = false };
    private readonly Spinner _busy = new() { Width = 28, Height = 28, Foreground = Brushes.White };
    private readonly Border _hint;
    private readonly Border _frame;
    private readonly FilmStrip _strip;
    private readonly TextBlock _range = Ui.Text("", Style.Subheadline, Look.Secondary), _length = Ui.Text("", Style.Subheadline), _message = Ui.Text("", Style.Footnote, Look.Secondary, lines: 4);
    private readonly DispatcherTimer _follow;
    private readonly Press _shorter, _longer;
    private readonly (Control View, Press Button, TextBlock Text, TextBlock Note) _use;
    private CanvasSource? _source;
    private CanvasLetterbox.Box? _bars;
    private double _start, _seconds = YouTubeMusicProvider.CanvasLength, _pan;
    private Rect? _placed;
    private bool _isClosed, _opened;
    private (double X, double Pan)? _drag;

    public CanvasEditor(Track song, Track video, Action done)
    {
        (_song, _done) = (song, done);
        _hint = Ui.Rounded(Ui.Text(L.T("Drag sideways to move the picture"), Style.Caption2, Brushes.White), Look.Solid(Colors.Black.Fade(0.55)), 12, new Thickness(10, 5)).At(HorizontalAlignment.Center, VerticalAlignment.Bottom);
        _hint.Margin = new Thickness(8, 0, 8, 10);
        _hint.IsVisible = _hint.IsHitTestVisible = false;
        var tall = Math.Clamp(Shell.Current.Bounds.Height - 430, 260, 420);
        _frame = new Border
        {
            Width = tall * 9 / 16, Height = tall, CornerRadius = new CornerRadius(16), ClipToBounds = true, Background = Brushes.Black, HorizontalAlignment = HorizontalAlignment.Center,
            Child = Ui.Layers(_hole, _busy.Center(), _hint),
        }.Named(L.T("Canvas preview"));
        _frame.PointerPressed += (_, e) => { if (CanPan) { _drag = (e.GetPosition(_frame).X, _pan); e.Pointer.Capture(_frame); e.Handled = true; } };
        _frame.PointerMoved += (_, e) =>
        {
            if (_drag is not { } from) return;
            // This far the picture goes past each side of the frame.
            var reach = Math.Max(1, (_frame.Height * Aspect - _frame.Width) / 2);
            _pan = Math.Clamp(from.Pan - (e.GetPosition(_frame).X - from.X) / reach, -1, 1);
            Place(true);
        };
        _frame.PointerReleased += (_, _) => _drag = null;
        _frame.PointerCaptureLost += (_, _) => _drag = null;
        _strip = new FilmStrip { Moved = (start, rough) => { _start = start; Say(); Screen.Loop(_start, _seconds, rough); } };
        _strip.Named(L.T("Canvas start"));
        _shorter = Ui.IconButton("minus.circle", 24, () => Lengthen(-1), Look.Accent, name: "−1 s");
        _longer = Ui.IconButton("plus.circle", 24, () => Lengthen(1), Look.Accent, name: "+1 s");
        _use = Forms.BigButton(L.T("Use as Canvas"), Use);
        _use.Button.IsEnabled = false;
        // Where the frame is, the video has to be: also while the page scrolls or the sheet is dragged.
        _follow = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => Place(false));
        Say();
        Load(video);
    }

    private double Aspect => _opened && Screen.Picture is { Width: > 0, Height: > 0 } size ? size.Width / size.Height : 16.0 / 9;
    /// <summary>A slice of a wide picture can move; an upright one fills the frame as it is.</summary>
    private bool CanPan => _hole.Open > 0 && Aspect > 9.0 / 16 + 0.02;

    public void Fill(Stack into)
    {
        foreach (var kept in new Control[] { _frame, _strip, _range, _length, _shorter, _longer, _message, _use.View }) (kept.Parent as Panel)?.Children.Remove(kept);
        into.Children.Add(_frame);
        into.Children.Add(new Border { Height = 18 });
        into.Children.Add(_strip);
        into.Children.Add(Ui.Row(2, _range.Grow(), _length, _shorter, _longer).Pad(4, 4, 0, 0));
        into.Children.Add(_message);
        into.Children.Add(_use.View);
    }

    private async void Load(Track video)
    {
        try
        {
            var source = await Model.Canvases.SourceAsync(video.ProviderID, _work.Token);
            if (_isClosed) return;
            // Where the listener left it, when this is the video chosen before; else where the automatic Canvas starts.
            if (Model.Canvases.Choice(_song) is CanvasChoice.Video chosen && chosen.Id == source.VideoId) (_start, _seconds, _pan) = (chosen.Start, chosen.Length, chosen.Pan);
            else
            {
                _seconds = Math.Min(_seconds, Math.Max(1, source.Length));
                _start = Math.Max(0, Math.Min(source.Length * 0.35, source.Length - _seconds - 5));
            }
            _source = source;
            (_strip.Total, _strip.Length, _strip.Start) = (source.Length, _seconds, _start);
            Say();
            Shell.Current.NowPlaying.Canvas.IsLent = true;
            _opened = true;
            Screen.Open(source.PreviewUrl, source.UserAgent, 0, null, () =>
            {
                if (_isClosed) return;
                _busy.IsVisible = false;
                _hole.Open = 1;
                _hint.IsVisible = CanPan;
                Place(true);
            }, why => Fail(L.T("Couldn't load this video") + $" ({why})"));
            Screen.Loop(_start, _seconds, false);
            Screen.Play(true);
            _follow.Start();
            _use.Button.IsEnabled = true;
            if (source.PreviewUrl.IsFile)
            {
                _bars = await Model.Canvases.BarsAsync(source.PreviewUrl.LocalPath, _work.Token);
                Place(true);
            }
            if (source.Storyboard is { } board) await _strip.LoadAsync(board, _work.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Log.Info($"canvas: the editor couldn't load {video.ProviderID} ({e.GetType().Name}: {e.Message})");
            Fail(L.T("Couldn't load this video") + ": " + AppModel.Describe(e));
        }
    }

    private void Fail(string text)
    {
        _busy.IsVisible = false;
        _message.Text = text;
    }

    private void Lengthen(int by)
    {
        if (_source is not { } source) return;
        Haptics.Selection();
        _seconds = Math.Clamp(Math.Round(_seconds) + by, 5, 15);
        _start = Math.Min(_start, Math.Max(0, source.Length - _seconds));
        (_strip.Length, _strip.Start) = (_seconds, _start);
        Say();
        Screen.Loop(_start, _seconds, false);
    }

    private void Say()
    {
        _range.Text = $"{Ui.Clock(_start)} – {Ui.Clock(_start + _seconds)}";
        _length.Text = L.F("Length: %lld s", (int)Math.Round(_seconds));
    }

    private void Place(bool anew)
    {
        if (!_opened || _isClosed || TopLevel.GetTopLevel(_frame) is not { } top || _frame.TranslatePoint(default, top) is not { } at) return;
        var place = new Rect(at, _frame.Bounds.Size);
        if (!anew && place == _placed) return;
        _placed = place;
        Screen.Place(place, _bars, CanPan ? _pan : 0);
    }

    private async void Use()
    {
        if (_source is not { } source || !_use.Button.IsEnabled) return;
        _use.Button.IsEnabled = false;
        (_busy.IsVisible, _message.Text) = (true, "");
        try
        {
            await Model.Canvases.UseAsync(new CanvasChoice.Video(source.VideoId, Math.Round(_start * 10) / 10, _seconds, CanPan ? Math.Round(_pan * 100) / 100 : 0), source, _song);
            if (!_isClosed) _done();
        }
        catch (Exception e)
        {
            Log.Info($"canvas: cutting the chosen Canvas failed: {e.Message}");
            _use.Button.IsEnabled = true;
            Fail(L.F("Couldn't cut the Canvas: %@", AppModel.Describe(e)));
        }
    }

    /// <summary>The player gets its screen back.</summary>
    public void Close()
    {
        if (_isClosed) return;
        _isClosed = true;
        _work.Cancel();
        _follow.Stop();
        _hole.Open = 0;
        if (!_opened) return;
        Screen.Close();
        Shell.Current.NowPlaying.Canvas.IsLent = false;
    }
}

/// <summary>A video's pictures in a row, with a frame around the chosen stretch.</summary>
internal sealed class FilmStrip : Control
{
    private const int Count = 10;
    private readonly (Bitmap Sheet, Rect Cell)?[] _pictures = new (Bitmap, Rect)?[Count];
    private double _start;
    private (double X, double Start)? _drag;
    private bool _moves;

    public FilmStrip()
    {
        Height = 54;
        ClipToBounds = true;
        PointerPressed += (_, e) =>
        {
            if (Total <= 0) return;
            var x = e.GetPosition(this).X;
            var touched = x / Math.Max(1, Bounds.Width) * Total;
            (_drag, _moves) = ((x, touched >= Start && touched <= Start + Length ? Start : touched - Length / 2), false);
        };
        PointerMoved += (_, e) =>
        {
            if (_drag is not { } from) return;
            var x = e.GetPosition(this).X;
            if (!_moves && Math.Abs(x - from.X) < 6) return;
            if (!_moves) { _moves = true; e.Pointer.Capture(this); }
            Go(from.Start + (x - from.X) / Math.Max(1, Bounds.Width) * Total, true);
            e.Handled = true;
        };
        PointerReleased += (_, _) =>
        {
            if (_drag is not { } from) return;
            _drag = null;
            Go(_moves ? Start : from.Start, false);
        };
        PointerCaptureLost += (_, _) =>
        {
            if (_drag is null) return;
            _drag = null;
            if (_moves) Go(Start, false);
        };
    }

    public double Total { get; set; }
    public double Length { get; set { field = value; InvalidateVisual(); } }
    public double Start { get => _start; set { _start = value; InvalidateVisual(); } }
    /// <summary>A new start; true while the finger still drags.</summary>
    public Action<double, bool>? Moved { get; init; }

    private void Go(double start, bool rough)
    {
        Start = Math.Round(Math.Clamp(start, 0, Math.Max(0, Total - Length)) * 10) / 10;
        Moved?.Invoke(Start, rough);
    }

    public async Task LoadAsync(CanvasStoryboard board, CancellationToken ct)
    {
        var sheets = new Dictionary<int, Bitmap?>();
        for (var i = 0; i < Count; i++)
        {
            var (sheet, x, y, w, h) = board.Cell(Total * (i + 0.5) / Count);
            if (!sheets.TryGetValue(sheet, out var picture))
            {
                try
                {
                    picture = sheet < board.Sheets.Count ? new Bitmap(new MemoryStream(await CanvasCenter.SheetAsync(board.Sheets[sheet], ct))) : null;
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    Log.Info($"canvas: no filmstrip ({e.Message})");
                }
                sheets[sheet] = picture;
            }
            if (picture is null || x + w > picture.PixelSize.Width || y + h > picture.PixelSize.Height) continue;
            _pictures[i] = (picture, new Rect(x, y, w, h));
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        var (wide, tall) = (Bounds.Width, Bounds.Height);
        var whole = new Rect(0, 4, wide, tall - 8);
        using (context.PushClip(new RoundedRect(whole, 8)))
        {
            context.FillRectangle(Look.Fill, whole);
            var each = wide / Count;
            for (var i = 0; i < Count; i++)
            {
                if (_pictures[i] is not { } picture) continue;
                // As much of its middle as fits the cell's shape.
                var cell = picture.Cell;
                var across = Math.Min(cell.Width, cell.Height * each / whole.Height);
                context.DrawImage(picture.Sheet, new Rect(cell.Center.X - across / 2, cell.Y, across, cell.Height), new Rect(i * each, whole.Y, each + 0.5, whole.Height));
            }
            if (Total > 0)
            {
                var (from, to) = Window();
                var dim = Look.Solid(Colors.Black.Fade(0.5));
                context.FillRectangle(dim, new Rect(0, whole.Y, from, whole.Height));
                context.FillRectangle(dim, new Rect(to, whole.Y, Math.Max(0, wide - to), whole.Height));
            }
        }
        if (Total <= 0) return;
        var (left, right) = Window();
        context.DrawRectangle(null, new Pen(Look.Accent, 3), new RoundedRect(new Rect(left + 1.5, 1.5, right - left - 3, tall - 3), 8));
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

        (double, double) Window()
        {
            var span = Math.Max(20, wide * Math.Min(1, Length / Math.Max(Length, Total)));
            var at = Math.Min(wide * Start / Math.Max(Length, Total), wide - span);
            return (at, at + span);
        }
    }
}
