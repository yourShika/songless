using System.ComponentModel;

namespace OpenMusic.Core;

/// <summary>
/// The music rests while something else is to be heard here (the transition editor and its preview), and comes back
/// afterwards if it played before. Meanwhile nothing starts by itself: what would have (the next song, a connection that is
/// back) waits for the end too. What the listener does with the player wins: their play ends the rest, their pause stays a
/// pause at its end, and another song isn't written over. In a group that plays in sync a pause would be everybody's: there
/// the music makes room only for each preview.
/// </summary>
/// <param name="plays">The music plays although the rest isn't over: the listener wants to hear it.</param>
public sealed class MusicRest(PlayerController player, Action plays)
{
    /// <summary>The music is to come back at the end.</summary>
    private bool _owed;
    /// <summary>In sync: it comes back after the preview.</summary>
    private bool _madeRoom;
    private bool _watches;
    /// <summary>The music was this device's own when it was paused: a group that begins meanwhile ends a preview.</summary>
    private bool _alone;

    /// <summary>The music is paused for this and comes back.</summary>
    public bool IsOwed => _owed || _madeRoom;

    /// <summary>Asked in the moment the music would come back. True: it doesn't, or not now (a call has the sound).</summary>
    public Func<bool>? StaysQuiet { get; init; }

    /// <summary>From now on, or again after the listener let the music play.</summary>
    public void Begin()
    {
        if (!_watches) player.PropertyChanged += PlayerChanged;
        _watches = true;
        _alone = !player.IsInSync;
        if (!_alone) return;
        (_owed, _madeRoom) = (_owed || _madeRoom, false);
        // This pause isn't the listener's.
        player.Rest = null;
        if (player.IsPlaying)
        {
            // First: who hears of the pause may ask.
            _owed = true;
            player.Pause();
        }
        player.Rest = this;
    }

    /// <summary>A preview is about to be heard.</summary>
    public void PreviewStarts()
    {
        if (!player.IsInSync) Begin();
        else if (player.IsPlaying)
        {
            (_madeRoom, _alone, player.MakesRoom) = (true, false, null);
            player.Pause();
            // From here on a pause is the listener's.
            player.MakesRoom = this;
        }
    }

    public void PreviewEnded()
    {
        if (!_madeRoom) return;
        if (!player.IsInSync)
        {
            // The group is over since: as without one, it comes back at the end.
            Begin();
            return;
        }
        _madeRoom = false;
        ComesBack();
    }

    /// <summary>The listener paused, or what counts as that (headphones pulled out), while it is silent already: it stays
    /// so at the end. Still nothing starts by itself.</summary>
    public void Paused() => (_owed, _madeRoom) = (false, false);

    /// <summary>The listener plays the group's music during a preview.</summary>
    internal void Played()
    {
        if (!_madeRoom) return;
        _madeRoom = false;
        plays();
    }

    /// <summary>The music plays on from where it is, if it is still owed and wasn't over meanwhile (Play would start the
    /// queue again).</summary>
    /// <param name="stays">The listener plays on another device by now: it stays paused here.</param>
    public void End(bool stays = false)
    {
        if (_watches) player.PropertyChanged -= PlayerChanged;
        _watches = false;
        var owed = IsOwed;
        Release();
        _madeRoom = false;
        if (ReferenceEquals(player.MakesRoom, this)) player.MakesRoom = null;
        if (owed && !stays && player.State != PlaybackState.Ended) ComesBack();
    }

    private void ComesBack()
    {
        if (StaysQuiet?.Invoke() != true) player.Resume();
    }

    /// <summary>Something would have started by itself.</summary>
    internal void Owes() => _owed = true;

    /// <summary>From here on the player does what the listener said.</summary>
    internal void Release()
    {
        _owed = false;
        if (ReferenceEquals(player.Rest, this)) player.Rest = null;
    }

    private void PlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PlayerController.IsPlaying) || !player.IsPlaying || (player.IsInSync && !_alone)) return;
        if (ReferenceEquals(player.Rest, this))
        {
            // Only the service's own app can have started it now (Spotify's); a song that waits for the connection is silent.
            if (player.State != PlaybackState.Playing) return;
            Release();
        }
        _madeRoom = false;
        plays();
    }
}

public sealed partial class PlayerController
{
    /// <summary>Set while the music rests.</summary>
    internal MusicRest? Rest { get; set; }

    /// <summary>The same in a group, where only a preview pauses the music.</summary>
    internal MusicRest? MakesRoom { get; set; }

    /// <summary>The listener, here or on another device, decides what the player does.</summary>
    private void Commanded() => Rest?.Release();

    /// <summary>Something would start by itself now: true when it has to wait for the end of a rest.</summary>
    private bool Rests()
    {
        Rest?.Owes();
        return Rest is not null;
    }

    /// <summary>What starts in this moment was chosen before the music rested, and its songs are here only now.</summary>
    private bool _choseBeforeRest;

    private async void StartsFromBeforeRest()
    {
        _choseBeforeRest = true;
        await Task.Yield();
        _choseBeforeRest = false;
    }

    /// <summary>What starts in this turn isn't the listener's choice (a party's guest wished for it): it is made ready, and
    /// plays when the rest is over.</summary>
    internal void PicksWaitForRest()
    {
        if (Rest is not null) StartsFromBeforeRest();
    }

    /// <summary><see cref="Resume"/> by the app itself, for music that something else (a snippet) paused: not into a rest.</summary>
    public void GoOn()
    {
        if (!Rests()) Resume();
    }
}
