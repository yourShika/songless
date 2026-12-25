using OpenMusic.Core.Support;

namespace OpenMusic.Core;

/// <summary>
/// Plays a service's whole playlist while only its first songs are loaded (the iPhone's <c>playPlaylist</c>): it starts at
/// once with those and adds the later pages to the end of the list as they arrive, until something else is played.
/// Shuffling from the start, or playing it sorted, loads every page first, so all songs take part. Use it on the player's thread.
/// </summary>
public static class PlaylistPlayback
{
    public enum Result
    {
        /// <summary>All of it is in the queue (or as much as is ever loaded).</summary>
        Whole,
        /// <summary>Loading stopped (<see cref="PlaylistPager.Error"/>): the queue holds what was loaded.</summary>
        Partial,
        /// <summary>Something else was played meanwhile: nothing more was done.</summary>
        Replaced,
    }

    /// <summary>What came of it, and where the queue stands, for <see cref="ContinueAsync"/>.</summary>
    /// <param name="Generation">The queue's <see cref="PlayerController.ListGeneration"/>.</param>
    /// <param name="Queued">How many of the pager's songs it has.</param>
    /// <param name="Elsewhere">Another device plays it (<see cref="PlayerController.StartsElsewhere"/>): its <see cref="PlayerController.ListsElsewhere"/>.</param>
    public readonly record struct Outcome(Result Result, int Generation = 0, int Queued = 0, int? Elsewhere = null);

    /// <param name="shown">The songs as the list shows them now (the listener may have moved some); null: the pager's.</param>
    /// <param name="startAt">The song in <paramref name="shown"/> to start with: it starts at once, shuffled or not.</param>
    /// <param name="shuffled">Null: as shuffle is set.</param>
    /// <param name="sorted">The list is shown in another order: asked once every page is there, for the songs in that order
    /// and the one to start with (instead of <paramref name="shown"/> and <paramref name="startAt"/>).</param>
    public static async Task<Outcome> PlayAsync(PlayerController player, PlaylistPager pager,
        Func<string, CancellationToken, Task<Page<Track>>> fetch, PlaybackContext? context,
        IReadOnlyList<Track>? shown = null, int? startAt = null, bool? shuffled = null,
        Func<(IReadOnlyList<Track> Tracks, int? StartAt)>? sorted = null)
    {
        var generation = player.ListGeneration;
        // Of two lists that both load before they play, the one asked for last does.
        var start = player.BeginStart();
        bool Replaced() => player.ListGeneration != generation || !player.IsLatestStart(start);
        var whole = sorted is not null || (shuffled == true && startAt is null);
        // A page that failed before is asked for again: the listener wants the whole list.
        pager.ClearError();
        if (whole || (startAt is null && !(shown ?? pager.Tracks).Any(t => t.IsPlayable)))
        {
            // Nothing to start with yet, or all of it is needed first.
            var known = pager.Tracks.Count;
            var pages = 0;
            do
            {
                await pager.LoadRestAsync(fetch, whole ? PlaylistPager.PlayPageBudget : 1, () => !Replaced());
                if (Replaced()) return new Outcome(Result.Replaced);
            } while (!whole && pager.HasMore && !pager.Tracks.Any(t => t.IsPlayable) && ++pages < PlaylistPager.PlayPageBudget);
            shown = [.. shown ?? pager.Tracks.Take(known), .. pager.Tracks.Skip(known)];
            if (sorted is not null) (shown, startAt) = sorted();
        }
        var queued = pager.Tracks.Count;
        var taken = player.ListsElsewhere;
        player.Play(shown ?? [.. pager.Tracks], startAt, shuffled, context, pagesFollow: !whole && pager.HasMore);
        if (player.ListsElsewhere != taken)
        {
            var there = new Outcome(pager.Error is null ? Result.Whole : Result.Partial, player.ListGeneration, Queued: queued, Elsewhere: player.ListsElsewhere);
            return whole ? there : await ContinueAsync(player, pager, fetch, context, there);
        }
        // Nothing playable: what played before plays on, and gets none of this list's songs.
        if (player.ListGeneration == generation) return new Outcome(pager.Error is null ? Result.Whole : Result.Replaced);
        var now = new Outcome(pager.Error is null ? Result.Whole : Result.Partial, player.ListGeneration, queued);
        return whole ? now : await ContinueAsync(player, pager, fetch, context, now);
    }

    /// <summary>Loads the pages still missing and adds them to the queue <paramref name="from"/> stands for, while it's
    /// still that one. After <see cref="Result.Partial"/> this tries again.</summary>
    public static async Task<Outcome> ContinueAsync(PlayerController player, PlaylistPager pager,
        Func<string, CancellationToken, Task<Page<Track>>> fetch, PlaybackContext? context, Outcome from)
    {
        var queued = from.Queued;
        bool Replaced() => player.ListGeneration != from.Generation || (from.Elsewhere is { } list && player.ListsElsewhere != list);
        pager.ClearError();
        Append(); // pages the list's page loaded meanwhile
        pager.Added += Append;
        try
        {
            await pager.LoadRestAsync(fetch, PlaylistPager.PlayPageBudget, () => !Replaced());
        }
        finally
        {
            pager.Added -= Append;
            // Also when loading stopped: the songs from the list's front aren't kept back for a page that may never come.
            player.PagesEnd(new PlayerController.StartedList(from.Generation, from.Elsewhere));
        }
        return @from with { Result = Replaced() ? Result.Replaced : pager.Error is null ? Result.Whole : Result.Partial, Queued = queued };

        void Append()
        {
            var fresh = pager.Tracks.Skip(queued).ToList();
            queued = pager.Tracks.Count;
            if (fresh.Count == 0) return;
            if (from.Elsewhere is null) player.Append(fresh, from.Generation, context);
            else if (!Replaced()) player.MoreElsewhere?.Invoke(fresh);
        }
    }
}
