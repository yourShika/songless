using Avalonia;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Providers.YouTube;

namespace Songless.Mobile.PlayerViews;

public enum CanvasState { Off, Looking, Loading, Showing, None }

/// <summary>Now Playing's Canvas: looks for the song's loop once the player is open on the cover, shows it when its first
/// picture is there, and gives the cover back when there is none. The last song's loop stays until this one's is on screen,
/// so the cover doesn't flash between two. (The Canvas parts of NowPlayingView.swift.)</summary>
public sealed class CanvasStage
{
    private readonly AppModel _model;
    private readonly NowPlayingView _view;
    private readonly Motion _open, _cover;
    private readonly DispatcherTimer _late, _wait;
    private CancellationTokenSource? _work;
    /// <summary>The song the state is about.</summary>
    private string? _song;
    /// <summary>The song's loop, the one the screen was given last, and the one whose picture is there.</summary>
    private CanvasClip? _clip, _loaded, _shown;
    private CanvasLetterbox.Box? _bars;
    private double _pan, _lift;
    private bool _asked, _holds, _waits, _ahead, _announce;

    public CanvasStage(AppModel model, NowPlayingView view)
    {
        (_model, _view) = (model, view);
        _open = new Motion(Hole, v => { Hole.Open = v; view.ShowBehind(v < 1 || Hole.Shift != 0); });
        _cover = new Motion(Hole, _ => CoverChanged?.Invoke());
        _cover.Set(1);
        // Whatever happens to the next loop, the last one goes and the cover comes back soon: the old song's picture never
        // plays on long under the new song.
        _late = Once(TimeSpan.FromSeconds(1.5), () => { if (_shown is null || _shown != _clip) Drop(); });
        _wait = Once(TimeSpan.FromSeconds(1.5), () => { _waits = false; Show(); });
        Hole.OnPlayer(Follow, nameof(PlayerController.Current), nameof(PlayerController.IsPlaying));
        Hole.OnPlayer(LookAhead, nameof(PlayerController.CurrentTime));
        Hole.While(() => _model.Canvases.Changed += Again, () => _model.Canvases.Changed -= Again);
        Hole.While(() => { _isPrivate = _model.IsPrivateNow; _model.PrivacyChanged += PrivacyChanged; }, () => _model.PrivacyChanged -= PrivacyChanged);
    }

    private static DispatcherTimer Once(TimeSpan after, Action then)
    {
        var timer = new DispatcherTimer { Interval = after };
        timer.Tick += (_, _) => { timer.Stop(); then(); };
        return timer;
    }

    public CanvasHole Hole { get; } = new();
    public CanvasState State { get; private set; }
    public event Action? Changed;

    /// <summary>How much of the cover shows.</summary>
    public double Cover => _cover.Value;
    public event Action? CoverChanged;

    /// <summary>Canvas was turned on here: says so when this song has none.</summary>
    public void Announce() => _announce = true;

