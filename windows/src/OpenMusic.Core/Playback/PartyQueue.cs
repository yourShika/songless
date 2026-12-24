namespace OpenMusic.Core;

/// <summary>Where the wishes of a party's guests stand in Up Next. The same rules as PartyQueue.swift on the iPhone
/// (shared cases: party-queue.json).</summary>
public static class PartyQueue
{
    /// <summary>What an entry of Up Next is to a party.</summary>
    public enum Slot
    {
        /// <summary>The list's own song, autoplay's, Shuffle &amp; Discover's.</summary>
        Other,
        /// <summary>The host queued it.</summary>
        Own,
        Wish,
    }

    /// <summary>The place for a new wish: behind the last wish; without one, behind what the host queued to play next.</summary>
    public static int Place(IReadOnlyList<Slot> upNext)
    {
        for (var i = upNext.Count - 1; i >= 0; i--)
            if (upNext[i] == Slot.Wish) return i + 1;
        var at = 0;
        while (at < upNext.Count && upNext[at] == Slot.Own) at++;
        return at;
    }

    /// <summary>The next step to bring the wishes into <paramref name="order"/>: move the entry at From to To. Null when
    /// they are. <paramref name="upNext"/> has each entry's wish, null for others; those keep their order.</summary>
    public static (int From, int To)? NextMove(IReadOnlyList<string?> upNext, IReadOnlyList<string> order)
    {
        var slots = Enumerable.Range(0, upNext.Count).Where(i => upNext[i] is { } wish && order.Contains(wish)).ToList();
        var wanted = order.Where(w => upNext.Contains(w)).ToList();
        for (var k = 0; k < slots.Count && k < wanted.Count; k++)
            if (upNext[slots[k]] != wanted[k])
                return (slots.First(i => upNext[i] == wanted[k]), slots[k]);
        return null;
    }
}

/// <summary>A guest's wish as the queue needs it.</summary>
/// <param name="IsQueued">It belongs in the queue (the host said yes, or everything goes straight in).</param>
/// <param name="IsOut">It was taken back, or the host took it out.</param>
public sealed record PartyWishItem(string Id, string Guest, Track Track, int Votes, bool IsQueued, bool IsOut);

/// <summary>
/// Puts the wishes of a party into this player's queue, orders them by votes, and takes them out again. Who wished for
/// what is only known here, by the entries' uids: nothing of it goes into the queue that is saved or published.
/// </summary>
public sealed class PartyWishes(PlayerController player)
{
    private readonly Dictionary<string, Guid> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, PartyWishItem> _wishes = [];
    private string _votes = "";
    /// <summary>Wishes that started to play: they aren't put back later.</summary>
    private readonly HashSet<Guid> _played = [];
    private Guid? _current;
    /// <summary>The queue around a current song that Autoplay or Shuffle &amp; Discover picked: it alone leaves a playlist that
    /// repeats.</summary>
    private HashSet<Guid> _besidePick = [];
    private bool _working;

    /// <summary>Who wished for this entry. Null for every other song.</summary>
    public PartyWishItem? WishOf(Guid uid) => _wishes.GetValueOrDefault(uid);

    /// <summary>A party this app doesn't know yet (it was started anew while its party went on): wishes that are in the
    /// restored queue are taken as they stand there.</summary>
    /// <param name="playing">The wish that plays.</param>
    public void Adopt(IReadOnlyList<PartyWishItem> wishes, string? playing)
    {
        if (_entries.Count > 0) return;
        foreach (var wish in wishes)
        {
            var entry = wish.Id == playing ? (player.CurrentEntry is { } now && now.Track.Id == wish.Track.Id ? now : null)
                : wish.IsQueued ? player.UpNext.FirstOrDefault(e => e.Track.Id == wish.Track.Id && !_wishes.ContainsKey(e.Uid)) : null;
            if (entry is null) continue;
            _entries[wish.Id] = entry.Uid;
            _wishes[entry.Uid] = wish;
        }
    }

