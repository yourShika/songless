using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Songless.Hub.Protocol;

namespace Songless.Hub.Party;

/// <summary>Why a guest's request was refused; the page has a text for each.</summary>
public static class PartyRefusals
{
    /// <summary>The party is over.</summary>
    public const string Ended = "ended";
    /// <summary>The link isn't this party's.</summary>
    public const string Link = "link";
    /// <summary>The guest isn't known (any more): join again.</summary>
    public const string Join = "join";
    public const string Blocked = "blocked";
    public const string Full = "full";
    public const string Name = "name";
    /// <summary>The guest has as many open wishes as the host allows.</summary>
    public const string Limit = "limit";
    /// <summary>The song is playing or comes up soon.</summary>
    public const string Already = "already";
    /// <summary>The host said no to this song.</summary>
    public const string Declined = "declined";
    /// <summary>Too much at once; wait a moment.</summary>
    public const string Slow = "slow";
    public const string Gone = "gone";
    /// <summary>The host's app couldn't search.</summary>
    public const string Search = "search";
    public const string Bad = "bad";
}

/// <summary>A refused request of a guest.</summary>
public sealed class PartyRefusedException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

/// <summary>
/// The party itself, without a transport: guests, wishes, votes and the host's rules. Everything lives in memory and is
/// gone when it ends: names, wishes and keys are never written anywhere. One lock guards it; events fire outside it.
/// </summary>
public sealed class PartyRoom
{
    public const int MaxGuests = 50;
    public const int MaxNameLength = 24;
    public const int MaxQuery = 100;
    public const int MinQuery = 2;
    public const int MaxHours = 24;
    /// <summary>However generous the host is: a guest's open wishes, and everyone's together.</summary>
    public const int MaxOpenPerGuest = 20, MaxOpen = 100;
    public const int MaxQueue = 150;
    /// <summary>So many entries of the queue the guests see, and count as "comes up soon".</summary>
    public const int ShownQueue = 30;
    private const int MaxWishesKept = 300, MaxOffered = 3000;
    /// <summary>The page asks at least every 25 s: after this long without a word the guest is away.</summary>
    internal static readonly TimeSpan AwayAfter = TimeSpan.FromSeconds(60);
    /// <summary>From one address: joins in ten minutes, and wrong keys in a minute.</summary>
    internal const int JoinsPerAddress = 20, WrongKeysPerAddress = 10;

    private sealed class Guest(string id, byte[] keyHash, string name, string source, long now)
    {
        public string Id { get; } = id;
        public byte[] KeyHash { get; } = keyHash;
        public string Name { get; } = name;
        public string Source { get; } = source;
        public bool Blocked { get; set; }
        public long SeenAt { get; set; } = now;
        public bool Here { get; set; } = true;
        /// <summary>Eight at once, then eight a minute.</summary>
        public Bucket Searches { get; } = new(8, 8 / 60_000.0, now);
        /// <summary>Wishes and votes.</summary>
        public Bucket Actions { get; } = new(15, 0.5 / 1000.0, now);
    }

    private sealed class Wish(string id, Guest guest, Track track, long at)
    {
        public string Id { get; } = id;
        public Guest Guest { get; } = guest;
        public Track Track { get; } = track;
        public long At { get; } = at;
        public string Status { get; set; } = PartyWishStatus.Waiting;
        /// <summary>The host's queue had it: once it is gone from there, it was played or taken out.</summary>
        public bool Placed { get; set; }
        /// <summary>The guests who vote for it; who wished for it counts as the first.</summary>
        public HashSet<string> Voters { get; } = new(StringComparer.Ordinal) { guest.Id };
        public bool IsOpen => PartyWishStatus.IsOpen(Status);
    }

    /// <summary>So many at once, then a steady trickle.</summary>
    internal sealed class Bucket(double size, double perMs, long now)
    {
        private readonly double _size = size;
        private double _left = size;
        private long _at = now;

        public bool Take(long now)
        {
            _left = Math.Min(_size, _left + Math.Max(0, now - _at) * perMs);
            _at = now;
            if (_left < 1) return false;
            _left -= 1;
            return true;
        }

        /// <summary>Nothing was taken for so long that it is full again.</summary>
        public bool IsFull(long now) => _left + (now - _at) * perMs >= _size;
    }

