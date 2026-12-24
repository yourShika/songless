using System.Text.Json;
using System.Text.Json.Serialization;
using OpenMusic.Core.Suggestions;
using OpenMusic.Core.Support;

namespace OpenMusic.Core;

// Port of Sources/OpenMusicCore/Playback/EarlierQueues.swift: the same rules on both apps.

/// <summary>A queue something new replaced, kept with its place, so it can be taken up again where it was left
/// ("Earlier Queues" in Playing Next).</summary>
public sealed record EarlierQueue
{
    [JsonPropertyName("id")] [JsonRequired] public Guid Id { get; init; }
    [JsonPropertyName("queue")] public required IReadOnlyList<QueueEntry> Queue { get; init; }
    [JsonPropertyName("currentIndex")] public int CurrentIndex { get; init; }
    [JsonPropertyName("position")] public double Position { get; init; }
    [JsonPropertyName("shuffle")] public bool Shuffle { get; init; }
    /// <summary>Shuffle &amp; Discover; only written when it was on.</summary>
    [JsonPropertyName("discover")] public bool? Discover { get; init; }
    /// <summary>The order before shuffling (uids), so shuffle can still be turned off.</summary>
    [JsonPropertyName("originalOrder")] public IReadOnlyList<Guid>? OriginalOrder { get; init; }
    [JsonPropertyName("savedAt")] [JsonConverter(typeof(SwiftDateConverter))] public DateTimeOffset SavedAt { get; init; }

    /// <summary>Everything in it but Autoplay's songs.</summary>
    [JsonIgnore] public IEnumerable<QueueEntry> Own => Queue.Where(e => !e.IsAutoplay);

    /// <summary>The song it was left at.</summary>
    [JsonIgnore] public QueueEntry? Current => CurrentIndex >= 0 && CurrentIndex < Queue.Count ? Queue[CurrentIndex] : null;

    /// <summary>The album, playlist or radio it came from: the one most of its songs share, null when there is none.</summary>
    [JsonIgnore]
    public PlaybackContext? Source
    {
        get
        {
            var own = Own.ToList();
            var best = own.Where(e => e.Context is not null).GroupBy(e => e.Context!).OrderByDescending(g => g.Count()).FirstOrDefault();
            return best is not null && best.Count() * 2 >= own.Count ? best.Key : null;
        }
    }

    /// <summary>Songs the listener put in with Play Next or Add to Queue that hadn't played yet.</summary>
    [JsonIgnore] public int QueuedWaiting => Queue.Skip(CurrentIndex + 1).Count(e => e.IsUserQueued);

    /// <summary>Its own songs that hadn't played yet.</summary>
    [JsonIgnore] public int OwnWaiting => Queue.Skip(CurrentIndex + 1).Count(e => !e.IsAutoplay);

    /// <summary>Whether this and <paramref name="other"/> are the same list: the same songs, or the same album, playlist
    /// or radio with nothing of the listener's own added to this one (a long playlist starts with its first page and grows).</summary>
    internal bool IsSameListAs(IReadOnlyList<QueueEntry> other)
    {
        var mine = Own.Select(e => SongKey.Of(e.Track)).ToHashSet(StringComparer.Ordinal);
        if (mine.SetEquals(other.Where(e => !e.IsAutoplay).Select(e => SongKey.Of(e.Track)))) return true;
        if (Queue.Any(e => e.IsUserQueued)) return false;
        return Own.FirstOrDefault()?.Context is { Id: not null } source
            && Own.All(e => e.IsDiscovery || Equals(e.Context, source))
            && other.Any(e => !e.IsAutoplay) && other.All(e => e.IsAutoplay || e.IsDiscovery || Equals(e.Context, source));
    }
}

/// <summary>What a song's own settings (tempo, start and end, transitions) are kept under: the listed song's id, also
/// while a stand-in from another service plays for it.</summary>
public static class SongKey
{
    public static string Of(Track track) => track.Extra.GetValueOrDefault("substituteFor") ?? track.Id;
}

public sealed partial class PlayerController
{
    /// <summary>How many earlier queues are kept.</summary>
    public const int MaxEarlierQueues = 5;

    private List<EarlierQueue> _earlierQueues = [];
    /// <summary>The queue was started in a Private Session, or the listener added songs to it in one: it isn't kept, also
    /// when the session is over by the time something replaces it.</summary>
    private bool _queueIsPrivate;

    /// <summary>The queues something new replaced, newest first. One song alone (but a long mix that isn't over), Autoplay's
    /// songs alone and what was started in a Private Session aren't kept, and no list twice.</summary>
    public IReadOnlyList<EarlierQueue> EarlierQueues => _earlierQueues;

    /// <summary>A queue the listener may want back at once was just replaced: songs they had queued still waited in it, or
    /// one song alone took the place of a list that wasn't over. The app offers to go back. Another album or playlist
    /// chosen on purpose, or an earlier queue put back, says nothing.</summary>
    public Action<EarlierQueue>? OnQueueReplaced { get; set; }

    /// <summary>The list changed: save it.</summary>
    public Action<IReadOnlyList<EarlierQueue>>? OnEarlierQueuesChanged { get; set; }

    /// <summary>The kept queues as saved, at launch.</summary>
    public void SetEarlierQueues(IEnumerable<EarlierQueue> kept)
    {
        _earlierQueues = kept.Where(q => q.Current is not null).Take(MaxEarlierQueues).ToList();
        Raise(nameof(EarlierQueues));
    }

