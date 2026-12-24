using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

/// <summary>Smart Downloads (off by default; SmartDownloader.swift): keeps what plays next, the songs played most, the
/// newest likes and chosen playlists offline, up to a limit; <see cref="SmartDownloads"/> decides which. One song at a time
/// with minutes in between, only on a connection that isn't metered, not on a low battery, and hours after YouTube asked for
/// a break. When space is needed, only songs it saved itself go. UI thread.</summary>
public sealed class SmartDownloader
{
    public enum State { Off, Offline, Metered, Battery, Paused, BotCheck, Resting, Busy, Loading, Waiting, UpToDate, Nothing, NoSpace }

    /// <summary>Lasting: the song can't be saved (no copy, removed, age-restricted). Passing: the connection or the service,
    /// not the song's fault.</summary>
    internal enum Failure { BotCheck, Disk, Lasting, Passing }

    private const double ListAge = 12 * 3600, ListRetry = 3600;
    /// <summary>The newest songs of a list that are kept in mind.</summary>
    private const int ListSongs = 1000;

    private sealed record SongList(double At, List<Track> Tracks);

    private readonly DownloadCenter _center;
    private readonly AppModel _model;
    private readonly JsonFileStore<SmartDownloads.Record> _file;
    private readonly SmartDownloads.Record _record;
    private readonly string _listsPath;
    private Dictionary<string, SongList>? _lists;
    /// <summary>Lists that couldn't be loaded, and when they're asked for again.</summary>
    private readonly Dictionary<string, double> _listRetry = [];
    private DispatcherTimer? _timer;
    private bool _stepping, _started;
    /// <summary>Nothing changes before: which songs are wanted isn't worked out again, and this is what's the matter.</summary>
    private (double Until, State State, string Detail) _quiet;
    /// <summary>Songs went because they had to: the phone may take a moment to show it.</summary>
    private double _trimmedAt;