    private readonly Lock _gate = new();
    private readonly TimeProvider _time;
    private readonly byte[] _keyHash;
    private readonly Dictionary<string, Guest> _guests = new(StringComparer.Ordinal);
    private readonly List<Wish> _wishes = [];
    /// <summary>The songs the host's searches found: a guest can only wish for one of these, by its reference.</summary>
    private readonly Dictionary<string, Track> _offered = new(StringComparer.Ordinal);
    private readonly Queue<string> _offeredOrder = new();
    private readonly Dictionary<string, Bucket> _joins = new(StringComparer.Ordinal), _wrongKeys = new(StringComparer.Ordinal), _requests = new(StringComparer.Ordinal);
    private PartyOptions _options;
    private PartyNow _now = new();
    private string _nowShape = "";
    private long _endsAt;
    private string? _ended;
    private int _guestCount;
    private int _wishCount;
    private long _version = 1;
    private TaskCompletionSource _moved = NewSignal();

    public PartyRoom(PartyOptions options, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        Key = Base64Url(RandomNumberGenerator.GetBytes(16));
        _keyHash = Hash(Key);
        _options = Checked(options);
        _endsAt = Now + _options.Hours * 3_600_000L;
    }

    /// <summary>The party's key, the part of the link after the <c>#</c>: browsers never send that part on their own, so
    /// it stands in no log and no Referer, and no other page can make a request with it.</summary>
    public string Key { get; }

    /// <summary>Guests, wishes, options: something the host sees changed.</summary>
    public event Action? Changed;

    /// <summary>The party ended, with a <see cref="PartyEndReasons"/>.</summary>
    public event Action<string>? Ended;

    private long Now => _time.GetUtcNow().ToUnixTimeMilliseconds();

    public bool IsOver
    {
        get
        {
            lock (_gate) return _ended is not null;
        }
    }

    // MARK: The host

    /// <summary>The party as the host sees it; the addresses are the server's to fill in.</summary>
    public PartyState State
    {
        get
        {
            lock (_gate)
            {
                return new PartyState
                {
                    Options = _options,
                    EndsAt = _endsAt,
                    Guests = _guests.Values.Select(g => new PartyGuest { Id = g.Id, Name = g.Name, Here = g.Here, Blocked = g.Blocked, Open = OpenOf(g) }).ToList(),
                    Wishes = _wishes.Select(w => new PartyWish
                    {
                        Id = w.Id,
                        GuestId = w.Guest.Id,
                        Guest = w.Guest.Name,
                        Track = w.Track,
                        Status = w.Status,
                        Votes = w.Voters.Count,
                        At = w.At,
                    }).ToList(),
                };
            }
        }
    }

    public static PartyOptions Checked(PartyOptions options) => options with
    {
        Limit = Math.Clamp(options.Limit, 0, MaxOpenPerGuest),
        Hours = Math.Clamp(options.Hours, 1, MaxHours),
    };

    /// <summary>Other rules from now on. Without the OK, wishes that wait for it go in; another length counts from now.</summary>
    public void SetOptions(PartyOptions options)
    {
        lock (_gate)
        {
            options = Checked(options);
            if (_ended is not null || options == _options) return;
            if (options.Hours != _options.Hours) _endsAt = Now + options.Hours * 3_600_000L;
            if (_options.Approve && !options.Approve)
                foreach (var wish in _wishes.Where(w => w.Status == PartyWishStatus.Waiting)) wish.Status = PartyWishStatus.Queued;
            _options = options;
            MovedLocked();
        }
        Changed?.Invoke();
    }

    /// <summary>What the host plays and what comes next. A wish the queue had and has no more was played, or the host took
    /// it out.</summary>
    public void SetNow(PartyNow now)
    {
        var changed = false;
        lock (_gate)
        {
            if (_ended is not null) return;
            now = now with { Queue = now.Queue.Take(MaxQueue).ToList() };
            var coming = now.Queue.Where(e => e.WishId is not null).Select(e => e.WishId!).ToHashSet(StringComparer.Ordinal);
            var playing = now.Current?.WishId;
            foreach (var wish in _wishes)
            {
                var status = wish.Status;
                if (wish.Id == playing) status = PartyWishStatus.Playing;
                else if (coming.Contains(wish.Id)) status = wish.IsOpen || status is PartyWishStatus.Playing or PartyWishStatus.Played ? PartyWishStatus.Queued : status;
                else if (status == PartyWishStatus.Playing) status = PartyWishStatus.Played;
                else if (status == PartyWishStatus.Queued && wish.Placed) status = PartyWishStatus.Removed;
                if (wish.Id == playing || coming.Contains(wish.Id)) wish.Placed = true;
                if (status == wish.Status) continue;
                wish.Status = status;
                changed = true;
            }
            _now = now;
            var shape = Shape(now);
            if (shape != _nowShape || changed)
            {
                _nowShape = shape;
                MovedLocked();
            }
        }
        if (changed) Changed?.Invoke();
    }