    /// <summary>Puts an earlier queue back and plays on where it was left: the songs, the place, the position and shuffle.
    /// Repeat stays as it is. The queue it replaces is kept in its place. In a Private Session it stays in the list as it
    /// was, since nothing of the session is kept.</summary>
    /// <param name="fromStart">Continue Listening: the song plays from its beginning instead.</param>
    /// <returns>False when it isn't there any more.</returns>
    public bool RestoreEarlierQueue(Guid id, bool fromStart = false)
    {
        if (_earlierQueues.Find(q => q.Id == id) is not { Current: not null } kept) return false;
        if (!IsPrivate) _earlierQueues.RemoveAll(q => q.Id == id);
        KeepEarlierQueue(kept.Queue, tell: false);
        _queueIsPrivate = IsPrivate;
        EarlierQueuesDidChange();

        BeginStart();
        LearnCatalogDurations(kept.Queue.Select(e => e.Track).ToList());
        ResetQueueState();
        SetShuffleEnabled(kept.Shuffle);
        SetDiscoversFlag(kept.Shuffle && kept.Discover == true);
        if (kept.Shuffle && kept.OriginalOrder is { } order)
        {
            _originalRank = [];
            for (var r = 0; r < order.Count; r++) _originalRank.TryAdd(order[r], r);
        }
        ReplaceQueue(WithoutWrongCopies(kept.Queue).Select(e => e with { Track = WithKnownDuration(e.Track) }));
        CurrentIndex = null;
        Notify(PlayerChange.Queue);
        if (fromStart) ForgetWhereLeft(kept.Current!.Track);
        StartEntry(kept.CurrentIndex, fromStart ? 0 : Math.Max(0, kept.Position));
        return true;
    }

    /// <summary>Takes one earlier queue out of the list.</summary>
    public void ForgetEarlierQueue(Guid id)
    {
        if (_earlierQueues.RemoveAll(q => q.Id == id) > 0) EarlierQueuesDidChange();
    }

    /// <summary>Empties the list of earlier queues.</summary>
    public void ClearEarlierQueues()
    {
        if (_earlierQueues.Count == 0) return;
        _earlierQueues.Clear();
        EarlierQueuesDidChange();
    }

    /// <summary>Before something new (<paramref name="replacement"/>) takes the queue's place: keeps the queue as it is.</summary>
    private void KeepEarlierQueue(IReadOnlyList<QueueEntry> replacement, bool tell = true, bool offers = true)
    {
        if (_queueIsPrivate || _currentIndex is not { } at) return;
        // One song alone is no queue to come back to, unless it is a long mix that isn't over.
        if (_queue.Count(e => !e.IsAutoplay) < 2
            && (CurrentEntry is not { IsAutoplay: false } only || !ContinueListening.IsLongPlace(_currentTime, _duration ?? only.Track.Duration))) return;
        var kept = new EarlierQueue
        {
            Id = Guid.NewGuid(),
            Queue = Queue,
            CurrentIndex = at,
            Position = _currentTime,
            Shuffle = _shuffleEnabled,
            Discover = _shuffleEnabled && _discovers ? true : null,
            OriginalOrder = _originalRank?.OrderBy(kv => kv.Value).Select(kv => kv.Key).ToList(),
            SavedAt = _scheduler.Now,
        };
        // The same list from another song on: nothing was lost.
        if (kept.IsSameListAs(replacement)) return;
        // The list started now, or an older state of the one kept now, isn't an earlier queue any more. (One started in a
        // Private Session is: it won't come back here.)
        _earlierQueues.RemoveAll(q => q.IsSameListAs(kept.Queue) || (!IsPrivate && q.IsSameListAs(replacement)));
        _earlierQueues.Insert(0, kept);
        if (_earlierQueues.Count > MaxEarlierQueues) _earlierQueues.RemoveRange(MaxEarlierQueues, _earlierQueues.Count - MaxEarlierQueues);
        if (!tell) return;
        EarlierQueuesDidChange();
        if (!offers) return;
        if (kept.QueuedWaiting > 0 || (kept.OwnWaiting > 0 && replacement.Count(e => !e.IsAutoplay) < 2)) OnQueueReplaced?.Invoke(kept);
    }

    private void EarlierQueuesDidChange()
    {
        Raise(nameof(EarlierQueues));
        OnEarlierQueuesChanged?.Invoke(_earlierQueues.ToList());
    }
}

/// <summary>Reads and writes the kept queues (earlier-queues.json).</summary>
public sealed class EarlierQueueStore(string path)
{
    private readonly PlayerFile<List<EarlierQueue>> _file = new(path, PlayerFilesJson.Swift.ListEarlierQueue, queues =>
    {
        if (queues.Any(q => q is null || q.Queue is null || !q.Queue.All(e => e is not null && QueueStore.IsWellFormed(e.Track))))
            throw new JsonException("a kept queue is damaged");
        return queues;
    });

    public JsonFileProblem? Problem => _file.Problem;

    public IReadOnlyList<EarlierQueue> Load() => _file.Load() ?? [];

    /// <summary>Saves in the background; a queue taken out on purpose isn't left in the .bak either.</summary>
    public void Save(IReadOnlyList<EarlierQueue> queues) => _file.Save([.. queues]);

    /// <summary>Waits for the saves already started (the app closes, tests).</summary>
    public void Flush() => _file.Flush();
}
