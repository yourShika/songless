using OpenMusic.Core;
using OpenMusic.Core.Support;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace OpenMusic.App.Services;

/// <summary>
/// Plays a 15-second snippet of a song, from about 30 % in, so a match can be checked by ear (iOS <c>PreviewPlayer</c>).
/// A player of its own, fed by the app's stream resolvers: the queue and the media flyout don't notice. The main player
/// is paused meanwhile and goes on after the last preview, if it was playing. A Spotify song previews from its YouTube
/// Music match, as Spotify's audio plays only in its own app. UI thread only.
/// </summary>
public sealed class PreviewPlayer
{
    public const double Length = 15;

    private static AppServices S => App.Services;
    private CancellationTokenSource? _run;
    private bool _pausedMain;
    /// <summary>Counts up when a planned resume no longer counts.</summary>
    private int _resume;
    private bool _watching, _mainPlays;
    private readonly HashSet<string> _failed = [];

    /// <summary>The song previewing now, or loading.</summary>
    public string? Active { get; private set; }
    public bool IsLoading { get; private set; }

    public bool HasFailed(Track track) => _failed.Contains(track.Id);

    public event Action? Changed;

    public static string Label(Track track) =>
        Strings.T(track.Provider == ProviderId.Spotify && !S.Streams.Handles(ProviderId.Spotify) ? "Preview from YouTube Music" : "Preview");

    public void Toggle(Track track)
    {
        if (Active == track.Id) Stop();
        else _ = PlayAsync(track);
    }

    public void Stop() => _run?.Cancel();

    /// <summary>The music comes back only with <see cref="Close"/>, not after each snippet (the Recap plays one after
    /// another).</summary>
    public bool HoldsMain { get; set; }

    /// <summary>Plays <paramref name="track"/>'s snippet unless it plays already.</summary>
    public void Play(Track track)
    {
        if (Active != track.Id) _ = PlayAsync(track);
    }

    /// <summary>Stops, and gives the music back now if a snippet paused it.</summary>
    public void Close()
    {
        Stop();
        _resume++;
        if (!_pausedMain) return;
        _pausedMain = false;
        Watch(false);
        if (!S.Player.IsPlaying) S.Player.Resume();
    }

    private async Task PlayAsync(Track track)
    {
        _run?.Cancel();
        using var run = new CancellationTokenSource();
        _run = run;
        Active = track.Id;
        IsLoading = true;
        _failed.Remove(track.Id);
        if (S.Player.IsPlaying)
        {
            S.Player.Pause();
            _pausedMain = true;
        }
        _resume++;
        Watch(true);
        Changed?.Invoke();
        MediaPlayer? player = null;
        MediaSource? source = null;
        try
        {
            var play = track;
            if (track.Provider == ProviderId.Spotify && !S.Streams.Handles(ProviderId.Spotify))
                play = (S.YouTube is { } youtube ? await youtube.MatchSongAsync(track) : null) ?? throw ProviderException.Unplayable("no YouTube Music copy of this song was found");
            run.Token.ThrowIfCancellationRequested();
            var stream = await S.Streams.ResolveStreamAsync(play, false, run.Token);
            source = await MediaPlaybackEngine.CreateSourceAsync(stream, run.Token);
            player = new MediaPlayer { AutoPlay = false, AudioCategory = MediaPlayerAudioCategory.Media, Volume = 0, IsMuted = AppOptions.Silent };
            player.CommandManager.IsEnabled = false;
            player.AudioDevice = await OutputDevices.FindAsync(S.Settings.Values.OutputDevice);
            await OpenAsync(player, source, run.Token);
            var length = player.PlaybackSession.NaturalDuration.TotalSeconds is > 1 and var d ? d : play.Duration ?? 60;
            player.PlaybackSession.Position = TimeSpan.FromSeconds(Math.Max(0, Math.Min(length * 0.3, length - Length - 2)));
            player.Play();
            IsLoading = false;
            Changed?.Invoke();
            await RampAsync(player, S.Engine.Volume, 0.4, run.Token);
            await Task.Delay(TimeSpan.FromSeconds(Length - 1), run.Token);
            await RampAsync(player, 0, 0.6, run.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            Log.Info($"convert: no preview ({Log.Redact(e.Message)})");
            _failed.Add(track.Id);
        }
        finally
        {
            if (player is not null)
            {
                player.Pause();
                player.Source = null;
                player.Dispose();
            }
            source?.Dispose();
            // Another preview may have taken over meanwhile.
            if (ReferenceEquals(_run, run))
            {
                _run = null;
                Active = null;
                IsLoading = false;
                Changed?.Invoke();
                if (_pausedMain && !HoldsMain) _ = ResumeMainAsync();
                else if (!_pausedMain) Watch(false);
            }
        }
    }

    /// <summary>The music goes on a moment after the last preview, unless another one starts.</summary>
    private async Task ResumeMainAsync()
    {
        var mine = ++_resume;
        await Task.Delay(1500);
        if (mine != _resume || Active is not null || !_pausedMain) return;
        _pausedMain = false;
        Watch(false);
        if (!S.Player.IsPlaying) S.Player.Resume();
    }

    /// <summary>Follows the main player while a preview plays or the music waits for its end.</summary>
    private void Watch(bool on)
    {
        if (on == _watching) return;
        _watching = on;
        _mainPlays = S.Player.IsPlaying;
        if (on) S.Player.PropertyChanged += OnMainChanged;
        else S.Player.PropertyChanged -= OnMainChanged;
    }

    /// <summary>The listener started the music meanwhile: the preview gives way, and what the music does from here on is
    /// theirs. The pause above may still be on its way, so only a start after a stop counts.</summary>
    private void OnMainChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(S.Player.IsPlaying)) return;
        var started = S.Player.IsPlaying && !_mainPlays;
        _mainPlays = S.Player.IsPlaying;
        if (!started) return;
        _pausedMain = false;
        if (Active is null) Watch(false);
        else Stop();
    }

    private static async Task OpenAsync(MediaPlayer player, MediaSource source, CancellationToken ct)
    {
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.MediaOpened += (_, _) => opened.TrySetResult();
        player.MediaFailed += (_, e) => opened.TrySetException(new InvalidOperationException(e.ErrorMessage));
        player.Source = new MediaPlaybackItem(source);
        await opened.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
    }

    private static async Task RampAsync(MediaPlayer player, double to, double seconds, CancellationToken ct)
    {
        const int steps = 12;
        var from = player.Volume;
        for (var i = 1; i <= steps; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds / steps), ct);
            player.Volume = from + (to - from) * i / steps;
        }
    }
}
