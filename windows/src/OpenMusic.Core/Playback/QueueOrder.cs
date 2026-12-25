namespace OpenMusic.Core;

/// <summary>The queue's order: nothing the listener hasn't reached stands before the current song. Port of
/// Sources/SonglessLogic/QueueOrder.swift, with the same cases (Tests/SonglessLogicTests/Fixtures/queue-order.json).</summary>
internal static class QueueOrder
{
    /// <summary>A song of the album or playlist, one Shuffle &amp; Discover brought among them included.</summary>
    private static bool IsOfTheList(QueueEntry entry) => !entry.IsAutoplay && (entry.IsDiscovery || !entry.IsUserQueued);

    private static bool IsQueued(QueueEntry entry) => !entry.IsAutoplay && !IsOfTheList(entry);

    /// <summary>A list started at the song at <paramref name="start"/>: that one, the rest of the list, then the songs from
    /// its front (<c>Moved</c>).</summary>
    public static (List<QueueEntry> Entries, List<Guid> Moved) Started(IReadOnlyList<QueueEntry> list, int start) =>
        ([.. list.Skip(start), .. list.Take(start)], [.. list.Take(start).Select(e => e.Uid)]);

    /// <summary>
    /// The queue for going from the song at <paramref name="current"/> (null: none yet) to the one at <paramref name="to"/>,
    /// and where that one is then. Going back changes nothing. Further down it comes next, and what is skipped still plays.
    /// The run is what the listener put next: the queued songs right behind the current one.
    /// <list type="bullet">
    /// <item>Picked behind the run: the run stays next, then comes all that followed the picked song (what was added at the end
    /// too), then the other skipped songs in their order (the list's are <c>Moved</c>), then Autoplay's, its skipped ones last.</item>
    /// <item>Picked in the run: the rest of the run, the run's skipped songs, then what stood behind the run.</item>
    /// <item>Those that <paramref name="stay"/> (they can't play, and say why) stay where they are.</item>
    /// </list>
    /// A whole album added by hand, and all that another device sends on for a list, is queued as well: there too the songs
    /// after the picked one follow it.
    /// </summary>
    public static (List<QueueEntry> Entries, int Current, List<Guid> Moved) Jumped(IReadOnlyList<QueueEntry> queue, int? current, int to,
        Func<QueueEntry, bool>? stay = null)
    {
        var next = current is { } at ? at + 1 : 0;
        if (to <= next || to >= queue.Count) return ([.. queue], to, []);
        var run = next + queue.Skip(next).TakeWhile(IsQueued).Count();
        List<QueueEntry> before = [.. queue.Take(next)], put = [], others = [], autoplay = [];
        for (var i = next; i < to; i++)
            (stay?.Invoke(queue[i]) == true ? before : i < run ? put : queue[i].IsAutoplay ? autoplay : others).Add(queue[i]);
        var following = queue.Skip(to + 1).ToList();
        if (to < run)
        {
            var rest = run - to - 1;
            return ([.. before, queue[to], .. following.Take(rest), .. put, .. following.Skip(rest)], before.Count, []);
        }
        var end = following.TakeWhile(e => !e.IsAutoplay).Count();
        return ([.. before, queue[to], .. put, .. following.Take(end), .. others, .. following.Skip(end), .. autoplay],
            before.Count, [.. others.Where(IsOfTheList).Select(e => e.Uid)]);
    }

    /// <summary>
    /// The songs that still count as moved behind the list's end once the one at <paramref name="current"/> is reached,
    /// by itself or picked. When that is one of <paramref name="moved"/>, the ones after it are the list going on and leave
    /// them: nothing that comes later goes between it and its next song. <paramref name="skipped"/> are those its jump put
    /// behind the end (<see cref="Jumped"/>); then the picked one leaves them too, since the list doesn't end right before it.
    /// </summary>
    public static HashSet<Guid> Reached(IReadOnlyList<QueueEntry> queue, int current, IReadOnlySet<Guid> moved, IReadOnlyCollection<Guid>? skipped = null)
    {
        var left = moved.Contains(queue[current].Uid)
            ? queue.Take(skipped is { Count: > 0 } ? current : current + 1).Select(e => e.Uid).Where(moved.Contains) : moved;
        return [.. left, .. skipped ?? []];
    }

    /// <summary>Where a list's later page goes in <paramref name="upNext"/>: only what stands before the first waiting song
    /// that was moved behind the list's end counts, and there it goes behind the last song that isn't Autoplay's (one of
    /// those may have been dragged up).</summary>
    public static int PlaceOfPage(IReadOnlyList<QueueEntry> upNext, IReadOnlySet<Guid> moved)
    {
        var place = 0;
        for (var i = 0; i < upNext.Count && !moved.Contains(upNext[i].Uid); i++)
            if (!upNext[i].IsAutoplay) place = i + 1;
        return place;
    }

