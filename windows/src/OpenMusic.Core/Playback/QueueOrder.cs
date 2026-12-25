namespace OpenMusic.Core;

/// <summary>The queue's order: nothing the listener hasn't reached stands before the current song. Port of
/// Sources/SonglessLogic/QueueOrder.swift, with the same cases (Tests/SonglessLogicTests/Fixtures/queue-order.json).</summary>
internal static class QueueOrder
{
    /// <summary>A song of the album or playlist, one Shuffle &amp; Discover brought among them included.</summary>
    private static bool IsOfTheList(QueueEntry entry) => !entry.IsAutoplay && (entry.IsDiscovery || !entry.IsUserQueued);

    /// <summary>Put into the queue by the listener. What another device <paramref name="sent"/> on isn't: it is shown as queued,
    /// but most of it is the rest of a list, so its order treats it as the list's own.</summary>
    private static bool IsPut(QueueEntry entry, IReadOnlySet<Guid>? sent) => !entry.IsAutoplay && !IsOfTheList(entry) && sent?.Contains(entry.Uid) != true;

    /// <summary>A list started at the song at <paramref name="start"/>: that one, the rest of the list, then the songs from
    /// its front (<c>Moved</c>).</summary>
    public static (List<QueueEntry> Entries, List<Guid> Moved) Started(IReadOnlyList<QueueEntry> list, int start) =>
        ([.. list.Skip(start), .. list.Take(start)], [.. list.Take(start).Select(e => e.Uid)]);

