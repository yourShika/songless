using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.Core;

/// <summary>A next song that can't play is dealt with while the one before still plays (Swift: PlayerController): its copy
/// goes into its entry, so Flow can blend into it, or the entry is passed over and the song after it is prepared.</summary>
public sealed partial class PlayerController
{
    /// <summary>Entries passed over ahead during one song at most. After that a song that can't be prepared waits for its
    /// turn: a queue nothing of which plays isn't searched through while one song plays.</summary>
    internal const int MaxPassedAhead = 3;
    /// <summary>How long an entry stays passed over, and a copy that didn't play refused.</summary>
    internal static readonly TimeSpan PassedOverFor = TimeSpan.FromMinutes(30);

    /// <summary>Told to forget what is remembered about a song that couldn't play (that it has no copy, that its service
    /// can't play it), because the listener asks for it again; null: that songs have no copy, for all.</summary>
    public Action<Track?>? ForgetAnswers { get; set; }

    /// <summary>A next song will be skipped (<see cref="IsPassedOver"/>), told once, while the song before still plays. Nothing
    /// more is said about it when its turn comes. Not <see cref="OnLoadFailure"/>: what plays now is fine.</summary>
    public Action<LoadFailure>? OnPassedOver { get; set; }

    /// <summary>An entry will be skipped, each time that is found out: <see cref="OnPassedOver"/> tells the listener only
    /// once.</summary>
    public event Action<Guid, Track>? PassedOver;

    /// <summary>A copy can be heard in place of a song that couldn't play: its entry (<see cref="QueueEntry.PlaysFor"/> is the
    /// song) and why it couldn't. Once per entry; not for songs that are set to play from another service.</summary>
    public Action<QueueEntry, Exception>? OnStandInHeard { get; set; }

    /// <summary>What is known of an entry that can't be prepared.</summary>
    private sealed class Ahead
    {
        /// <summary>The song a copy is looked for, and why it needs one.</summary>
        public Track? Song;
        public Exception? Why;
        /// <summary>Set while a copy is looked for.</summary>
        public Task<Track?>? Search;
        /// <summary>The other service couldn't be asked: once more in a minute, then only at the song's turn.</summary>
        public bool Waits, Retried;
        /// <summary>The first copy couldn't play either.</summary>
        public bool SecondCopy;
    }

    private readonly Dictionary<Guid, Ahead> _ahead = [];
    private readonly Dictionary<Guid, (Exception Why, DateTimeOffset At)> _passedOver = [];
    /// <summary>Entries whose own service couldn't play the song, and why: a copy that fails doesn't give its place back to
    /// it.</summary>
    private readonly Dictionary<Guid, Exception> _ownFailed = [];
    /// <summary>Copies that can't play, by id: the song each was for, and since when.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Song, DateTimeOffset At)> _refusedCopies = new(StringComparer.Ordinal);
    /// <summary>Entries the listener was told of, that they are skipped and that a copy plays.</summary>
    private readonly HashSet<Guid> _told = [], _toldHeard = [];
    private int _passedAhead;
    /// <summary>The entry that can't be prepared, after <see cref="MaxPassedAhead"/> others: nothing is planned for it.</summary>
    private Guid? _leftForItsTurn;

    /// <summary>Whether the entry will be skipped when its turn comes: it can't play, and there is no copy. Never while
    /// listening together, where the group decides.</summary>
    public bool IsPassedOver(Guid uid) => _sync is null && _passedOver.ContainsKey(uid);

    /// <summary>Why the entry will be skipped (<see cref="IsPassedOver"/>), or null when it won't.</summary>
    public Exception? WhyPassedOver(Guid uid) => IsPassedOver(uid) ? _passedOver[uid].Why : null;

    /// <summary>Ids of copies that turned out not to play: whoever looks for a copy (<see cref="Substitute"/>,
    /// <see cref="StandInAhead"/>) leaves them out, so another one is found. A list of its own, for any thread.</summary>
    public IReadOnlySet<string> RefusedCopies =>
        _refusedCopies.Where(c => _scheduler.Now - c.Value.At < PassedOverFor).Select(c => c.Key).ToHashSet(StringComparer.Ordinal);

