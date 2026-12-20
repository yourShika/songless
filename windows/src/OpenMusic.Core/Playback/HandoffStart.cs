namespace OpenMusic.Core;

/// <summary>
/// A song another device sent with the hub's <c>playTrack</c>, from the moment it was loaded until it plays: the answer to
/// the hub waits for that, so a transfer pauses the other device only once this one really took over, and a song that
/// can't play here leaves it playing (hub/PROTOCOL.md section 8: <c>ok</c> "once it plays, or is cued"). Windows and Android
/// wait the same way; the iPhone's <c>HubSession.playTrack</c> does it in Swift.
/// </summary>
public static class HandoffStart
{
    /// <summary>How the song got on.</summary>
    public enum Outcome
    {
        /// <summary>It plays (and was moved to where the other device is now, when loading took a moment).</summary>
        Playing,
        /// <summary>It stands ready, paused (a <c>playTrack</c> with <c>play: false</c>).</summary>
        Cued,
        /// <summary>It couldn't play.</summary>
        Failed,
        /// <summary>It couldn't play and the next song took its turn.</summary>
        MovedOn,
        /// <summary>The listener picked another song here meanwhile.</summary>
        OtherPicked,
        /// <summary>No internet: it waits for the connection.</summary>
        NoConnection,
        /// <summary>Still loading when the time was up; it will most likely play.</summary>
        StillLoading,
    }

    /// <summary>Under the hub's 20 s, so the answer always comes in time.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    /// <summary>Waits until the entry <paramref name="asked"/> plays (or, without <paramref name="play"/>, stands ready),
    /// fails or is no longer the current one. <paramref name="startAt"/> is where the song should be now
    /// (<c>HubClient.StartPositionMs</c>); with <paramref name="catchUp"/> (a moved song: the command had a
    /// <c>positionAt</c>) the player goes there once it plays, if it's more than 1.5 s off. <paramref name="failedMeanwhile"/>
    /// tells whether the player reported a song that couldn't load since it was asked (its <c>OnLoadFailure</c>).</summary>
    public static async Task<Outcome> WaitAsync(PlayerController player, Guid asked, bool play, bool catchUp, Func<double> startAt,
        Func<bool> failedMeanwhile, TimeSpan? limit = null, CancellationToken cancellationToken = default)
    {
        var until = Environment.TickCount64 + (long)(limit ?? Limit).TotalMilliseconds;
        while (Environment.TickCount64 < until)
        {
            await Task.Delay(100, cancellationToken);
            // Only the song that was sent counts (a stand-in for it is the same entry): another one is neither what the
            // other device asked for, nor may it be moved to that song's position.
            if (player.CurrentEntry?.Uid != asked) return failedMeanwhile() ? Outcome.MovedOn : Outcome.OtherPicked;
            switch (player.State)
            {
                case PlaybackState.Playing:
                    if (play && catchUp && !player.IsInSync && startAt() is var now && Math.Abs(now - player.CurrentTime) > 1.5) player.Seek(now);
                    return Outcome.Playing;
                case PlaybackState.Paused when !play:
                    return Outcome.Cued;
                case PlaybackState.Failed:
                    return Outcome.Failed;
            }
        }
        return player.IsWaitingForConnection ? Outcome.NoConnection : Outcome.StillLoading;
    }
}