    private static string Shape(PartyNow now)
    {
        var text = new StringBuilder(now.IsPlaying ? "p" : "-").Append(now.Current?.Track.Id).Append(now.Current?.Track.Title).Append(now.Current?.WishId);
        foreach (var entry in now.Queue.Take(ShownQueue)) text.Append('|').Append(entry.Track.Id).Append(entry.Track.Title).Append(entry.WishId);
        return text.ToString();
    }

    /// <summary>A decision of the host (<see cref="PartyActions"/>). False: there is no such wish or guest (any more).</summary>
    public bool Act(string action, string id)
    {
        lock (_gate)
        {
            if (_ended is not null) return false;
            switch (action)
            {
                case PartyActions.Accept or PartyActions.Decline or PartyActions.Remove:
                    if (_wishes.Find(w => w.Id == id) is not { IsOpen: true } wish) return false;
                    if (action != PartyActions.Remove && wish.Status != PartyWishStatus.Waiting) return false;
                    wish.Status = action switch
                    {
                        PartyActions.Accept => PartyWishStatus.Queued,
                        PartyActions.Decline => PartyWishStatus.Declined,
                        _ => PartyWishStatus.Removed,
                    };
                    break;
                case PartyActions.Block or PartyActions.Unblock:
                    if (!_guests.TryGetValue(id, out var guest)) return false;
                    guest.Blocked = action == PartyActions.Block;
                    if (guest.Blocked)
                    {
                        foreach (var open in _wishes.Where(w => w.Guest == guest && w.IsOpen)) open.Status = PartyWishStatus.Removed;
                        foreach (var voted in _wishes.Where(w => w.Guest != guest)) voted.Voters.Remove(guest.Id);
                    }
                    break;
                default:
                    return false;
            }
            MovedLocked();
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Over: guests, names, wishes and keys are forgotten at once, and every page that is open hears of it.</summary>
    public void End(string reason)
    {
        lock (_gate)
        {
            if (_ended is not null) return;
            _ended = reason;
            _guests.Clear();
            _wishes.Clear();
            _offered.Clear();
            _offeredOrder.Clear();
            _joins.Clear();
            _wrongKeys.Clear();
            _requests.Clear();
            _now = new PartyNow();
            MovedLocked();
        }
        Ended?.Invoke(reason);
    }

    /// <summary>Called every few seconds: the party's time, and who is still here.</summary>
    public void Sweep()
    {
        bool over;
        var changed = false;
        lock (_gate)
        {
            if (_ended is not null) return;
            var now = Now;
            over = now >= _endsAt;
            foreach (var guest in _guests.Values)
            {
                var here = now - guest.SeenAt < AwayAfter.TotalMilliseconds;
                if (here == guest.Here) continue;
                guest.Here = here;
                changed = true;
            }
            foreach (var buckets in new[] { _joins, _wrongKeys, _requests })
                foreach (var address in buckets.Where(b => b.Value.IsFull(now)).Select(b => b.Key).ToList()) buckets.Remove(address);
        }
        if (over) End(PartyEndReasons.Time);
        else if (changed) Changed?.Invoke();
    }

    // MARK: Guests

    /// <summary>A request of any kind from this address: false when there are too many.</summary>
    public bool Allows(string source)
    {
        lock (_gate) return BucketLocked(_requests, source, 60, 10 / 1000.0).Take(Now);
    }

    private Bucket BucketLocked(Dictionary<string, Bucket> buckets, string source, double size, double perMs)
    {
        if (buckets.TryGetValue(source, out var bucket)) return bucket;
        return buckets[source] = new Bucket(size, perMs, Now);
    }

    /// <summary>The request has the party's key. Wrong ones are few per address, so the key can't be guessed.</summary>
    public void CheckKey(string? key, string source)
    {
        lock (_gate)
        {
            if (_ended is not null) throw new PartyRefusedException(PartyRefusals.Ended);
            if (key is { Length: > 0 and <= 64 } && CryptographicOperations.FixedTimeEquals(Hash(key), _keyHash)) return;
            var free = BucketLocked(_wrongKeys, source, WrongKeysPerAddress, WrongKeysPerAddress / 60_000.0).Take(Now);
            throw new PartyRefusedException(free ? PartyRefusals.Link : PartyRefusals.Slow);
        }
    }

    /// <summary>A new guest: their id, the key their page shows from now on, and the name as it stands.</summary>
    public (string Id, string Key, string Name) Join(string? name, string source)
    {
        string id, key, shown;
        lock (_gate)
        {
            CheckOpenLocked();
            shown = CleanName(name);
            if (shown.Length == 0) throw new PartyRefusedException(PartyRefusals.Name);
            // A blocked guest doesn't come back under another name. (Where several share one address, such as behind a
            // guest router, only the blocked one stays out.)
            if (_guests.Values.Any(g => g.Blocked && g.Source == source) && !_guests.Values.Any(g => !g.Blocked && g.Source == source))
                throw new PartyRefusedException(PartyRefusals.Blocked);
            if (!BucketLocked(_joins, source, JoinsPerAddress, JoinsPerAddress / 600_000.0).Take(Now)) throw new PartyRefusedException(PartyRefusals.Slow);
            if (_guests.Count >= MaxGuests)
            {
                // Someone who left, without a wish that still waits, makes room.
                var gone = _guests.Values.Where(g => !g.Here && !g.Blocked && OpenOf(g) == 0).MinBy(g => g.SeenAt)
                    ?? throw new PartyRefusedException(PartyRefusals.Full);
                _guests.Remove(gone.Id);
            }
            shown = Unique(shown);
            id = "g" + (++_guestCount).ToString(CultureInfo.InvariantCulture);
            key = Base64Url(RandomNumberGenerator.GetBytes(16));
            _guests[id] = new Guest(id, Hash(key), shown, source, Now);
        }
        Changed?.Invoke();
        return (id, key, shown);
    }

    /// <summary>Two guests called Anna: the second is "Anna 2".</summary>
    private string Unique(string name)
    {
        var taken = _guests.Values.Select(g => g.Name).ToHashSet(StringComparer.InvariantCultureIgnoreCase);
        if (!taken.Contains(name)) return name;
        for (var n = 2; ; n++)
        {
            var number = " " + n.ToString(CultureInfo.InvariantCulture);
            var candidate = Cut(name, MaxNameLength - number.Length).TrimEnd() + number;
            if (!taken.Contains(candidate)) return candidate;
        }
    }

    /// <summary>A name as it may be shown: one line, no control, direction or other invisible characters, 24 at most.</summary>
    internal static string CleanName(string? name)
    {
        if (name is null) return "";
        if (name.Length > 200) name = name[..200];
        var text = new StringBuilder();
        foreach (var rune in name.EnumerateRunes())
        {
            switch (Rune.GetUnicodeCategory(rune))
            {
                // The joiner holds emoji together (a family is four people and three joiners).
                case UnicodeCategory.Format when rune.Value == 0x200D && text.Length > 0:
                    text.Append(rune);
                    continue;
                case UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse
                    or UnicodeCategory.OtherNotAssigned or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator:
                    continue;
                case UnicodeCategory.SpaceSeparator:
                    if (text.Length > 0 && text[^1] != ' ') text.Append(' ');
                    continue;
                default:
                    if (rune.Value != 0xFFFD) text.Append(rune);
                    continue;
            }
        }
        var clean = Cut(text.ToString().Trim(), MaxNameLength).TrimEnd();
        // Only marks and joiners: nothing anyone could read.
        return clean.EnumerateRunes().Any(r => Rune.IsLetterOrDigit(r) || Rune.IsSymbol(r) || Rune.IsPunctuation(r)) ? clean : "";
    }

    /// <summary>At most so many characters, none of them cut apart.</summary>
    private static string Cut(string text, int length)
    {
        if (text.Length <= length) return text;
        var elements = StringInfo.GetTextElementEnumerator(text);
        var end = 0;
        while (elements.MoveNext())
        {
            var next = elements.ElementIndex + elements.GetTextElement().Length;
            if (next > length) break;
            end = next;
        }
        return text[..end];
    }

    private void CheckOpenLocked()
    {
        if (_ended is not null) throw new PartyRefusedException(PartyRefusals.Ended);
    }

    /// <summary>The guest whose page sent <paramref name="key"/>, who is here now.</summary>
    private Guest GuestLocked(string? key)
    {
        CheckOpenLocked();
        if (key is not { Length: > 0 and <= 64 }) throw new PartyRefusedException(PartyRefusals.Join);
        var hash = Hash(key);
        Guest? found = null;
        foreach (var guest in _guests.Values)
            if (CryptographicOperations.FixedTimeEquals(guest.KeyHash, hash)) found = guest;
        if (found is null) throw new PartyRefusedException(PartyRefusals.Join);
        if (found.Blocked) throw new PartyRefusedException(PartyRefusals.Blocked);
        found.SeenAt = Now;
        return found;
    }

    private int OpenOf(Guest guest) => _wishes.Count(w => w.Guest == guest && w.IsOpen);

    /// <summary>A search is about to be made for this guest.</summary>
    public void CountSearch(string? guestKey)
    {
        lock (_gate)
        {
            if (!GuestLocked(guestKey).Searches.Take(Now)) throw new PartyRefusedException(PartyRefusals.Slow);
        }
    }

    /// <summary>What a search found, kept so that it can be wished for. Each gets a short reference; the guests never see
    /// the songs' own ids, and can't make one up.</summary>
    public List<PartySong> Offer(string? guestKey, IReadOnlyList<Track> tracks)
    {
        lock (_gate)
        {
            GuestLocked(guestKey);
            var songs = new List<PartySong>(tracks.Count);
            foreach (var track in tracks)
            {
                var reference = ReferenceOf(track);
                if (_offered.TryAdd(reference, track)) _offeredOrder.Enqueue(reference);
                songs.Add(Song(track) with { Ref = reference, Coming = IsComing(track) ? true : null });
            }
            while (_offered.Count > MaxOffered) _offered.Remove(_offeredOrder.Dequeue());
            return songs;
        }
    }

    private string ReferenceOf(Track track) =>
        Base64Url(HMACSHA256.HashData(_keyHash, Encoding.UTF8.GetBytes(track.Provider + "\n" + track.Id)).AsSpan(0, 12));

    private static bool Same(Track a, Track b) => a.Id == b.Id && a.Provider == b.Provider;

    private bool IsComing(Track track) =>
        (_now.Current is { } current && Same(current.Track, track)) || _now.Queue.Take(ShownQueue).Any(e => Same(e.Track, track))
        || _wishes.Any(w => w.Status is PartyWishStatus.Queued or PartyWishStatus.Playing && Same(w.Track, track));

    /// <summary>A wish. A song someone wished for before isn't queued twice: the guest votes for it. Returns the wish's
    /// status, or <c>vote</c>.</summary>
    public string MakeWish(string? guestKey, string? reference)
    {
        string result;
        lock (_gate)
        {
            var guest = GuestLocked(guestKey);
            if (!guest.Actions.Take(Now)) throw new PartyRefusedException(PartyRefusals.Slow);
            if (reference is null || !_offered.TryGetValue(reference, out var track)) throw new PartyRefusedException(PartyRefusals.Gone);
            if (_wishes.FindLast(w => w.IsOpen && Same(w.Track, track)) is { } same)
            {
                if (!_options.Votes || !same.Voters.Add(guest.Id)) throw new PartyRefusedException(PartyRefusals.Already);
                result = "vote";
            }
            else
            {
                if (IsComing(track)) throw new PartyRefusedException(PartyRefusals.Already);
                if (_wishes.Any(w => w.Status == PartyWishStatus.Declined && Same(w.Track, track))) throw new PartyRefusedException(PartyRefusals.Declined);
                var limit = _options.Limit == 0 ? MaxOpenPerGuest : _options.Limit;
                if (OpenOf(guest) >= limit) throw new PartyRefusedException(PartyRefusals.Limit);
                if (_wishes.Count(w => w.IsOpen) >= MaxOpen) throw new PartyRefusedException(PartyRefusals.Full);
                var wish = new Wish("w" + (++_wishCount).ToString(CultureInfo.InvariantCulture), guest, track, Now)
                {
                    Status = _options.Approve ? PartyWishStatus.Waiting : PartyWishStatus.Queued,
                };
                _wishes.Add(wish);
                if (_wishes.Count > MaxWishesKept && _wishes.FindIndex(w => !w.IsOpen && w.Status != PartyWishStatus.Playing) is >= 0 and var old) _wishes.RemoveAt(old);
                result = wish.Status;
            }
            MovedLocked();
        }
        Changed?.Invoke();
        return result;
    }

    /// <summary>One vote per guest and wish; the one who wished for it keeps theirs.</summary>
    public void Vote(string? guestKey, string? wishId, bool on)
    {
        lock (_gate)
        {
            var guest = GuestLocked(guestKey);
            if (!guest.Actions.Take(Now)) throw new PartyRefusedException(PartyRefusals.Slow);
            if (!_options.Votes || _wishes.Find(w => w.Id == wishId) is not { Status: PartyWishStatus.Queued } wish) throw new PartyRefusedException(PartyRefusals.Gone);
            if (wish.Guest == guest || !(on ? wish.Voters.Add(guest.Id) : wish.Voters.Remove(guest.Id))) return;
            MovedLocked();
        }
        Changed?.Invoke();
    }

    /// <summary>The guest takes a wish of their own back.</summary>
    public void Withdraw(string? guestKey, string? wishId)
    {
        lock (_gate)
        {
            var guest = GuestLocked(guestKey);
            if (!guest.Actions.Take(Now)) throw new PartyRefusedException(PartyRefusals.Slow);
            if (_wishes.Find(w => w.Id == wishId) is not { IsOpen: true } wish || wish.Guest != guest) throw new PartyRefusedException(PartyRefusals.Gone);
            wish.Status = PartyWishStatus.Withdrawn;
            MovedLocked();
        }
        Changed?.Invoke();
    }

    /// <summary>What the guest's page shows, once it differs from version <paramref name="seen"/>, or after
    /// <paramref name="wait"/>.</summary>
    public async Task<PartyView> ViewAsync(string? guestKey, long seen, TimeSpan wait, CancellationToken ct)
    {
        Task moved;
        var back = false;
        PartyView? view = null;
        lock (_gate)
        {
            var guest = GuestLocked(guestKey);
            if (!guest.Here) back = guest.Here = true;
            if (seen != _version) view = ViewLocked(guest);
            moved = _moved.Task;
        }
        if (back) Changed?.Invoke();
        if (view is not null) return view;
        try
        {
            await moved.WaitAsync(wait, _time, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
        lock (_gate) return ViewLocked(GuestLocked(guestKey));
    }

    private PartyView ViewLocked(Guest guest)
    {
        PartySong Entry(PartyQueueEntry entry)
        {
            var song = Song(entry.Track);
            if (entry.WishId is not { } id || _wishes.Find(w => w.Id == id) is not { } wish) return song;
            return song with
            {
                Wish = wish.Id,
                By = wish.Guest.Name,
                Mine = wish.Guest == guest ? true : null,
                Votes = _options.Votes ? wish.Voters.Count : null,
                Voted = _options.Votes && wish.Voters.Contains(guest.Id) ? true : null,
            };
        }
        var limit = _options.Limit == 0 ? MaxOpenPerGuest : _options.Limit;
        return new PartyView
        {
            V = _version,
            Me = guest.Name,
            Approve = _options.Approve,
            Voting = _options.Votes,
            Limit = limit,
            Left = Math.Max(0, limit - OpenOf(guest)),
            Playing = _now.IsPlaying,
            Now = _now.Current is { } current ? Entry(current) : null,
            Queue = _now.Queue.Take(ShownQueue).Select(Entry).ToList(),
            Wishes = _wishes.Where(w => w.Guest == guest && w.Status is not PartyWishStatus.Withdrawn).TakeLast(20).Reverse()
                .Select(w => Song(w.Track) with { Wish = w.Id, Status = w.Status, Votes = _options.Votes ? w.Voters.Count : null }).ToList(),
        };
    }

    private static PartySong Song(Track track) => new()
    {
        Title = track.Title,
        Artist = string.Join(", ", track.Artists.Select(a => a.Name)),
        // The covers come from the music service, over HTTPS only.
        Art = track.ArtworkUrl is { } art && art.StartsWith("https://", StringComparison.Ordinal) ? art : null,
        Ms = track.DurationMs,
    };

    // MARK: Helpers

    private void MovedLocked()
    {
        _version++;
        var moved = _moved;
        _moved = NewSignal();
        moved.TrySetResult();
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static byte[] Hash(string key) => SHA256.HashData(Encoding.UTF8.GetBytes(key));

    private static string Base64Url(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