    private bool IsRefused(Track copy) => _refusedCopies.TryGetValue(copy.Id, out var c) && _scheduler.Now - c.At < PassedOverFor;

    private void Refuse(Track copy) => _refusedCopies[copy.Id] = (copy.Extra.GetValueOrDefault("substituteFor") ?? "", _scheduler.Now);

    private static bool IsStandIn(Track track) => track.Extra.ContainsKey("substituteFor");

    /// <summary>The song an entry stands for; null when only the copy is known.</summary>
    private static Track? SongOf(QueueEntry entry)
    {
        if (!IsStandIn(entry.Track)) return entry.Track;
        return entry.PlaysFor ?? StandIns.SongOf(entry.Track);
    }

    /// <summary>The song that <paramref name="track"/>, a copy in the queue, plays for, with its own artists and length as far as they
    /// are known; any other song is itself. What another version is looked for with: the copy may be somebody's 8D edit.</summary>
    public Track SongFor(Track track)
    {
        if (!IsStandIn(track)) return track;
        var entry = CurrentEntry is { } current && current.Track.Id == track.Id ? current : _queue.Find(e => e.Track.Id == track.Id && SongKey.Of(e.Track) == SongKey.Of(track));
        return entry?.PlaysFor ?? StandIns.SongOf(track) ?? track;
    }

    /// <summary>Why the song itself can't play, for one whose copy failed with <paramref name="error"/>.</summary>
    private Exception WhyOf(QueueEntry entry, Track song, Exception error) =>
        _ownFailed.GetValueOrDefault(entry.Uid) ?? (IsFromElsewhere(entry with { Track = song }) ? NoCopy(song) : error);

    private void TellStandInHeard()
    {
        if (CurrentEntry is { PlaysFor: not null } entry && _ownFailed.TryGetValue(entry.Uid, out var why) && _toldHeard.Add(entry.Uid))
            OnStandInHeard?.Invoke(entry, why);
    }

    /// <summary>Why a song set to play from another service can't: its own one isn't asked.</summary>
    private static PlaysElsewhereException NoCopy(Track track) => new(track.IsOwn ? "The file isn't here." : track.Provider == ProviderId.YouTubeMusic
        ? "No copy of this song was found." : "No YouTube Music copy of this song was found.");

    private void ForgetAhead()
    {
        _ahead.Clear();
        _passedOver.Clear();
        _ownFailed.Clear();
        _told.Clear();
        _toldHeard.Clear();
        _leftForItsTurn = null;
    }

    private void ForgetAhead(Guid uid)
    {
        if (_passedOver.Remove(uid) | _ownFailed.Remove(uid)) AskElsewhereAgain(uid);
        _told.Remove(uid);
        _toldHeard.Remove(uid);
        if (_leftForItsTurn == uid) _leftForItsTurn = null;
        // A search that runs is as fresh as another one.
        if (_ahead.GetValueOrDefault(uid) is { Search: null }) _ahead.Remove(uid);
    }

    /// <summary>The connection is back: copies nobody could be asked for are looked for again. (A minute that still runs finds
    /// its entry gone.)</summary>
    private void ForgetWaits()
    {
        foreach (var uid in _ahead.Where(a => a.Value is { Search: null } and ({ Waits: true } or { Retried: true })).Select(a => a.Key).ToList()) _ahead.Remove(uid);
        _standInAsked.Clear();
        _standInRetried.Clear();
    }

    private void AskElsewhereAgain(Guid uid)
    {
        _playsItself.Remove(uid);
        _standInAsked.Remove(uid);
        _standInRetried.Remove(uid);
    }

    /// <summary>The listener picked this song: it is tried as if nothing was known about it. A copy that stands ready keeps the
    /// reason that is told once it is heard.</summary>
    private void AskAfresh(QueueEntry entry)
    {
        if (entry.PlaysFor is null) ForgetAhead(entry.Uid);
        AskAfresh(SongOf(entry) ?? entry.Track);
    }

    private void AskAfresh(Track song)
    {
        foreach (var copy in _refusedCopies.Where(c => c.Value.Song == SongKey.Of(song)).Select(c => c.Key).ToList()) _refusedCopies.TryRemove(copy, out _);
        ForgetAnswers?.Invoke(song);
    }

