namespace OpenMusic.Core;

/// <summary>Optional engine feature: a song's own tempo, its own start and end, and the soft Next. Engines that drive another
/// app (Spotify) don't implement it: the tempo isn't offered there, and the controller keeps to the start and end itself.
/// Port of SongAdjustingEngine in Sources/OpenMusicCore/Playback/SongAdjustments.swift.</summary>
public interface ISongAdjustingEngine : IPlaybackEngine
{
    /// <summary>Set by <see cref="PlayerController"/>: what the listener set for a song (<see cref="SongAdjustment.None"/>: it
    /// plays as it always did). Asked whenever the engine needs it, so it has to be quick.</summary>
    Func<Track, SongAdjustment>? Adjustment { get; set; }

    /// <summary>The pitch can go with the tempo (else it always stays).</summary>
    bool CanFollowPitch { get; }

    /// <summary>What <see cref="Adjustment"/> says about the song playing now or the next one changed.</summary>
    void AdjustmentsChanged();

    /// <summary>The soft Next is on: the next song is opened as soon as this one has settled (with the link
    /// <see cref="IPlaybackEngine.PrepareNext"/> already looked up, so the service isn't asked anything more).</summary>
    bool KeepsNextReady { get; set; }

    /// <summary>Next was chosen: <paramref name="next"/> fades in while the current song fades out, when it is open and can
    /// start at once. The controller's load of it then adopts what plays, as after a crossfade;
    /// <see cref="PlaybackEvent.Finished"/> isn't raised. False: nothing happened, Next works as ever.</summary>
    bool BlendInto(Track next, double seconds);
}
