namespace OpenMusic.Core;

// Port of Sources/OpenMusicCore/Contracts/PlaybackEngine.swift.

public enum PlaybackState { Idle, Loading, Playing, Paused, Buffering, Ended, Failed }

/// <summary>Events an engine reports to its owner (<see cref="PlayerController"/>).</summary>
public abstract record PlaybackEvent
{
    private protected PlaybackEvent() { }

    public sealed record StateChanged(PlaybackState State) : PlaybackEvent;
    /// <summary>Periodic progress, at least every 0.5 s while playing.</summary>
    public sealed record Time(double Current, double? Duration) : PlaybackEvent;
    /// <summary>The current item played to the end on its own.</summary>
    public sealed record Finished : PlaybackEvent
    {
        public static Finished Instance { get; } = new();
    }
    /// <summary>The song that played stopped with an error; <paramref name="IsNetwork"/>: for want of a connection.</summary>
    public sealed record Failed(string Message, bool IsNetwork = false) : PlaybackEvent;
}

/// <summary>
/// Plays tracks for one provider. Engines that can resolve a direct stream URL use the app's MediaPlayer engine with an
/// <see cref="IStreamResolver"/>; providers that can't (Spotify) supply their own.
/// <para>Threading: called on the UI thread, and must raise <see cref="OnEvent"/> on the UI thread.</para>
/// </summary>
public interface IPlaybackEngine
{
    /// <summary>Set by <see cref="PlayerController"/>.</summary>
    Action<PlaybackEvent>? OnEvent { get; set; }

    /// <summary>Load and (optionally) start a track. Throws if the track can't be resolved. Cancelled when a newer load
    /// replaces it.</summary>
    Task LoadAsync(Track track, double startAt, bool autoplay, CancellationToken ct);
    void Play();
    void Pause();
    void Stop();
    void Seek(double seconds);
    /// <summary>0…1</summary>
    float Volume { get; set; }
    double CurrentTime { get; }
    double? Duration { get; }
    /// <summary>Where the current song begins when it starts over (Repeat One): its first sound with Skip Silence, else 0.</summary>
    double StartPosition => 0;
    /// <summary>How fast the song's position moves now when that isn't the song's own tempo: a Flow transition plays the
    /// next song bent towards the last one's beat, and the song may keep a small bend after it. Null at the song's own
    /// tempo, and for engines that never bend. Read by the controller with every event (<see cref="PlayerController.HeardRate"/>).</summary>
    double? HeardRate => null;
    /// <summary>Hint for gapless playback and preloading. Engines may ignore it.</summary>
    void PrepareNext(Track? track);
    /// <summary><see cref="PrepareNext(Track?)"/>, saying whether <paramref name="track"/> is the playing song again because
    /// of Repeat One (<paramref name="repeating"/>) and not the next queue entry: the same song queued twice in a row is a
    /// next song like any other (gapless without a transition). Engines without transitions need nothing for it.</summary>
    void PrepareNext(Track? track, bool repeating) => PrepareNext(track);
    /// <summary>Repeat One may hand it the playing song as the next one (<see cref="PrepareNext(Track?, bool)"/>): with a crossfade or
    /// Flow it goes into the song's own start the way it goes into a next song (<see cref="RepeatTransition"/>); without
    /// one it ignores it and the song starts over at its end (a seek). False: the default (Repeat One prepares
    /// nothing).</summary>
    bool PreparesItself => false;
    /// <summary>The song that took over by itself at the end of the last one (a crossfade, Flow, a gapless handover) and
    /// waits for the controller's load of it to adopt it; null when none. When it is the song that just ended, Repeat One
    /// went into its own start: the controller stays on that entry and adopts the copy.</summary>
    string? HandedOffTrackId => null;
    /// <summary>Repeat One doesn't start the song over after all (it ended again at once, <see cref="RepeatTransition.EndedAtOnce"/>):
    /// a copy the engine went into by itself stops, as the song had stopped at its end. Nothing for engines that never go
    /// into a song's own start.</summary>
    void DropRepeat() { }
}

/// <summary>A resolved, directly playable stream.</summary>
public sealed record PlayableStream(Uri Url)
{
    public IReadOnlyDictionary<string, string> HttpHeaders { get; init; } = new Dictionary<string, string>();
    public DateTimeOffset? ExpiresAt { get; init; }
    /// <summary>Loudness normalization in dB if the provider reports it (YouTube <c>loudnessDb</c>).</summary>
    public double? LoudnessDb { get; init; }
    public string? MimeType { get; init; }
    public int? Bitrate { get; init; }
    /// <summary>The stream's length in seconds if the service reports it. It can differ from the catalog's when the
    /// service plays another cut of the song.</summary>
    public double? Duration { get; init; }
    /// <summary>The <see cref="Track.Id"/> of the recording in it when that isn't the track's own: a download may hold another
    /// service's copy. What is measured is kept under this.</summary>
    public string? AudioId { get; init; }
    /// <summary>In pieces (HLS) only because the song's file, or a client that may have one, couldn't be read now: the next
    /// lookup may give the file, so this says nothing lasting about downloading it. (The iPhone's downloads ask for the file
    /// themselves.)</summary>
    public bool MayComeAsFile { get; init; }

    /// <summary>It is on this device: a file, or on Android the address of one.</summary>
    public bool IsLocal => Url.IsAbsoluteUri && (Url.IsFile || Url.Scheme == "content");
}

/// <summary>Turns a track into a playable stream. Implemented by providers that use the MediaPlayer engine. Thread-safe.</summary>
public interface IStreamResolver
{
    /// <summary><paramref name="forceRefresh"/> skips any cached stream and asks the service again (recovery after a
    /// stream failed uses it, so a URL revoked before its nominal expiry isn't handed back).</summary>
    Task<PlayableStream> ResolveStreamAsync(Track track, bool forceRefresh, CancellationToken ct);
}

/// <summary>Optional engine features: loudness normalization, crossfade, output device. Engines that drive another app
/// (Spotify) don't implement it and the controller skips them.</summary>
public interface IConfigurableAudioEngine : IPlaybackEngine
{
    bool NormalizationEnabled { get; set; }
    /// <summary>Seconds to overlap the end of a track with the start of the next one. 0 disables.</summary>
    double CrossfadeDuration { get; set; }
    /// <summary>Audio endpoint id to play through, null for the system default.</summary>
    string? OutputDeviceId { get; set; }
}

/// <summary>Optional engine feature: saying that the next song (<see cref="IPlaybackEngine.PrepareNext(Track?)"/>) can't be
/// opened, while the one before it still plays (Swift: <c>PrepareReportingEngine</c>).</summary>
public interface IPrepareReportingEngine : IPlaybackEngine
{
    /// <summary>Set by <see cref="PlayerController"/>, called on its thread: opening the prepared song with this <see cref="Track.Id"/> failed. Told
    /// about every try of the song that is prepared now, never of one that isn't any more. After a failure that is final
    /// (<see cref="Support.LoadFailures.IsFinal"/>) the engine doesn't try again by itself, only after another
    /// <see cref="IPlaybackEngine.PrepareNext(Track?)"/>.</summary>
    Action<string, Exception>? OnPrepareFailed { get; set; }
}

/// <summary>Optional engine feature: reporting a song's real length as soon as its stream is resolved, before it plays.</summary>
public interface IDurationReportingEngine : IPlaybackEngine
{
    /// <summary>Set by <see cref="PlayerController"/>: the stream for the song with this <see cref="Track.Id"/> is this
    /// many seconds long.</summary>
    Action<string, double>? OnDurationResolved { get; set; }
}