    /// <summary>Where songs another device sends on go in <paramref name="upNext"/> (its lists' later songs come that way):
    /// before the first waiting <paramref name="moved"/> song, as a later page does, else where Add to Queue puts them.</summary>
    public static int PlaceOfSent(IReadOnlyList<QueueEntry> upNext, IReadOnlySet<Guid> moved) =>
        upNext.Any(e => moved.Contains(e.Uid)) ? PlaceOfPage(upNext, moved) : upNext.TakeWhile(e => !e.IsAutoplay).Count();

    /// <summary>
    /// Shuffle goes off: <paramref name="queue"/> put back in the order from before, and where the entry at
    /// <paramref name="current"/> is then. <paramref name="rank"/> is each entry's place from before the shuffle; Autoplay's
    /// songs count after all of the list's.
    /// <list type="bullet">
    /// <item>Ranked entries after the current song's place follow it (also ones already heard). The ones before it stay
    /// before it when they were heard; those that still wait go behind the list's end (<c>Moved</c>; Autoplay's to the very
    /// end). A current song without a rank (queued or discovered since) stands behind the last ranked one heard before it.</item>
    /// <item>Songs the listener queued that still wait come first: the ones right behind the current song stay there, a later
    /// one whose place has passed joins them. Queued songs already heard stay before it.</item>
    /// <item><paramref name="sent"/> are songs another device sent on (<see cref="PlaceOfSent"/>): by their rank they are
    /// the list's own, not queued. Else all that wait would come at once, in shuffled order.</item>
    /// <item>Other waiting entries without a rank keep their order behind the ranked ones, Autoplay's are always last.</item>
    /// </list>
    /// <paramref name="moved"/> are the songs that waited behind the list's end until now; <c>Moved</c> are all that do then.
    /// When the current song is itself from there on, the ones after it are the list going on and leave them, and so does
    /// the part of the list before its end: a later page goes behind both.
    /// </summary>
    public static (List<QueueEntry> Entries, int? Current, List<Guid> Moved) Unshuffled(IReadOnlyList<QueueEntry> queue, int? current, IReadOnlyDictionary<Guid, int> rank,
        IReadOnlySet<Guid>? moved = null, IReadOnlySet<Guid>? sent = null)
    {
        bool IsPut(QueueEntry e) => IsQueued(e) && sent?.Contains(e.Uid) != true;
        (int Group, int Rank)? PlaceOf(QueueEntry e) => rank.TryGetValue(e.Uid, out var r) ? (e.IsAutoplay ? 1 : 0, r) : null;
        // OrderBy is stable: entries without a rank keep their order, after the ranked ones.
        IEnumerable<QueueEntry> InOrder(IEnumerable<QueueEntry> entries) => entries.OrderBy(e => PlaceOf(e) ?? (e.IsAutoplay ? 1 : 0, int.MaxValue));

        if (current is not { } at || at < 0 || at >= queue.Count) return ([.. InOrder(queue)], null, [.. moved ?? new HashSet<Guid>()]);

        var playing = queue[at];
        // Autoplay's own song, added since the shuffle: everything the listener chose has been passed, its other ones still come.
        var place = PlaceOf(playing) ?? (playing.IsAutoplay ? (1, -1) : queue.Take(at).Select(PlaceOf).LastOrDefault(p => p is not null) ?? (0, -1));
        bool Passed(QueueEntry e) => PlaceOf(e) is { } p && p.CompareTo(place) <= 0;

        var heard = queue.Take(at).ToLookup(e => PlaceOf(e) is null || (!Passed(e) && IsPut(e)));
        var next = queue.Skip(at + 1).TakeWhile(IsPut).ToList();
        var waiting = queue.Skip(at + 1 + next.Count).ToLookup(Passed);
        // (Asked for once, played once: a queued song that was heard doesn't come again.)
        List<QueueEntry> before = [.. InOrder(heard[false].Where(Passed)), .. heard[true]];
        var after = InOrder(heard[false].Where(e => !Passed(e)).Concat(waiting[false])).ToLookup(e => (e.IsAutoplay, IsRanked: PlaceOf(e) is not null));
        var front = InOrder(waiting[true].Where(e => !IsPut(e))).ToLookup(e => e.IsAutoplay);
        List<QueueEntry> order = [.. before, playing, .. next, .. waiting[true].Where(IsPut), .. after[(false, true)], .. front[false], .. after[(false, false)],
            .. after[(true, true)], .. after[(true, false)], .. front[true]];

        var were = moved ?? new HashSet<Guid>();
        var behind = front[false].Select(e => e.Uid).ToHashSet();
        // The list's later pages belong before the first of them.
        var firstMoved = were.Where(rank.ContainsKey).Select(uid => rank[uid]).DefaultIfEmpty(int.MaxValue).Min();
        if (firstMoved < int.MaxValue && place.CompareTo((0, firstMoved)) >= 0) behind.IntersectWith(were);
        else behind.UnionWith(were);
        return (order, before.Count, [.. order.Select(e => e.Uid).Where(behind.Contains)]);
    }
}
