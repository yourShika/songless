using Avalonia.Threading;
using OpenMusic.Core;

namespace Songless.Mobile.App;

/// <summary>A cookie a sign-in page left in the app's web view.</summary>
public sealed record WebCookieValue(string Name, string Value);

/// <summary>What the phone does for the app. The Android head implements it; the defaults stand in for tests and
/// screenshots on a PC.</summary>
public partial class Platform
{
    public static Platform Current { get; set; } = new();

    public virtual string DataDirectory => Path.Combine(Path.GetTempPath(), "songless-mobile");
    public virtual string CacheDirectory => Path.Combine(DataDirectory, "cache");
    public virtual string DeviceName => "Pixel";
    public virtual string Version => "0.1.0";
    /// <summary>Sealed with the phone's key store. Null keeps sign-ins in memory only.</summary>
    public virtual Func<byte[], byte[]>? Seal => null;
    public virtual Func<byte[], byte[]>? Unseal => null;

    public virtual IPlaybackEngine MakeEngine(IStreamResolver streams) => new SilentEngine();
    /// <summary>Decodes songs for measuring. Null: nothing is measured.</summary>
    public virtual Audio.SongDecoder? MakeDecoder(IStreamResolver streams) => null;
    public virtual void OpenLink(Uri url) { }
    /// <summary>Opens the Spotify app on a <c>spotify:track:…</c> link, so it joins Spotify Connect. False when it isn't
    /// installed, or Songless isn't in front (Android lets an app open another only then).</summary>
    public virtual Task<bool> WakeSpotifyAsync(string link) => Task.FromResult(false);
    /// <summary>In front again, after another app was opened for a moment.</summary>
    public virtual void ComeBack() { }
    public virtual bool HasSpotify => false;
    /// <summary>Back on Home: the app steps aside; the music and where you were stay.</summary>
    public virtual void Leave() { }
    public virtual void Share(string text, string title) { }
    public virtual void Copy(string text) { }
    /// <summary>Opens a service's own sign-in page. The listener signs in there; what the page leaves goes to the
    /// provider. Nothing typed passes through Songless.</summary>
    public virtual void ShowSignIn(ProviderId id, AppModel model) { }
    public virtual Task ClearWebSignInAsync(ProviderId id) => Task.CompletedTask;
    public virtual void KeepScreenOn(bool on) { }
    /// <summary>Light or dark symbols in the status bar.</summary>
    public virtual void SetBars(bool darkPage) { }
    /// <summary>As on the iPhone, only Now Playing turns with the phone.</summary>
    public virtual void AllowLandscape(bool on) { }
    /// <summary>Where a finger from the screen's edge is for the app, not Android's way back (pixels); null: nowhere.</summary>
    public virtual void KeepFromBack(Avalonia.PixelRect? place) { }
    public virtual bool HasDynamicColors => false;
    /// <summary>The phone's "Remove animations".</summary>
    public virtual bool RemovesAnimations => false;
    /// <summary>Reads something out that came up by itself, when TalkBack is on. (Avalonia tells it nothing of that.)</summary>
    public virtual void Say(string text) { }
    /// <summary>How long a note stays: longer when the phone is set so, or TalkBack reads it out.</summary>
    public virtual double NoticeSeconds(double seconds, bool hasButton) => seconds;
    /// <summary>The phone's own panel for where the sound goes.</summary>
    public virtual void ShowOutputs() { }
    /// <summary>Opens Android's installer with a checked update.</summary>
    public virtual void InstallUpdate(string path) { }
    public virtual bool IsOnline => true;
}

/// <summary>Who keeps Android's way back off a place at the screen's edge (<see cref="Platform.KeepFromBack"/>): the last one
/// that came, and once it goes the one before again.</summary>
internal static class ScreenEdge
{
    private static readonly List<(object Owner, Avalonia.PixelRect Place)> Held = [];
    private static Avalonia.PixelRect? _now;

    public static void Keep(object owner, Avalonia.PixelRect? place)
    {
        var at = Held.FindIndex(h => h.Owner == owner);
        if (place is not { } rect) { if (at >= 0) Held.RemoveAt(at); }
        else if (at >= 0) Held[at] = (owner, rect);
        else Held.Add((owner, rect));
        Avalonia.PixelRect? next = Held.Count > 0 ? Held[^1].Place : null;
        if (next != _now) Platform.Current.KeepFromBack(_now = next);
    }
}

/// <summary>Plays nothing, at the right speed: for tests and screenshots.</summary>
public sealed class SilentEngine : IPlaybackEngine
{
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private Track? _track;
    private double _time;
    private bool _playing;

    public SilentEngine() => _tick.Tick += (_, _) =>
    {
        if (!_playing || _track is null) return;
        _time += 0.25;
        OnEvent?.Invoke(new PlaybackEvent.Time(_time, _track.Duration));
        if (_time >= (_track.Duration ?? 200))
        {
            _playing = false;
            _tick.Stop();
            OnEvent?.Invoke(PlaybackEvent.Finished.Instance);
        }
    };

    public Action<PlaybackEvent>? OnEvent { get; set; }
    public float Volume { get; set; } = 1;
    public double CurrentTime => _time;
    public double? Duration => _track?.Duration;

    public Task LoadAsync(Track track, double startAt, bool autoplay, CancellationToken ct)
    {
        (_track, _time) = (track, startAt);
        OnEvent?.Invoke(new PlaybackEvent.Time(_time, track.Duration));
        if (autoplay) Play();
        else OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Paused));
        return Task.CompletedTask;
    }

    public void Play()
    {
        _playing = true;
        _tick.Start();
        OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Playing));
    }

    public void Pause()
    {
        _playing = false;
        _tick.Stop();
        OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Paused));
    }

    public void Stop()
    {
        _playing = false;
        _tick.Stop();
        OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Idle));
    }

    public void Seek(double seconds)
    {
        _time = seconds;
        OnEvent?.Invoke(new PlaybackEvent.Time(_time, _track?.Duration));
    }

    public void PrepareNext(Track? track) { }
}
