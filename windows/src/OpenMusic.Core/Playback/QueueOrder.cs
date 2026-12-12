namespace OpenMusic.Core;

/// <summary>The queue after shuffle is turned off: the order from before the shuffle, with the current song at its own
/// place, so what comes next is what follows it there.</summary>
internal static class QueueOrder
{
    /// <summary>
    /// <paramref name="queue"/> put back in order, and where the entry at <paramref name="current"/> is then.
    /// <paramref name="rank"/> is each entry's place from before the shuffle.
    /// <list type="bullet">
    /// <item>Ranked entries after the current song's rank follow it (also ones already heard), the ones before it go before
    /// it. A current song without a rank (queued or discovered since) stands behind the last ranked one heard before it.</item>
    /// <item>Songs the listener queued that still wait are never moved before the current song: the ones right behind it stay
    /// there, a later one whose place has passed joins them. Queued songs already heard stay before it.</item>
    /// <item>Other waiting entries without a rank keep their order behind the ranked ones, Autoplay's are always last.</item>
    /// </list>
    /// </summary>
    public static (List<QueueEntry> Entries, int? Current) Unshuffled(IReadOnlyList<QueueEntry> queue, int? current, IReadOnlyDictionary<Guid, int> rank)
    {
        int? RankOf(QueueEntry e) => rank.TryGetValue(e.Uid, out var r) ? r : null;
        // OrderBy is stable: entries without a rank keep their order, after the ranked ones.
        IEnumerable<QueueEntry> InOrder(IEnumerable<QueueEntry> entries) => entries.OrderBy(e => RankOf(e) ?? int.MaxValue);

        if (current is not { } at || at < 0 || at >= queue.Count)
            return ([.. InOrder(queue.Where(e => !e.IsAutoplay)), .. InOrder(queue.Where(e => e.IsAutoplay))], null);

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
        var rest = heard.Concat(waiting).Where(e => !fixedPlace.Contains(e.Uid)).ToList();
        var after = InOrder(rest.Where(e => RankOf(e) is null || RankOf(e) > place)).ToList();

        List<QueueEntry> before = [.. InOrder(rest.Where(e => RankOf(e) <= place)), .. stays];
        return ([.. before, playing, .. pinned, .. after.Where(e => !e.IsAutoplay), .. after.Where(e => e.IsAutoplay)], before.Count);
    }
}