    /// <summary>Marks end only here, when the next song is prepared: at a song's end the queue goes to the one that was
    /// prepared, not to one whose mark ran out a moment ago.</summary>
    private void EndOldMarks()
    {
        var old = _passedOver.Where(p => _scheduler.Now - p.Value.At >= PassedOverFor).Select(p => p.Key).ToList();
        foreach (var uid in old) ForgetAhead(uid);
        if (old.Count > 0) Notify(PlayerChange.Queue);
    }

    private bool IsHeldBack(Guid uid) => _leftForItsTurn == uid || _ahead.GetValueOrDefault(uid) is { Search: not null } or { Waits: true };

    /// <summary>Whether songs may be passed over now: not when nobody goes on to the next one, or somebody else decides.</summary>
    private bool LooksAhead => _sync is null && !_needsLoad && _repeatMode != RepeatMode.One && !StopsAfterThisSong && !IsOffline && StaysOffline?.Invoke() != true;

    /// <summary>The entry, when it is the next one and may be passed over.</summary>
    private QueueEntry? MayPassOver(Guid uid) =>
        LooksAhead && NextIndex(_repeatMode == RepeatMode.All) is { } n && n != _currentIndex && _queue[n].Uid == uid ? _queue[n] : null;

    /// <summary>The engine couldn't open the song it prepares.</summary>
    private void PrepareFailed(IPlaybackEngine engine, string trackId, Exception error)
    {
        if (!ReferenceEquals(engine, _activeEngine) || !LoadFailures.IsFinal(error)) return;
        if (NextIndex(_repeatMode == RepeatMode.All) is not { } n || _queue[n].Track.Id != trackId || MayPassOver(_queue[n].Uid) is not { } entry) return;
        LookAhead(entry, error);
    }

    /// <summary>The next song can't play: its copy is looked for now, without a word.</summary>
    private void LookAhead(QueueEntry entry, Exception error)
    {
        if (IsHeldBack(entry.Uid)) return;
        if (_passedAhead >= MaxPassedAhead)
        {
            _leftForItsTurn = entry.Uid;
            UpdatePrepareNext();
            return;
        }
        if (!_ahead.TryGetValue(entry.Uid, out var ahead)) _ahead[entry.Uid] = ahead = new Ahead();
        if (!IsStandIn(entry.Track))
        {
            _ownFailed[entry.Uid] = error;
            SearchAhead(entry, ahead, entry.Track, error);
            return;
        }
        Refuse(entry.Track);
        if (SongOf(entry) is not { } song)
        {
            PassOver(entry, error);
            return;
        }
        // The song itself, from its own service, unless that failed before.
        if (!_ownFailed.ContainsKey(entry.Uid) && PlaysItself?.Invoke(song) == true)
        {
            _playsItself.Add(entry.Uid);
            SetTrack(IndexOf(entry.Uid)!.Value, song, playsFor: null);
            UpdatePrepareNext();
            return;
        }
        var why = WhyOf(entry, song, error);
        if (ahead.SecondCopy)
        {
            PassOver(entry, why);
            return;
        }
        ahead.SecondCopy = true;
        SearchAhead(entry, ahead, song, why);
    }

    private async void SearchAhead(QueueEntry entry, Ahead ahead, Track song, Exception why)
    {
        async Task<Track?> Ask() => Substitute is { } substitute ? await substitute(song, why) : null;
        (ahead.Song, ahead.Why) = (song, why);
        ahead.Search = Ask();
        // Nothing to prepare until the answer is there.
        if (!ahead.Search.IsCompleted) UpdatePrepareNext();
        var sources = _sources;
        Track? copy = null;
        var answered = false;
        try
        {
            copy = await ahead.Search;
            answered = true;
        }
        catch (Exception)
        {
            // Not "no copy": the other service couldn't be asked.
        }
        ahead.Search = null;
        if (sources != _sources || !ReferenceEquals(_ahead.GetValueOrDefault(entry.Uid), ahead)) return;
        // Its turn came: SubstituteOrSkip waited for the same search.
        if (IndexOf(entry.Uid) is not { } at || at == _currentIndex || _queue[at].Track.Id != entry.Track.Id) return;
        if (copy is not null && !IsRefused(copy) && _providers.ContainsKey(copy.Provider))
        {
            SetTrack(at, copy, playsFor: song);
            UpdatePrepareNext();
        }
        else if (answered)
        {
            // Not next any more: found out again when it is.
            if (MayPassOver(entry.Uid) is { } passed) PassOver(passed, why);
        }
        else
        {
            ahead.Waits = true;
            UpdatePrepareNext();
            if (ahead.Retried) return;
            ahead.Retried = true;
            _scheduler.Schedule(StandInRetryDelay.TotalSeconds, () =>
            {
                if (!ReferenceEquals(_ahead.GetValueOrDefault(entry.Uid), ahead)) return;
                ahead.Waits = false;
                if (MayPassOver(entry.Uid) is { } next && next.Track.Id == entry.Track.Id) SearchAhead(next, ahead, song, why);
            });
        }
    }