    /// <summary>The chooser has the screen for its preview.</summary>
    public bool IsLent
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (value) Rest();
            else Follow();
        }
    }

    private static ICanvasScreen? Screen => Platform.Current.CanvasScreen;
    private bool IsOpen => _view.IsShown && !_view.IsSideways && Platform.Current.IsInForeground && !IsLent;
    private bool IsHere => IsOpen && _view.Mode == PlayerMode.Artwork;

    private void Set(CanvasState state)
    {
        if (state == State) return;
        State = state;
        Changed?.Invoke();
    }

    private void Again()
    {
        _song = null;
        Follow();
    }

    private bool _isPrivate;

    /// <summary>A Private Session began or ended: the Canvas of one of the listener's files is looked at again, but for a saved
    /// loop that shows. A lookup that waits ends, and afterwards it is made up for, the next song's too.</summary>
    private void PrivacyChanged()
    {
        // Also told when only its end moved.
        if (_isPrivate == _model.IsPrivateNow) return;
        _isPrivate = !_isPrivate;
        if (_model.Following?.Track is { } next && OpenMusic.Core.Library.OwnShare.IsOwnOrFor(next)) _ahead = false;
        if (_model.Player.Current is not { } now || !OpenMusic.Core.Library.OwnShare.IsOwnOrFor(now)) return;
        if (_clip is not CanvasClip.File || State == CanvasState.None) Again();
    }

    /// <summary>The song, the player, the page or the setting changed.</summary>
    public void Follow()
    {
        if (Screen is null || _model.Player.Current is not { } track || _view.IsRemote || !_model.Canvases.IsOn)
        {
            _work?.Cancel();
            (_song, _asked) = (null, false);
            Drop();
            Set(CanvasState.Off);
            return;
        }
        var song = YouTubeMusicProvider.CanvasKey(track);
        if (song != _song)
        {
            _work?.Cancel();
            (_song, _clip, _asked, _ahead) = (song, null, false, false);
            Set(CanvasState.Looking);
            _late.Stop();
            if (_shown is not null) _late.Start();
        }
        if (!IsOpen)
        {
            // Not worth asking YouTube for.
            if (_clip is null)
            {
                _work?.Cancel();
                _asked = false;
            }
            // On its way down the sheet takes the loop along; Rest comes when it is there.
            if (_view.IsShown) Rest();
            return;
        }
        if (IsHere && !_asked) _ = LookAsync(track, song);
        else if (IsHere && _clip is not null) Load();
        if (_holds) Screen.Play(IsHere && _model.Player.IsPlaying);
        Show();
    }

    private async Task LookAsync(Track track, string song)
    {
        _asked = true;
        var work = _work = new CancellationTokenSource();
        var clip = await _model.Canvases.FindAsync(track, work.Token);
        if (work.IsCancellationRequested || song != _song) return;
        var announce = _announce;
        _announce = false;
        if (clip is null)
        {
            Set(CanvasState.None);
            if (announce) _model.Show(L.T("No Canvas for this song"), "video.slash");
            Drop();
            return;
        }
        _clip = clip;
        _pan = _model.Canvases.Choice(track) is CanvasChoice.Video { Pan: var pan } ? pan : 0;
        Set(CanvasState.Loading);
        if (IsHere) Load();
    }

    private async void Load()
    {
        if (Screen is not { } screen || _clip is not { } clip) return;
        if (_loaded == clip)
        {
            if (_shown == clip) Ready();
            return;
        }
        _loaded = clip;
        (Uri From, double Start, double? Length) loop = clip switch
        {
            CanvasClip.Stream s => (s.Url, s.Start, s.Length),
            CanvasClip.File f when CanvasStretch.Read(f.Path) is { } part => (new Uri(f.Path), part.Start, part.Length),
            CanvasClip.File f => (new Uri(f.Path), 0, null),
            _ => throw new InvalidOperationException(),
        };
        // Known before the first picture, so it doesn't jump.
        var bars = clip is CanvasClip.File file ? await _model.Canvases.BarsAsync(file.Path, CancellationToken.None) : null;
        if (_loaded != clip) return;
        if (_clip != clip || !IsOpen) { _loaded = null; return; }
        (_bars, _holds) = (bars, true);
        screen.Open(loop.From, clip is CanvasClip.Stream ? OpenMusic.Providers.YouTube.InnerTube.InnerTubeProfile.VisionOS.UserAgent : null, loop.Start, loop.Length, Ready, Failed);
        Place();
        screen.Play(_model.Player.IsPlaying);

        void Ready()
        {
            if (_loaded != clip || _clip != clip) return;
            _late.Stop();
            (_shown, _waits) = (clip, false);
            Set(CanvasState.Showing);
            Show();
        }
        void Failed(string why)
        {
            Log.Info($"canvas: the loop went away ({why})");
            if (_loaded != clip) return;
            var mine = _clip == clip;
            Drop();
            if (mine) Set(CanvasState.None);
        }
    }

    /// <summary>The next song's loop, in this one's last 30 seconds: ready when it starts. Not sooner, a song skipped early
    /// would have cost a search for nothing.</summary>
    private void LookAhead()
    {
        var player = _model.Player;
        if (_ahead || !IsHere || _song is null || player.Duration is not { } length || length <= 0 || length - player.CurrentTime > 30) return;
        _ahead = true;
        if (_model.Following?.Track is { } next) _ = _model.Canvases.FindAsync(next, CancellationToken.None);
    }

    private void Show()
    {
        var open = _shown is not null && IsHere;
        Turn(_open, open ? 1 : 0, 0.5);
        Turn(_cover, open || _waits ? 0 : 1, 0.45);

        static void Turn(Motion motion, double to, double seconds)
        {
            if (motion.Goal != to) motion.Ease(to, seconds);
        }
    }

    /// <summary>The loop fades out and its decoder goes.</summary>
    private void Drop()
    {
        _late.Stop();
        _wait.Stop();
        _waits = false;
        (_shown, _loaded) = (null, null);
        Show();
        if (!_holds) return;
        if (_open.Value <= 0) Close();
        else DispatcherTimer.RunOnce(() => { if (_loaded is null) Close(); }, TimeSpan.FromMilliseconds(520));
    }

    /// <summary>The player is down, turned sideways, or the app out of sight: the decoder goes at once.</summary>
    public void Rest()
    {
        _late.Stop();
        _wait.Stop();
        (_shown, _waits, _loaded) = (null, false, null);
        _open.Set(0);
        _cover.Set(1);
        Close();
        if (State == CanvasState.Showing) Set(CanvasState.Loading);
    }

    private void Close()
    {
        if (!_holds) return;
        _holds = false;
        Screen?.Close();
    }

    // MARK: Moving

    /// <summary>The loop goes a part of the way only: the display moves it a moment before the app's own picture, and at the
    /// same speed there would be a black edge where it ran ahead.</summary>
    private const double Along = 0.55;

    /// <summary>The sheet came this far down.</summary>
    public void Lift(double y)
    {
        _lift = y;
        Place();
    }

    /// <summary>A swipe over the cover moves the loop itself.</summary>
    public void Shift(double x)
    {
        if (Hole.Shift == x) return;
        Hole.Shift = x;
        if (!_holds) return;
        _view.ShowBehind(x != 0 || Hole.Open < 1);
        Place();
    }

    /// <summary>It was swiped away: the cover waits a moment for the next song's loop.</summary>
    public void SwipedAway()
    {
        if (_shown is null || !IsHere) return;
        _open.Set(0);
        _waits = true;
        _wait.Stop();
        _wait.Start();
        // The same song may be next again: its loop starts anew.
        (_shown, _loaded, _song) = (null, null, null);
    }

    public void Place()
    {
        if (_holds && _view.Bounds.Width > 0) Screen?.Place(new Rect(Hole.Shift * Along, _lift * Along, _view.Bounds.Width, _view.Bounds.Height), _bars, _pan);
    }
}
