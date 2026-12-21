using Android.Content;
using Android.Graphics;
using Android.Media;
using Android.Views;
using Android.Widget;
using AndroidX.Media3.Common;
using AndroidX.Media3.DataSource;
using AndroidX.Media3.ExoPlayer;
using AndroidX.Media3.ExoPlayer.Source;
using Avalonia.Threading;
using OpenMusic.Core;
using Songless.Mobile.App;
using MediaItem = AndroidX.Media3.Common.MediaItem;
using Rect = Avalonia.Rect;
using Size = Avalonia.Size;

namespace Songless.Droid.Playback;

/// <summary><see cref="ICanvasScreen"/>: a video surface of its own under the one Avalonia draws on. The phone's display
/// hardware lays the two over each other, so the app doesn't draw a single frame for the video. A player of its own, muted,
/// that asks for nothing: the music's player goes on as if it weren't there. A saved loop has two of each: before a turn
/// ends, the next one starts and comes up over it, so there is no cut and no hitch.</summary>
internal sealed class CanvasScreen : ICanvasScreen
{
    private const int Ready = 3, Ended = 4; // Player.STATE_*

    private readonly Context _context;
    private readonly DispatcherTimer _watch;
    private MainActivity? _activity;
    private Turn? _front, _back;
    /// <summary>The loop to take turns at; null for one that repeats by itself.</summary>
    private Func<MediaItem>? _turns;
    private const double Fade = 0.6;
    private int _turn;
    private Action? _ready;
    private Action<string>? _failed;
    private (double Start, double Length)? _loop;
    private (Rect View, CanvasLetterbox.Box? Bars, double Pan)? _place;
    private bool _plays;
    private long _last;
    private int _still;