    /// <summary>The party's wishes changed, oldest first. True when the queue did.</summary>
    public bool Apply(IReadOnlyList<PartyWishItem> wishes)
    {
        if (_working) return false;
        _working = true;
        try
        {
            var changed = false;
            foreach (var wish in wishes)
            {
                if (_entries.TryGetValue(wish.Id, out var uid))
                {
                    _wishes[uid] = wish;
                    if (!wish.IsOut) continue;
                    _entries.Remove(wish.Id);
                    // The one playing stays to its end.
                    if (player.UpNext.Any(e => e.Uid == uid))
                    {
                        player.Remove(uid);
                        _wishes.Remove(uid);
                        changed = true;
                    }
                }
                else if (wish.IsQueued && Insert(wish)) changed = true;
            }
            var votes = string.Join(';', wishes.Where(w => w.IsQueued).Select(w => $"{w.Id}:{w.Votes}"));
            // Only when votes changed: an order the host made by hand stays until then.
            if (votes != _votes)
            {
                _votes = votes;
                changed |= Sort(wishes);
            }
            Seen();
            if (_current is { } now && _wishes.ContainsKey(now)) _played.Add(now);
            return changed;
        }
        finally
        {
            _working = false;
        }
    }

    private bool Insert(PartyWishItem wish)
    {
        if (!wish.Track.IsPlayable) return false;
        Guid? uid;
        player.PicksWaitForRest();
        if (player.CurrentIndex is null)
        {
            // Nothing is loaded: the first wish starts the music.
            player.PlayHere([wish.Track]);
            uid = player.CurrentEntry?.Uid ?? player.Queue.FirstOrDefault()?.Uid;
        }
        else
        {
            var over = player.State == PlaybackState.Ended;
            var before = player.Queue.Select(e => e.Uid).ToHashSet();
            player.InsertAtUpNextOffset([wish.Track], PartyQueue.Place(Slots()));
            uid = player.Queue.FirstOrDefault(e => !before.Contains(e.Uid))?.Uid;
            // The queue had run out: it goes on with the wish.
            if (over && uid is { } next) player.Jump(next);
        }
        if (uid is not { } entry) return false;
        _entries[wish.Id] = entry;
        _wishes[entry] = wish;
        return true;
    }

    private List<PartyQueue.Slot> Slots() =>
        [.. player.UpNext.Select(e => _wishes.ContainsKey(e.Uid) ? PartyQueue.Slot.Wish : e.IsUserQueued ? PartyQueue.Slot.Own : PartyQueue.Slot.Other)];

    private bool Sort(IReadOnlyList<PartyWishItem> wishes)
    {
        var order = wishes.Select((w, i) => (w, i)).Where(x => _entries.ContainsKey(x.w.Id)).OrderByDescending(x => x.w.Votes).ThenBy(x => x.i).Select(x => x.w.Id).ToList();
        var moved = false;
        for (var step = 0; step < order.Count; step++)
        {
            if (PartyQueue.NextMove([.. player.UpNext.Select(e => WishOf(e.Uid)?.Id)], order) is not { } move) break;
            player.MoveUpNext([move.From], move.To);
            moved = true;
        }
        return moved;
    }

    private void Seen()
    {
        _current = player.CurrentEntry?.Uid;
        var pick = player.CurrentEntry is { } entry && PlaylistRepeat.PartOf(entry) == PlaylistRepeat.Part.Pick;
        _besidePick = pick ? player.Queue.Select(e => e.Uid).ToHashSet() : [];
    }

    /// <summary>The queue or the song changed. Another list started: the wishes still waiting come after its first song,
    /// they belong to the guests. (Taken out by hand, or Up Next cleared, they are gone.) True when some were put back.</summary>
    public bool PlayerChanged()
    {
        if (_working || player.CurrentEntry is not { } current) return false;
        var uids = player.Queue.Select(e => e.Uid).ToHashSet();
        var replaced = _current is { } was && !uids.Contains(was) && !_besidePick.Overlaps(uids);
        Seen();
        if (_wishes.ContainsKey(current.Uid)) _played.Add(current.Uid);
        if (!replaced) return false;
        var lost = _entries.Where(e => !uids.Contains(e.Value) && !_played.Contains(e.Value)).Select(e => _wishes[e.Value]).ToList();
        if (lost.Count == 0) return false;
        _working = true;
        try
        {
            foreach (var wish in lost)
            {
                _wishes.Remove(_entries[wish.Id]);
                _entries.Remove(wish.Id);
                Insert(wish);
            }
        }
        finally
        {
            _working = false;
        }
        return true;
    }

    /// <summary>The party is over: the songs stay in the queue, the names are forgotten.</summary>
    public void Clear()
    {
        _entries.Clear();
        _wishes.Clear();
        _played.Clear();
        _votes = "";
        _current = null;
        _besidePick = [];
    }
}
