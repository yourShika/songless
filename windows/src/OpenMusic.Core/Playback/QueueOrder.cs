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
    /// and where that one is then. Going back changes nothing. Further down it comes next, and of the songs skipped
    /// <list type="bullet">
    /// <item>those the listener queued stay right behind it,</item>
    /// <item>the list's go behind the list's last one, before what was added at the end and before Autoplay's (<c>Moved</c>),</item>
    /// <item>Autoplay's go to the very end,</item>
    /// <item>those that <paramref name="stay"/> (they can't play, and say why) stay where they are.</item>
    /// </list>
    /// </summary>
    public static (List<QueueEntry> Entries, int Current, List<Guid> Moved) Jumped(IReadOnlyList<QueueEntry> queue, int? current, int to,
        Func<QueueEntry, bool>? stay = null)
    {
        var next = current is { } at ? at + 1 : 0;
        if (to <= next || to >= queue.Count) return ([.. queue], to, []);
        var between = queue.Skip(next).Take(to - next).ToLookup(e => stay?.Invoke(e) == true);
        var skipped = between[false].ToList();
        var following = queue.Skip(to + 1).ToList();
        var end = following.FindLastIndex(IsOfTheList) + 1;
        if (end == 0) end = following.TakeWhile(IsQueued).Count();
        var moved = skipped.Where(IsOfTheList).ToList();
        List<QueueEntry> before = [.. queue.Take(next), .. between[true]];
        return ([.. before, queue[to], .. skipped.Where(IsQueued), .. following.Take(end), .. moved, .. following.Skip(end), .. skipped.Where(e => e.IsAutoplay)],
            before.Count, moved.ConvertAll(e => e.Uid));
    }

    /// <summary>Where a list's later page goes in <paramref name="upNext"/>: before the first song that was moved behind the
    /// list's end and still waits, else behind everything but Autoplay's songs.</summary>
    public static int PlaceOfPage(IReadOnlyList<QueueEntry> upNext, IReadOnlySet<Guid> moved)
    {
        var place = 0;
        while (place < upNext.Count && !upNext[place].IsAutoplay && !moved.Contains(upNext[place].Uid)) place++;
        return place;
    }

    /// <summary>
    /// Shuffle goes off: <paramref name="queue"/> put back in the order from before, and where the entry at
    /// <paramref name="current"/> is then. <paramref name="rank"/> is each entry's place from before the shuffle.
    /// <list type="bullet">
    /// <item>Ranked entries after the current song's rank follow it (also ones already heard). The ones before it stay
    /// before it when they were heard; those that still wait go behind the list's end (<c>Moved</c>; Autoplay's to the very
    /// end). A current song without a rank (queued or discovered since) stands behind the last ranked one heard before it.</item>
    /// <item>Songs the listener queued that still wait come first: the ones right behind the current song stay there, a later
    /// one whose place has passed joins them. Queued songs already heard stay before it.</item>
    /// <item>Other waiting entries without a rank keep their order behind the ranked ones, Autoplay's are always last.</item>
    /// </list>
    /// </summary>
    public static (List<QueueEntry> Entries, int? Current, List<Guid> Moved) Unshuffled(IReadOnlyList<QueueEntry> queue, int? current, IReadOnlyDictionary<Guid, int> rank)
    {
        int? RankOf(QueueEntry e) => rank.TryGetValue(e.Uid, out var r) ? r : null;
        // OrderBy is stable: entries without a rank keep their order, after the ranked ones.
        IEnumerable<QueueEntry> InOrder(IEnumerable<QueueEntry> entries) => entries.OrderBy(e => RankOf(e) ?? int.MaxValue);

        if (current is not { } at || at < 0 || at >= queue.Count)
            return ([.. InOrder(queue.Where(e => !e.IsAutoplay)), .. InOrder(queue.Where(e => e.IsAutoplay))], null, []);

        var playing = queue[at];
        var heard = queue.Take(at).ToList();
        var waiting = queue.Skip(at + 1).ToList();
        int place;
        if (RankOf(playing) is { } own) place = own;
        // Autoplay's own song, added since the shuffle: everything the listener chose has been passed.
        else if (playing.IsAutoplay) place = int.MaxValue;
        else place = heard.LastOrDefault(e => RankOf(e) is not null && !e.IsUserQueued && !e.IsAutoplay) is { } last ? RankOf(last) ?? -1 : -1;

        var pinned = waiting.TakeWhile(e => e.IsUserQueued).ToList();
        pinned.AddRange(waiting.Skip(pinned.Count).Where(e => e.IsUserQueued && RankOf(e) < place).ToList());
        // Only the list's own songs move over the current one; a queued song that was heard is done.
        var stays = heard.Where(e => RankOf(e) is null || (e.IsUserQueued && RankOf(e) > place)).ToList();
        var fixedPlace = pinned.Concat(stays).Select(e => e.Uid).ToHashSet();
        // (While a song Autoplay added since plays, its other ones still come.)
        var passed = InOrder(waiting.Where(e => !fixedPlace.Contains(e.Uid) && RankOf(e) <= place && !(e.IsAutoplay && place == int.MaxValue))).ToList();
        fixedPlace.UnionWith(passed.Select(e => e.Uid));
        var after = InOrder(heard.Where(e => !fixedPlace.Contains(e.Uid) && RankOf(e) > place).Concat(waiting.Where(e => !fixedPlace.Contains(e.Uid)))).ToList();
        var moved = passed.Where(e => !e.IsAutoplay).ToList();

        List<QueueEntry> before = [.. InOrder(heard.Where(e => !fixedPlace.Contains(e.Uid) && RankOf(e) <= place)), .. stays];
        return ([.. before, playing, .. pinned,
            .. after.Where(e => !e.IsAutoplay && RankOf(e) is not null), .. moved, .. after.Where(e => !e.IsAutoplay && RankOf(e) is null),
            .. after.Where(e => e.IsAutoplay), .. passed.Where(e => e.IsAutoplay)], before.Count, moved.ConvertAll(e => e.Uid));
    }
}