    public CanvasScreen(Context context)
    {
        _context = context;
        _watch = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => Watch());
        _watch.Stop();
    }

    /// <summary>Puts Avalonia's surface over where the video's will be. Only before the window is there, so always, and at
    /// once; without a video nothing changes.</summary>
    public static void Prepare(ViewGroup content)
    {
        if (Find(content) is { } surface) surface.SetZOrderMediaOverlay(true);
        else Log.Info("canvas: Avalonia's surface isn't there");

        static SurfaceView? Find(View? view)
        {
            if (view is SurfaceView surface) return surface;
            if (view is not ViewGroup group) return null;
            for (var i = 0; i < group.ChildCount; i++)
                if (Find(group.GetChildAt(i)) is { } found) return found;
            return null;
        }
    }

    public Size Picture { get; private set; }

    public void Open(System.Uri video, string? userAgent, double start, double? length, Action ready, Action<string> failed)
    {
        var turn = ++_turn;
        if (View() is null) { failed("no window"); return; }
        (_ready, _failed, _loop, _last, _still) = (() => { if (turn == _turn) ready(); }, why => { if (turn == _turn) failed(why); }, null, -1, 0);
        MediaItem Item()
        {
            using var builder = new MediaItem.Builder().SetUri(Android.Net.Uri.Parse(video.AbsoluteUri))!;
            if (length is { } seconds)
            {
                using var part = new MediaItem.ClippingConfiguration.Builder().SetStartPositionMs((long)(start * 1000))!.SetEndPositionMs((long)((start + seconds) * 1000))!;
                builder.SetClippingConfiguration(part.Build());
            }
            return builder.Build()!;
        }
        StopBack();
        // A streamed one would be loaded twice, and below Android 10 a video can't be let through.
        _turns = video.IsFile && OperatingSystem.IsAndroidVersionAtLeast(29) ? Item : null;
        var front = _front!;
        front.IsDrawn = false;
        var player = front.Player ??= Make(front);
        var http = new DefaultHttpDataSource.Factory();
        if (!string.IsNullOrEmpty(userAgent)) http.SetUserAgent(userAgent);
        using var source = new DefaultMediaSourceFactory(new DefaultDataSource.Factory(_context, http)).CreateMediaSource(Item())!;
        player.SetMediaSource(source);
        player.Prepare();
        _watch.Start();
    }

    /// <summary>One video surface and its player.</summary>
    private sealed class Turn : Java.Lang.Object, ISurfaceHolderCallback
    {
        private static int _born;
        private float _alpha = 1;

        public Turn(MainActivity activity)
        {
            View = new SurfaceView(activity);
            View.Holder!.AddCallback(this);
            activity.FindViewById<ViewGroup>(Android.Resource.Id.Content)!.AddView(View, 0, new FrameLayout.LayoutParams(16, 9, GravityFlags.Top | GravityFlags.Left));
        }

        public SurfaceView View { get; }
        public IExoPlayer? Player { get; set; }
        /// <summary>Its first picture is there.</summary>
        public bool IsDrawn { get; set; }
        /// <summary>Of two surfaces at the same depth the display has the younger one in front.</summary>
        public int Born { get; private set; }
        /// <summary>Runs once the surface is there.</summary>
        public Action? Waiting { get; set; }
        public bool HasSurface => View.Holder?.Surface is { IsValid: true };

        /// <summary>The display hardware mixes it with the other one; the app's own picture has no part in that (the view's
        /// alpha would show the window's black through).</summary>
        public void Show(float alpha)
        {
            _alpha = alpha;
            if (!OperatingSystem.IsAndroidVersionAtLeast(29) || View.SurfaceControl is not { IsValid: true } surface) return;
            using var change = new SurfaceControl.Transaction();
            change.SetAlpha(surface, alpha)!.Apply();
        }

        public void SurfaceCreated(ISurfaceHolder holder)
        {
            Born = ++_born;
            Show(_alpha);
            var then = Waiting;
            Waiting = null;
            then?.Invoke();
        }

        /// <summary>A new size may come with the view's own alpha.</summary>
        public void SurfaceChanged(ISurfaceHolder holder, [Android.Runtime.GeneratedEnum] Android.Graphics.Format format, int width, int height) => Show(_alpha);

        public void SurfaceDestroyed(ISurfaceHolder holder) { }

        /// <summary>The decoder is the phone's, and it has few of them.</summary>
        public void Stop()
        {
            Player?.Release();
            (Player, IsDrawn, Waiting) = (null, false, null);
            View.Visibility = ViewStates.Gone;
        }
    }

    // MARK: Turns

    /// <summary>The other player gets the loop once the first picture is on screen: songs skipped through need only one.</summary>
    private void PrepareBack()
    {
        if (_turns is not { } item || _back?.Player is not null || _back?.Waiting is not null || _activity is not { } activity) return;
        var back = _back ??= new Turn(activity);
        back.Show(0);
        back.Waiting = () =>
        {
            if (back != _back || _turns != item) return;
            var player = back.Player = Make(back);
            player.SetMediaItem(item());
            player.Prepare();
        };
        back.View.Visibility = ViewStates.Visible;
        Lay();
        if (back.HasSurface) back.SurfaceCreated(back.View.Holder!);
    }

    private void StopBack()
    {
        _fading?.Stop();
        _fading = null;
        _back?.Stop();
        _front?.Show(1);
    }

    private DispatcherTimer? _fading;

    /// <summary>The other one starts and comes up over this one, which then waits at its start.</summary>
    private void NextTurn()
    {
        if (_fading is not null || _front is not { } old || _back is not { IsDrawn: true, Player: { } player } next) return;
        (_front, _back) = (next, old);
        player.PlayWhenReady = _plays;
        (_last, _still) = (-1, 0);
        var over = next.Born > old.Born;
        // The younger surface is in front: it comes up, or goes and shows the one behind.
        if (!over) next.Show(1);
        var since = System.Diagnostics.Stopwatch.StartNew();
        _fading = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) =>
        {
            var part = (float)Math.Min(1, since.Elapsed.TotalSeconds / Fade);
            if (over) next.Show(part);
            else old.Show(1 - part);
            if (part < 1) return;
            _fading?.Stop();
            _fading = null;
            old.Show(0);
            if (old.Player is not { } done) return;
            done.PlayWhenReady = false;
            done.SeekTo(0);
        });
        _fading.Start();
    }

    private Turn? View()
    {
        if (MainActivity.Current is not { } activity) return null;
        if (_front is null || _activity != activity)
        {
            _activity = activity;
            StopBack();
            _back = null;
            var old = _front?.Player;
            _front = new Turn(activity) { Player = old };
            old?.SetVideoSurfaceView(_front.View);
        }
        _front.View.Visibility = ViewStates.Visible;
        return _front;
    }

    private IExoPlayer Make(Turn turn)
    {
        var player = new ExoPlayerBuilder(_context).SetWakeMode(0)!.Build()!;
        player.Volume = 0;
        // Also one that takes turns: should the other not be there in time, it starts again itself.
        player.RepeatMode = 1; // one
        // Not even decoded: a Canvas has no sound.
        player.TrackSelectionParameters = player.TrackSelectionParameters!.BuildUpon()!.SetTrackTypeDisabled(1, true)!.Build();
        player.AddListener(new Listener(this, turn));
        player.SetVideoSurfaceView(turn.View);
        player.PlayWhenReady = _plays && turn == _front;
        return player;
    }

    public void Play(bool on)
    {
        if (on == _plays) return;
        _plays = on;
        (_last, _still) = (-1, 0);
        if (_front?.Player is { } player) player.PlayWhenReady = on;
        if (!on && _back?.Player is { } other) other.PlayWhenReady = false;
    }

    public void Loop(double start, double length, bool rough)
    {
        _loop = (start, length);
        _turns = null;
        StopBack();
        Seek(rough);
    }

    private void Seek(bool rough)
    {
        if (_front?.Player is not { } player || _loop is not { } loop) return;
        player.SeekParameters = rough ? SeekParameters.ClosestSync : SeekParameters.Exact;
        player.SeekTo((long)(loop.Start * 1000));
    }

    private void Watch()
    {
        if (_front?.Player is not { } player) { _watch.Stop(); return; }
        var at = player.CurrentPosition;
        if (_loop is { } loop && player.PlaybackState is Ready or Ended && (at / 1000.0 >= loop.Start + loop.Length || player.PlaybackState == Ended)) { Seek(false); return; }
        // The timer looks every tenth of a second, so a little sooner than the fade needs.
        if (_turns is not null && _plays && player.Duration is > 2000 and var length && at >= length - (Fade + 0.15) * 1000) NextTurn();
        if (!_plays || player.PlaybackState == Ready && at != _last) { (_last, _still) = (at, 0); return; }
        // A loop that stopped moving: from its start again, and when that doesn't help it goes.
        _last = at;
        if (++_still == 40) player.SeekTo((long)((_loop?.Start ?? 0) * 1000));
        else if (_still >= 120) Fail("it stands still");
    }

    private void Fail(string why)
    {
        _still = 0;
        _failed?.Invoke(why);
    }

    public void Place(Rect view, CanvasLetterbox.Box? bars, double pan)
    {
        _place = (view, bars, pan);
        Lay();
    }

    /// <summary>The whole picture as large as it has to be to fill its place; what goes past that is hidden under the app.</summary>
    private void Lay()
    {
        if (_front is not { } front || _place is not { } place || place.View.Width <= 0 || Picture.Width <= 0) return;
        var density = _context.Resources!.DisplayMetrics!.Density;
        double wide = place.View.Width * density, tall = place.View.Height * density;
        var fill = Math.Max(wide / Picture.Width, tall / Picture.Height);
        var put = CanvasLetterbox.Place(place.Bars, Picture.Width, Picture.Height, wide, tall, place.Pan);
        int w = (int)Math.Ceiling(Picture.Width * fill * put.Scale), h = (int)Math.Ceiling(Picture.Height * fill * put.Scale);
        Put(front.View);
        if (_back is { } back) Put(back.View);

        void Put(SurfaceView surface)
        {
            if (surface.LayoutParameters is { } size && (size.Width != w || size.Height != h))
            {
                (size.Width, size.Height) = (w, h);
                surface.LayoutParameters = size;
            }
            surface.TranslationX = (float)(place.View.X * density + (wide - w) / 2 + put.X);
            surface.TranslationY = (float)(place.View.Y * density + (tall - h) / 2 + put.Y);
        }
    }

    public void Close()
    {
        _turn++;
        _watch.Stop();
        (_ready, _failed, _loop, _place, _turns, _plays) = (null, null, null, null, null, false);
        Picture = default;
        StopBack();
        _front?.Stop();
    }

    private sealed class Listener(CanvasScreen screen, Turn turn) : Java.Lang.Object, IPlayerListener
    {
        public void OnRenderedFirstFrame()
        {
            var first = !turn.IsDrawn;
            turn.IsDrawn = true;
            if (turn != screen._front || !first) return;
            screen._ready?.Invoke();
            screen.PrepareBack();
        }

        public void OnPlayerError(PlaybackException? error)
        {
            if (turn == screen._front)
            {
                screen.Fail(error?.ErrorCodeName ?? "?");
                return;
            }
            // No second decoder free, perhaps: the loop on screen goes on by itself.
            Log.Info($"canvas: no second player for the loop ({error?.ErrorCodeName})");
            screen._turns = null;
            screen.StopBack();
        }

        public void OnVideoSizeChanged(VideoSize? size)
        {
            if (turn != screen._front || size is not { Width: > 0, Height: > 0 }) return;
            screen.Picture = new Size(size.Width * size.PixelWidthHeightRatio, size.Height);
            screen.Lay();
        }
    }

    // MARK: Looking into a file

    public static Task<IReadOnlyList<VideoFrame>> FramesAsync(string path, Func<double, IReadOnlyList<double>> at, Func<int, int, (int Width, int Height)> size, CancellationToken ct) => Task.Run<IReadOnlyList<VideoFrame>>(() =>
    {
        using var file = new MediaMetadataRetriever();
        file.SetDataSource(path);
        int Fact(MetadataKey key) => int.TryParse(file.ExtractMetadata(key), out var n) ? n : 0;
        var (w, h) = size(Fact(MetadataKey.VideoWidth), Fact(MetadataKey.VideoHeight));
        var frames = new List<VideoFrame>();
        foreach (var second in at(Fact(MetadataKey.Duration) / 1000.0))
        {
            ct.ThrowIfCancellationRequested();
            using var picture = file.GetScaledFrameAtTime((long)(second * 1_000_000), Option.Closest, w, h);
            if (picture is null) continue;
            // It keeps the video's shape within that size; what is compared has to be of one size.
            using var fits = picture.Width == w && picture.Height == h ? null : Bitmap.CreateScaledBitmap(picture, w, h, true);
            var pixels = new int[w * h];
            (fits ?? picture).GetPixels(pixels, 0, w, 0, 0, w, h);
            frames.Add(new VideoFrame(Array.ConvertAll(pixels, p => (byte)(((p >> 16 & 255) * 299 + (p >> 8 & 255) * 587 + (p & 255) * 114) / 1000)), w, h,
                Array.ConvertAll(pixels, p => (byte)Math.Max(p >> 16 & 255, Math.Max(p >> 8 & 255, p & 255)))));
        }
        return frames;
    }, ct);
}
