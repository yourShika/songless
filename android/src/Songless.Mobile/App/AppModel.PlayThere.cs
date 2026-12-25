using OpenMusic.Core;

namespace Songless.Mobile.App;

/// <summary>This phone's queue and the earlier ones, played where the music plays now (HubSession+PlayThere.swift).</summary>
public sealed partial class AppModel
{
    /// <summary>Plays a song of this phone's queue. Elsewhere it plays in the order it would have here.</summary>
    public void Jump(Guid uid)
    {
        if (Hub.PlaysThere && Player.QueueForJump(uid) is { } there && Hub.PlayThere(there.Queue, there.Index)) return;
        Player.Jump(uid);
    }

    /// <summary>Goes on with this phone's queue.</summary>
    public void ResumeQueue()
    {
        // One that played to its end starts again, as Resume does it.
        var ended = Player.State == PlaybackState.Ended;
        if (!Hub.PlayThere(Player.Queue, ended ? 0 : Player.CurrentIndex ?? -1, ended ? 0 : Player.CurrentTime)) Player.Resume();
    }

    /// <summary>Plays an earlier queue on from where it was left, or its song from the start.</summary>
    public void PlayEarlierQueue(Guid id, bool fromStart = false)
    {
        if (Player.EarlierQueues.FirstOrDefault(q => q.Id == id) is { } kept && Hub.PlayThere(kept.Queue, kept.CurrentIndex, fromStart ? 0 : kept.Position)) return;
        Player.RestoreEarlierQueue(id, fromStart: fromStart);
    }
}