    internal SmartDownloader(DownloadCenter center, AppModel model)
    {
        (_center, _model) = (center, model);
        _file = new JsonFileStore<SmartDownloads.Record>(Path.Combine(center.Store.Folder, "smart-downloads.json"), bytes => SmartDownloads.Decode(Encoding.UTF8.GetString(bytes)));
        _listsPath = Path.Combine(center.Store.Folder, "smart-downloads-lists.json");
        SmartDownloads.Record? saved = null;
        try { saved = _file.Load(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("smart downloads", e); }
        _record = saved ?? new SmartDownloads.Record();
    }

    private static double Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
    private MobileSettings Settings => _model.Settings;

    /// <summary>Your Mix of the day, while the app makes one; its switch only shows then.</summary>
    public Func<IReadOnlyList<Track>>? DailyMix { get; set; }

    // MARK: Settings

    public bool IsOn
    {
        get => Settings.SmartDownloads;
        set
        {
            if (Settings.SmartDownloads == value) return;
            Settings.SmartDownloads = value;
            SettingsChanged();
            Watch();
        }
    }

    /// <summary>What the songs may take, in GB.</summary>
    public int Limit
    {
        get => SmartDownloads.Limit(Settings.SmartLimit);
        set
        {
            Settings.SmartLimit = value;
            SettingsChanged();
        }
    }

    public long LimitBytes => Limit * 1_000_000_000L;

    public IReadOnlyList<string> Sources => SmartDownloads.ReadSources(Settings.SmartSources);

    public void SetSource(string source, bool on)
    {
        var now = Sources;
        Settings.SmartSources = [.. SmartDownloads.AllSources.Where(s => s == source ? on : now.Contains(s))];
        SettingsChanged();
    }

    public IReadOnlyList<KeptCollection> Playlists => Settings.SmartPlaylists;

    public void SetPlaylists(IEnumerable<KeptCollection> playlists)
    {
        Settings.SmartPlaylists = [.. playlists.DistinctBy(p => p.Id)];
        SettingsChanged();
    }

    /// <summary>A restored backup's settings.</summary>
    public void Restore(bool on, int limit, IEnumerable<string> sources, IEnumerable<KeptCollection> playlists)
    {
        Settings.SmartLimit = limit;
        Settings.SmartSources = [.. sources];
        SetPlaylists(playlists);
        IsOn = on;
    }

    private void SettingsChanged()
    {
        Settings.Save();
        _quiet.Until = _trimmedAt = 0;
        _center.Raise();
        Step();
    }

    // MARK: What is there

    public bool IsSmart(Track track) => _record.Songs.Contains(DownloadStore.SongId(track));

    /// <summary>The ids of all of them, for whoever asks about a whole list of songs.</summary>
    public HashSet<string> Ids => _record.Songs.ToHashSet(StringComparer.Ordinal);

    private IEnumerable<DownloadedSong> Saved => _record.Songs.Select(_center.Get).OfType<DownloadedSong>();
    public int Count => Saved.Count();
    public long Bytes => Saved.Sum(s => s.Bytes);

    /// <summary>What it's doing or waiting for, and the song or the time that belongs to it.</summary>
    public (State State, string Detail) Status { get; private set; } = (State.Off, "");

    // MARK: What the listener does

    /// <summary>The listener (or a setting of theirs) wants these: they stay, whatever the limit.</summary>
    internal bool Claim(IEnumerable<Track> tracks)
    {
        if (!_record.Claim(tracks.Select(DownloadStore.SongId))) return false;
        _quiet.Until = 0;
        Save();
        return true;
    }

    /// <summary>Keep Download.</summary>
    public void Keep(IReadOnlyList<Track> tracks)
    {
        if (!Claim(tracks)) return;
        _center.Raise();
        _model.Show(L.F("“%@” stays downloaded", tracks.Count == 1 ? tracks[0].DisplayTitle : L.F("%lld songs", tracks.Count)), "arrow.down.circle.fill");
    }

    /// <summary>The listener removed these downloads or stopped this one: not again by themselves.</summary>
    internal void Decline(IReadOnlyList<Track> tracks)
    {
        var ours = Ids;
        var gone = tracks.Select(DownloadStore.SongId).Where(id => IsOn || ours.Contains(id)).ToList();
        if (gone.Count == 0) return;
        foreach (var id in gone) _record.Decline(id);
        _quiet.Until = 0;
        Save();
    }

    /// <summary>Cancel All, Remove All: nothing starts by itself for an hour.</summary>
    internal void Rest(bool removed = false)
    {
        if (!IsOn && _record.Songs.Count == 0) return;
        if (removed) _record.Songs.Clear();
        _record.Rest(SmartDownloads.StopRest, Now);
        Save();
    }

    /// <summary>A song was liked: it counts as the newest one at once.</summary>
    internal void Liked(Track track)
    {
        if (!IsOn || _lists is null || track.Extra.ContainsKey("substituteFor")) return;
        if (_lists.GetValueOrDefault(LikedKey(track.Provider)) is not { } list || list.Tracks.Any(t => t.Id == track.Id)) return;
        list.Tracks.Insert(0, track);
        _quiet.Until = 0;
    }

    /// <summary>Removes every song saved this way, and turns it off.</summary>
    public void RemoveAll()
    {
        IsOn = false;
        _center.Drop([.. _record.Songs]);
        _record.Songs.Clear();
        Save();
        _center.Raise();
    }

    // MARK: What became of a song

    internal void Finished(string id)
    {
        _record.Saved(id);
        Save();
    }

    internal void Failed(string id, Failure why)
    {
        switch (why)
        {
            case Failure.BotCheck: _record.Rest(SmartDownloads.BotRest, Now); break;
            case Failure.Disk: _record.Rest(SmartDownloads.StopRest, Now); break;
            default: _record.Fail(id, lasting: why == Failure.Lasting, Now); break;
        }
        Save();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(_center.Store.Folder);
            _file.Save(Encoding.UTF8.GetBytes(SmartDownloads.Encode(_record)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("smart downloads", e); }
    }

    // MARK: Running

    /// <summary>Once the services restored their sign-ins.</summary>
    internal void Start()
    {
        _started = true;
        // Songs that went another way aren't remembered, unless the list of downloads couldn't be read in full: theirs may be
        // back at the next start.
        if (_center.Store.Problem is null && _record.Songs.RemoveAll(id => _center.Get(id) is null) > 0) Save();
        Watch();
    }

    /// <summary>A look a minute while it is on; nothing at all while it is off.</summary>
    private void Watch()
    {
        if (!IsOn)
        {
            _timer?.Stop();
            _center.DropSmart();
            Say(State.Off);
            return;
        }
        if (!_started) return;
        if (_timer is null)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _timer.Tick += (_, _) => Step();
        }
        _timer.Start();
        Step();
    }

    private void Say(State state, string detail = "")
    {
        if (Status == (state, detail)) return;
        Status = (state, detail);
        _center.Raise();
    }

    /// <summary>Why nothing may be loaded now, if so.</summary>
    private (State, string)? Hold()
    {
        if (!_center.IsOnline) return (State.Offline, "");
        if (_center.IsMetered) return (State.Metered, "");
        var (level, charging, saving) = Platform.Current.Battery;
        if (!SmartDownloads.BatteryAllows(level, charging, saving)) return (State.Battery, "");
        if (_center.IsPaused) return (State.Paused, "");
        if (YouTubeBotCheck.PausedUntil is { } pause) return (State.BotCheck, Clock(pause.ToUnixTimeSeconds()));
        return null;
    }

    private static string Clock(double at) => DateTimeOffset.FromUnixTimeSeconds((long)at).ToLocalTime().ToString("t", L.Culture);

    internal async void Step()
    {
        if (_stepping || !IsOn || !_started) return;
        _stepping = true;
        try { await StepAsync(); }
        catch (Exception e) { Log.Error("smart downloads", e); }
        finally { _stepping = false; }
    }

    private async Task StepAsync()
    {
        await TrimAsync();
        if (!IsOn) return;
        if (Hold() is var (state, detail))
        {
            // Now metered or on a low battery: the song that is loading stops, too.
            if (state is State.Metered or State.Battery) _center.DropSmart();
            if (state == State.BotCheck && Status.State != State.BotCheck)
            {
                // Whoever met it: a song that hasn't begun isn't asked for, and the next one only hours later.
                _center.DropSmart(onlyWaiting: true);
                _record.Rest(SmartDownloads.BotRest, Now);
                Save();
            }
            Say(state, detail);
            return;
        }
        if (_center.PendingCount > 0)
        {
            if (_center.LoadingSmart is { } loading) Say(State.Loading, loading.DisplayTitle);
            else Say(State.Busy);
            return;
        }
        // A list a time: a few pages every minute at the most.
        if (DueList() is { } due)
        {
            if (Status.State == State.Off) Say(State.Waiting);
            await LoadAsync(due);
            if (!IsOn || Hold() is not null || _center.PendingCount > 0) return;
        }
        if (_record.NextAt(isFull: false) is var next && next > Now)
        {
            Say(_record.RestUntil > Now ? State.Resting : State.Waiting, Clock(next));
            return;
        }
        if (_quiet.Until > Now)
        {
            Say(_quiet.State, _quiet.Detail);
            return;
        }
        var (order, songs) = await OrderAsync();
        if (!IsOn || Hold() is not null || _center.PendingCount > 0) return;
        if (order.Count == 0)
        {
            Say(State.Nothing);
            return;
        }
        var ours = Ids;
        var manual = _center.SavedSongs.Select(s => s.Id).Where(id => !ours.Contains(id)).ToHashSet(StringComparer.Ordinal);
        var plan = SmartDownloads.Decide(order, Sizes, manual, Held(), LimitBytes, FreeBytes);
        if (plan.IsFull && _record.NextAt(isFull: true) is var later && later > Now)
        {
            _quiet = (later, State.Waiting, Clock(later));
            Say(_quiet.State, _quiet.Detail);
            return;
        }
        Remove(plan.Remove, plan.IsFull ? "another" : "the limit");
        if (plan.Load is not { } load)
        {
            _quiet = (Now + 600, plan.NoSpace ? State.NoSpace : State.UpToDate, "");
            Say(_quiet.State);
            return;
        }
        _record.StartedAt = Now;
        Save();
        Say(State.Loading, songs[load].DisplayTitle);
        _center.StartSmart(songs[load]);
    }

    /// <summary>What has to go at once does, whatever saving waits for: the limit was lowered, or the phone is filling up.</summary>
    private async Task TrimAsync()
    {
        var now = Now;
        if (_record.Songs.Count == 0 || (_trimmedAt <= now && now - _trimmedAt < 300)) return;
        if (!SmartDownloads.IsOver(Sizes, Held(), LimitBytes, FreeBytes)) return;
        var (order, _) = await OrderAsync();
        if (!IsOn) return;
        _trimmedAt = now;
        Remove(SmartDownloads.Surplus(order, Sizes, Held(), LimitBytes, FreeBytes), "the limit");
    }

    private List<SmartDownloads.Song> Sizes => [.. Saved.Select(s => new SmartDownloads.Song(s.Id, s.Bytes))];
    /// <summary>Unknown: only the limit counts.</summary>
    private static long FreeBytes => Platform.Current.FreeBytes ?? long.MaxValue / 4;

    internal void Remove(IReadOnlyList<string> ids, string why)
    {
        if (ids.Count == 0) return;
        foreach (var id in ids) _record.Dropped(id);
        _center.Drop(ids);
        Save();
        _center.Raise();
        Log.Info($"smart downloads: {ids.Count} songs removed for {why}");
    }

    /// <summary>The songs that play now or next: their files stay.</summary>
    private HashSet<string> Held()
    {
        var held = _model.Player.UpNext.Take(2).Select(e => DownloadStore.SongId(e.Track)).ToHashSet(StringComparer.Ordinal);
        if (_model.Player.Current is { } current) held.Add(DownloadStore.SongId(current));
        return held;
    }

    // MARK: Which songs

    private async Task<(List<SmartDownloads.Song> Order, Dictionary<string, Track> Songs)> OrderAsync()
    {
        var sources = Sources;
        var player = _model.Player;
        // A private session leaves no trace, also not in the downloads.
        List<Track> next = sources.Contains(SmartDownloads.Next) && !_model.IsPrivateNow
            ? [.. new[] { player.Current }.OfType<Track>().Concat(player.UpNext.Take(SmartDownloads.NextSongs).Select(e => e.Track)).Select(SmartDownloads.Chosen)] : [];
        List<PlayLog.Play> plays = [.. _model.PlayLog.Plays];
        IReadOnlyList<Track> mix = sources.Contains(SmartDownloads.DailyMix) ? DailyMix?.Invoke() ?? [] : [];
        List<List<Track>> liked = [.. Lists.Where(l => l.Key.StartsWith("liked:", StringComparison.Ordinal)).OrderBy(l => l.Key, StringComparer.Ordinal).Select(l => l.Value.Tracks.ToList())];
        List<List<Track>> playlists = sources.Contains(SmartDownloads.Playlists) ? [.. Playlists.Select(SongsOf).OfType<IReadOnlyList<Track>>().Select(l => l.ToList())] : [];
        var now = Now;
        var leftOut = _record.Declined.Concat(_record.Failed.Where(f => f.Value > now).Select(f => f.Key)).Concat(_center.Rests.RestingIds()).ToHashSet(StringComparer.Ordinal);
        var services = _model.Providers.Select(p => p.Id).ToHashSet();
        // A song liked on several services is saved once.
        var declined = _record.Declined.ToHashSet(StringComparer.Ordinal);
        var copies = !sources.Contains(SmartDownloads.Liked) ? [] : await _center.CopiesAsync([.. liked.SelectMany(l => l).Where(t => t.IsPlayable
            && !(t.Duration > SmartDownloads.Longest) && services.Contains(t.Provider) && (!leftOut.Contains(t.Id) || declined.Contains(t.Id)))], declined);
        return await Task.Run(() =>
        {
            var songs = new Dictionary<string, Track>(StringComparer.Ordinal);
            List<string> Ids(IEnumerable<Track> tracks)
            {
                var ids = new List<string>();
                foreach (var track in tracks)
                {
                    if (!track.IsPlayable || track.Duration > SmartDownloads.Longest || !services.Contains(track.Provider) || leftOut.Contains(track.Id)) continue;
                    songs.TryAdd(track.Id, track);
                    ids.Add(track.Id);
                }
                return ids;
            }
            var first = Ids(next);
            var loved = liked.Select(l => (IReadOnlyList<string>)Ids(l)).ToList();
            var lovedIds = loved.SelectMany(l => l).ToHashSet(StringComparer.Ordinal);
            var recent = plays.Where(p => now - p.At.ToUnixTimeSeconds() < 181 * 86_400 && !ImportedSong.IsNameOnly(p.Track))
                .Select(p => (Song: SmartDownloads.Chosen(p.Track), At: (double)p.At.ToUnixTimeSeconds())).ToList();
            var allowed = Ids(recent.Select(p => p.Song)).ToHashSet(StringComparer.Ordinal);
            var heard = SmartDownloads.Heard(recent.Where(p => allowed.Contains(p.Song.Id)).Select(p => (p.Song.Id, p.At)), now);
            var chosen = SmartDownloads.Turns([.. playlists.Select(l => SmartDownloads.Playlist(Ids(l), heard, lovedIds))]);
            var order = SmartDownloads.Turns([[.. first, .. SmartDownloads.Turns([
                sources.Contains(SmartDownloads.Played) ? heard : [],
                Ids(mix.Select(SmartDownloads.Chosen)),
                sources.Contains(SmartDownloads.Liked) ? [.. SmartDownloads.Turns([.. loved.Select(l => l.Where(id => !copies.Contains(id)).ToList())]).Take(200)] : [],
                chosen])]]);
            return (order.Select(id => new SmartDownloads.Song(id, SmartDownloads.Estimate(songs[id].Duration))).ToList(), songs);
        });
    }

    private IReadOnlyList<Track>? SongsOf(KeptCollection playlist) =>
        playlist.Kind == "mix" ? Guid.TryParse(playlist.ProviderID, out var id) ? _model.Mixes.Get(id)?.Tracks : null : Lists.GetValueOrDefault(playlist.Id)?.Tracks;

    private static string LikedKey(ProviderId service) => "liked:" + service.RawValue();

    // MARK: The services' lists

    /// <summary>The liked songs and playlists as last loaded, kept on the phone so a restart doesn't ask for them again.</summary>
    private Dictionary<string, SongList> Lists
    {
        get
        {
            if (_lists is not null) return _lists;
            _lists = [];
            try
            {
                if (File.Exists(_listsPath) && JsonNode.Parse(File.ReadAllText(_listsPath)) is JsonObject root)
                    foreach (var (key, node) in root)
                        if (node is JsonObject list && list["tracks"] is JsonArray tracks)
                            _lists[key] = new SongList(list["at"]?.GetValue<double>() ?? 0,
                                [.. tracks.Select(t => t is null ? null : OpenMusicJson.Deserialize(t.ToJsonString(), OpenMusicJsonContext.Default.Track)).OfType<Track>()]);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or FormatException)
            {
                _lists = []; // asked for again
            }
            return _lists;
        }
    }

    /// <summary>The next list that is missing or too old.</summary>
    private string? DueList()
    {
        var sources = Sources;
        var wanted = new List<string>();
        // Also for playlists: their liked songs come first.
        if (sources.Contains(SmartDownloads.Liked) || (sources.Contains(SmartDownloads.Playlists) && Playlists.Count > 0))
            wanted.AddRange(_model.Providers.Where(p => p.IsSignedIn && p.Capabilities.HasFlag(ProviderCapabilities.Like)).Select(p => LikedKey(p.Id)));
        if (sources.Contains(SmartDownloads.Playlists)) wanted.AddRange(Playlists.Where(p => p.Kind != "mix").Select(p => p.Id));
        var now = Now;
        var known = Lists;
        foreach (var gone in known.Keys.Where(k => !wanted.Contains(k)).ToList()) known.Remove(gone);
        return wanted.FirstOrDefault(k => _listRetry.GetValueOrDefault(k) < now && now - (known.GetValueOrDefault(k)?.At ?? 0) > ListAge);
    }

    private async Task LoadAsync(string key)
    {
        _listRetry[key] = Now + ListRetry;
        IReadOnlyList<Track>? tracks;
        if (Playlists.FirstOrDefault(p => p.Id == key) is { } playlist) tracks = await _center.SongsOfAsync(playlist, CancellationToken.None);
        else tracks = _model.Providers.FirstOrDefault(p => LikedKey(p.Id) == key) is { } service ? await NewestLikedAsync(service) : null;
        if (tracks is null) return;
        var lists = Lists;
        lists[key] = new SongList(Now, [.. key.StartsWith("liked:", StringComparison.Ordinal) ? tracks : tracks.TakeLast(ListSongs)]);
        _listRetry.Remove(key);
        _quiet.Until = 0;
        var root = new JsonObject();
        foreach (var (name, list) in lists)
            root[name] = new JsonObject
            {
                ["at"] = list.At,
                ["tracks"] = new JsonArray([.. list.Tracks.Select(t => JsonNode.Parse(OpenMusicJson.Serialize(t, OpenMusicJsonContext.Default.Track)))]),
            };
        try
        {
            Directory.CreateDirectory(_center.Store.Folder);
            await File.WriteAllTextAsync(_listsPath + ".tmp", root.ToJsonString());
            File.Move(_listsPath + ".tmp", _listsPath, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("smart downloads' lists", e); }
    }

    /// <summary>The newest liked songs of a service: its first three pages.</summary>
    private static async Task<IReadOnlyList<Track>?> NewestLikedAsync(IMusicProvider service)
    {
        var all = new List<Track>();
        string? next = null;
        for (var page = 0; page < 3 && (page == 0 || next is not null); page++)
        {
            try
            {
                var loaded = await service.LibraryAsync(LibraryKind.LikedSongs, next);
                all.AddRange(loaded.Items.OfType<MediaItem.TrackItem>().Select(t => t.Track));
                next = loaded.Continuation;
            }
            catch (Exception e)
            {
                Log.Error("smart downloads' liked songs", e);
                return all.Count > 0 ? all : null;
            }
        }
        return all;
    }
}

/// <summary>Smart Downloads use the same line as every download, one song at a time behind all others.</summary>
public sealed partial class DownloadCenter
{
    internal Track? LoadingSmart => _queue.Smart?.Track;

    internal void StartSmart(Track track)
    {
        if (!_queue.EnqueueSmart(track)) return;
        _inLine = null;
        Pump();
        Raise();
    }

    /// <summary>Stops the song that is being saved by itself; it may come again later.</summary>
    internal void DropSmart(bool onlyWaiting = false)
    {
        if (_queue.Smart is not { } job || (onlyWaiting && _active.ContainsKey(job.Id))) return;
        Stop(job.Id);
        Pump();
        Raise();
    }
}
