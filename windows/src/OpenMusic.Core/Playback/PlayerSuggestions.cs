using OpenMusic.Core.Suggestions;

namespace OpenMusic.Core;

// What Songless picks by itself (radio, Autoplay, Shuffle & Discover) leaves out what isn't to be suggested any more, and
// tells which songs were heard to the end. Swift: the same in PlayerController.swift.

public sealed partial class PlayerController
{
    private bool _heardMost;

    /// <summary>What the listener doesn't want suggested (<see cref="SuggestionBlocks"/>): left out of radio, Autoplay and
    /// Shuffle &amp; Discover.</summary>
    public Func<Track, bool>? IsBlocked { get; set; }

    /// <summary>The listener heard most of a song (<see cref="Finds.HeardMost"/>), once each time it plays. Not in a Private
    /// Session.</summary>
    public Action<QueueEntry>? OnHeardMost { get; set; }

    /// <summary>The queue was started in a Private Session, or the listener added songs to it in one: it isn't offered
    /// anywhere as a place to go on from.</summary>
    public bool IsQueuePrivate => _queueIsPrivate || IsPrivate;

    private bool Blocks(Track track) => IsBlocked?.Invoke(track) == true;

    /// <summary>Takes the waiting songs Songless had picked itself (radio, Autoplay, Shuffle &amp; Discover) and that aren't
    /// to be suggested any more out of Up Next. What the listener chose stays, and so does the current song.</summary>
    public ClearedUpNext? RemoveBlockedSuggestions()
    {
        _discovery.Forget(Blocks);
        return ClearUpNextWhere(e => !e.IsUserQueued && (e.IsAutoplay || e.IsDiscovery || e.Context?.Kind == PlaybackContextKind.Radio) && Blocks(e.Track));
    }

    private void NoteHeardMost()
    {
        if (_heardMost || OnHeardMost is not { } tell || CurrentEntry is not { } entry
            || !Finds.HeardMost(_listenedSeconds, HeardLength(_duration ?? entry.Track.Duration))) return;
        _heardMost = true;
        if (!IsPrivate) tell(entry);
    }
}
