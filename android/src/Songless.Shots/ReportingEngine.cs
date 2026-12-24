using Avalonia.Threading;
using OpenMusic.Core;
using Songless.Mobile.App;

/// <summary>Silent, and as the phone's engine it says when the next song can't be opened (<see cref="Broken"/>).</summary>
internal sealed class ReportingEngine : IPrepareReportingEngine
{
    /// <summary>What opening these songs ends with, by their id.</summary>
    public static Dictionary<string, Exception> Broken { get; } = new(StringComparer.Ordinal);

    private readonly SilentEngine _silent = new();
    private Track? _next;

    /// <summary>The song it was told to prepare.</summary>
    public string? Next => _next?.Id;

    public Action<string, Exception>? OnPrepareFailed { get; set; }
    public Action<PlaybackEvent>? OnEvent { get => _silent.OnEvent; set => _silent.OnEvent = value; }
    public float Volume { get => _silent.Volume; set => _silent.Volume = value; }
    public double CurrentTime => _silent.CurrentTime;
    public double? Duration => _silent.Duration;

    public Task LoadAsync(Track track, double startAt, bool autoplay, CancellationToken ct) =>
        Broken.TryGetValue(track.Id, out var why) ? Task.FromException(why) : _silent.LoadAsync(track, startAt, autoplay, ct);

    public void PrepareNext(Track? track)
    {
        _next = track;
        if (track is null || !Broken.TryGetValue(track.Id, out var why)) return;
        Dispatcher.UIThread.Post(() => { if (_next?.Id == track.Id) OnPrepareFailed?.Invoke(track.Id, why); });
    }

    public void Play() => _silent.Play();
    public void Pause() => _silent.Pause();
    public void Stop() => _silent.Stop();
    public void Seek(double seconds) => _silent.Seek(seconds);
}