    /// <summary>The entry can't play and has no copy: the song after it is prepared, and the listener is told once.</summary>
    private void PassOver(QueueEntry entry, Exception why)
    {
        if (IndexOf(entry.Uid) is not { } at) return;
        var song = SongOf(entry) ?? entry.Track;
        _ahead.Remove(entry.Uid);
        _passedOver[entry.Uid] = (why, _scheduler.Now);
        _passedAhead++;
        // The copy that failed isn't what the listener chose.
        if (song.Id != entry.Track.Id) SetTrack(at, song, playsFor: null);
        else Notify(PlayerChange.Queue);
        // Nothing that plays may come before the start any more (MixPlayedPart).
        if (KeepToPlaylist()) Notify(PlayerChange.Queue);
        PassedOver?.Invoke(entry.Uid, song);
        if (_told.Add(entry.Uid)) OnPassedOver?.Invoke(new LoadFailure(song, why.Message, why, IsNetwork: false, Skipped: true) { Entry = entry.Uid, HasNoCopy = Substitute is not null });
        UpdatePrepareNext();
        ExtendWithRadioIfNeeded();
    }

    /// <summary>The listener chose which copy plays for <paramref name="song"/> (the song or a copy of it), also when it is
    /// passed over or was skipped: every entry of the song takes it and is prepared when it is next. The one that plays goes
    /// on as it is; <see cref="ReplaceCurrent"/> is for that one.</summary>
    /// <param name="copy">Marked as standing in (<see cref="StandIns.StandIn"/>); null: the one found by itself again.</param>
    public void ChooseCopy(Track? copy, Track song)
    {
        var id = SongKey.Of(song);
        AskAfresh(song);
        if (copy is not null) _refusedCopies.TryRemove(copy.Id, out _);
        for (var at = 0; at < _queue.Count; at++)
        {
            var entry = _queue[at];
            if (at == _currentIndex || SongKey.Of(entry.Track) != id) continue;
            var own = SongOf(entry);
            var failed = _ownFailed.GetValueOrDefault(entry.Uid);
            ForgetAhead(entry.Uid);
            AskElsewhereAgain(entry.Uid);
            _ahead.Remove(entry.Uid);
            if (copy is null)
            {
                if (own is not null) SetTrack(at, own, playsFor: null);
                continue;
            }
            // Its own service isn't asked again when it said no: the copy was chosen for that.
            if (failed is not null) _ownFailed[entry.Uid] = failed;
            SetTrack(at, copy, IsStandIn(copy) ? own : null);
        }
        QueueDidChange();
    }

    /// <summary>The copy the listener chose for a song, by the song's id (<see cref="StandInChoices.Choice"/>): it is never
    /// taken for a wrong one.</summary>
    public Func<string, Track?>? ChosenCopy { get; set; }

    /// <summary>Entries saved while another recording could stand in by itself (an 8D edit): the song itself again.</summary>
    internal IReadOnlyList<QueueEntry> WithoutWrongCopies(IReadOnlyList<QueueEntry> entries) => [.. entries.Select(entry =>
        StandIns.HoldsAnother(entry.Track, entry.PlaysFor) && ChosenCopy?.Invoke(SongKey.Of(entry.Track))?.Id != entry.Track.Id
        && (entry.PlaysFor ?? StandIns.SongOf(entry.Track)) is { } own ? entry with { Track = own, PlaysFor = null } : entry)];
}