    /// <summary>
    /// The queue for going from the song at <paramref name="current"/> (null: none yet) to the one at <paramref name="to"/>,
    /// and where that one is then. Going back changes nothing. Further down it comes next, and what is skipped still plays.
    /// The run is what the listener put next: the queued songs right behind the current one, not those that another device
    /// <paramref name="sent"/> on.
    /// <list type="bullet">
    /// <item>Picked behind the run: the run stays next, then comes all that followed the picked song (what was added at the end
    /// too), then the other skipped songs in their order (the list's are <c>Moved</c>), then Autoplay's, its skipped ones last.</item>
    /// <item>Picked in the run: the rest of the run, the run's skipped songs, then what stood behind the run.</item>
    /// <item>Those that <paramref name="stay"/> (they can't play, and say why) stay where they are.</item>
    /// </list>
    /// A whole album added by hand is queued as well: there too the songs after the picked one follow it.
    /// </summary>
    public static (List<QueueEntry> Entries, int Current, List<Guid> Moved) Jumped(IReadOnlyList<QueueEntry> queue, int? current, int to,
        Func<QueueEntry, bool>? stay = null, IReadOnlySet<Guid>? sent = null)
    {
        var next = current is { } at ? at + 1 : 0;
        if (to <= next || to >= queue.Count) return ([.. queue], to, []);
        var run = next + queue.Skip(next).TakeWhile(e => IsPut(e, sent)).Count();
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
            before.Count, [.. others.Where(e => !IsPut(e, sent)).Select(e => e.Uid)]);
    }

    /// <summary>
    /// The songs that still count as moved behind the list's end once the one at <paramref name="current"/> is reached,
    /// by itself or picked. When that is one of <paramref name="moved"/>, the ones after it are the list going on and leave
    /// them: nothing that comes later goes between it and its next song. <paramref name="skipped"/> are the list's songs its
    /// jump passed (<see cref="Jumped"/>): they join them. Picked from among <paramref name="moved"/>, only those that were it
    /// before do, the others are the list up to its end; the picked one leaves them too, since the list doesn't end right
    /// before it.
    /// </summary>
    public static HashSet<Guid> Reached(IReadOnlyList<QueueEntry> queue, int current, IReadOnlySet<Guid> moved, IReadOnlyCollection<Guid>? skipped = null)
    {
        if (!moved.Contains(queue[current].Uid)) return [.. moved, .. skipped ?? []];
        var heard = queue.Take(skipped is { Count: > 0 } ? current : current + 1).Select(e => e.Uid);
        return [.. heard.Concat(skipped ?? []).Where(moved.Contains)];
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
        (int Group, int Rank)? PlaceOf(QueueEntry e) => rank.TryGetValue(e.Uid, out var r) ? (e.IsAutoplay ? 1 : 0, r) : null;
        // OrderBy is stable: entries without a rank keep their order, after the ranked ones.
        IEnumerable<QueueEntry> InOrder(IEnumerable<QueueEntry> entries) => entries.OrderBy(e => PlaceOf(e) ?? (e.IsAutoplay ? 1 : 0, int.MaxValue));

        if (current is not { } at || at < 0 || at >= queue.Count) return ([.. InOrder(queue)], null, [.. moved ?? new HashSet<Guid>()]);

        var playing = queue[at];
        // Autoplay's own song, added since the shuffle: everything the listener chose has been passed, its other ones still come.
        var place = PlaceOf(playing) ?? (playing.IsAutoplay ? (1, -1) : queue.Take(at).Select(PlaceOf).LastOrDefault(p => p is not null) ?? (0, -1));
        bool Passed(QueueEntry e) => PlaceOf(e) is { } p && p.CompareTo(place) <= 0;

        var heard = queue.Take(at).ToLookup(e => PlaceOf(e) is null || (!Passed(e) && IsPut(e, sent)));
        var next = queue.Skip(at + 1).TakeWhile(e => IsPut(e, sent)).ToList();
        var waiting = queue.Skip(at + 1 + next.Count).ToLookup(Passed);
        // (Asked for once, played once: a queued song that was heard doesn't come again.)
        List<QueueEntry> before = [.. InOrder(heard[false].Where(Passed)), .. heard[true]];
        var after = InOrder(heard[false].Where(e => !Passed(e)).Concat(waiting[false])).ToLookup(e => (e.IsAutoplay, IsRanked: PlaceOf(e) is not null));
        var front = InOrder(waiting[true].Where(e => !IsPut(e, sent))).ToLookup(e => e.IsAutoplay);
        List<QueueEntry> order = [.. before, playing, .. next, .. waiting[true].Where(e => IsPut(e, sent)), .. after[(false, true)], .. front[false], .. after[(false, false)],
            .. after[(true, true)], .. after[(true, false)], .. front[true]];

        var were = moved ?? new HashSet<Guid>();
        var behind = front[false].Select(e => e.Uid).ToHashSet();
        // The list's later pages belong before the first of them.
        var firstMoved = were.Where(rank.ContainsKey).Select(uid => rank[uid]).DefaultIfEmpty(int.MaxValue).Min();
        if (firstMoved < int.MaxValue && place.CompareTo((0, firstMoved)) >= 0) behind.IntersectWith(were);
        else behind.UnionWith(were);
        return (order, before.Count, [.. order.Select(e => e.Uid).Where(behind.Contains)]);
    }

    /// <summary>
    /// Undo of a removal: Up Next with the <paramref name="removed"/> songs in it again. The others keep the order they have
    /// now, a jump may have changed it. <paramref name="before"/> is the order from before the removal, from the song on that
    /// played then. A song goes back between the two around it that still wait. When those aren't side by side any more: behind
    /// the nearest earlier one of its kind (the list's, put next by hand, Autoplay's), else before the nearest later one, else
    /// where that kind begins. What followed the <paramref name="current"/> song follows it again, not what was skipped before it,
    /// and the first of those that wait behind the list's end stays behind all that came before that end since.
    /// <para><c>Moved</c> are the songs that wait behind the list's end then: a song of the list next to one of
    /// <paramref name="moved"/> waits there too. (While shuffling none does.) <paramref name="movedThen"/> are those of
    /// <paramref name="before"/> that waited there when the songs were removed: the first of them still does, unless the
    /// current song is one as well and the removed one followed it. The others go with the ones before them.</para>
    /// </summary>
    public static (List<QueueEntry> UpNext, HashSet<Guid> Moved) Restored(IReadOnlyList<QueueEntry> removed, IReadOnlyList<QueueEntry> upNext,
        IReadOnlyList<Guid> before, Guid? current, IReadOnlySet<Guid> moved, IReadOnlySet<Guid>? sent = null, IReadOnlySet<Guid>? movedThen = null)
    {
        const int list = 0, put = 1, autoplay = 2;
        List<QueueEntry> all = [.. upNext, .. removed];
        var kind = all.ConvertAll(e => e.IsAutoplay ? autoplay : IsPut(e, sent) ? put : list);
        var number = new Dictionary<Guid, int>();
        for (var i = 0; i < all.Count; i++) number.TryAdd(all[i].Uid, i);

        // The order as a ring; `ends` stands before the first and behind the last.
        var ends = all.Count;
        int[] next = new int[ends + 1], previous = new int[ends + 1];
        next[ends] = previous[ends] = ends;
        void Insert(int song, int behind)
        {
            (previous[song], next[song]) = (behind, next[behind]);
            previous[next[song]] = next[behind] = song;
        }
        for (var i = 0; i < upNext.Count; i++) Insert(i, previous[ends]);

        // For each one that comes back: the next song from before that still waits, of any kind and of its own.
        var later = new (int Any, int Kin)[ends];
        var any = ends;
        int[] kin = [ends, ends, ends];
        for (var i = before.Count - 1; i >= 0; i--)
        {
            if (!number.TryGetValue(before[i], out var song)) continue;
            if (song < upNext.Count) any = kin[kind[song]] = song;
            else later[song] = (any, kin[kind[song]]);
        }

        // Now forwards, so the ones already back count as earlier ones.
        any = ends;
        Array.Fill(kin, ends);
        bool followsCurrent = false, currentStoodThere = current is { } playing && before.Contains(playing);
        // The list goes on in its front: of what was skipped only the front waits behind the end (Reached).
        var inFront = current is { } now && movedThen?.Contains(now) == true;
        HashSet<Guid> waitsBehind = [.. moved];
        bool Waits(int song) => song != ends && waitsBehind.Contains(all[song].Uid);
        bool IsOfTheList(int song) => song != ends && kind[song] == list;
        int From(int song, int[] on, Func<int, bool> until)
        {
            while (song != ends && !until(song)) song = on[song];
            return song;
        }
        foreach (var uid in before)
        {
            if (uid == current)
            {
                any = ends;
                Array.Fill(kin, ends);
                followsCurrent = true;
            }
            if (!number.TryGetValue(uid, out var song)) continue;
            if (song >= upNext.Count)
            {
                var earlier = kin[kind[song]];
                var didThen = movedThen?.Contains(uid) == true && !(inFront && followsCurrent) && (earlier == ends || !movedThen.Contains(all[earlier].Uid));
                var waited = IsOfTheList(song) && (Waits(song) || didThen);
                // (One the current song was picked past belongs to the list's others, not between songs put next.)
                var sideBySide = next[any] == later[song].Any
                    && (!IsOfTheList(song) || followsCurrent || !currentStoodThere || IsOfTheList(any) || IsOfTheList(later[song].Any));
                // (Behind the current song the list's next one may have come since, before those that wait behind the end.)
                var kinAfter = followsCurrent && IsOfTheList(song) ? From(next[ends], next, IsOfTheList) : later[song].Kin;
                if (sideBySide) Insert(song, any);
                else if (waited && !Waits(earlier))
                {
                    var first = From(next[ends], next, Waits);
                    Insert(song, first != ends ? previous[first] : From(previous[ends], previous, IsOfTheList));
                }
                else if (earlier != ends) Insert(song, earlier);
                else if (kinAfter != ends) Insert(song, previous[kinAfter]);
                else if (kind[song] == autoplay) Insert(song, From(previous[ends], previous, at => kind[at] != autoplay));
                else Insert(song, any);

                if (IsOfTheList(song))
                {
                    var following = From(next[song], next, IsOfTheList);
                    // (With none of the list around it: when the current song was picked past it.)
                    var joins = earlier != ends || followsCurrent || inFront ? Waits(earlier) : following != ends || currentStoodThere;
                    if ((following == ends || Waits(following)) && (didThen || joins)) waitsBehind.Add(uid);
                }
            }
            any = kin[kind[song]] = song;
        }

        var order = new List<QueueEntry>(ends);
        for (var song = next[ends]; song != ends; song = next[song]) order.Add(all[song]);
        return (order, waitsBehind);
    }
}
