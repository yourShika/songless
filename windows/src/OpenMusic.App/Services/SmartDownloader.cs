using System.Text.Json.Nodes;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Windows.System.Power;

namespace OpenMusic.App.Services;

/// <summary>
/// Smart Downloads (off by default; iOS <c>SmartDownloader</c>): keeps what plays next, the songs played most, the newest
/// likes and chosen playlists offline, up to a limit (<see cref="SmartDownloads"/> decides). One song at a time with
/// minutes in between, only on a connection that isn't metered, not on a low battery, not while a full-screen game runs,
/// and after YouTube's bot check only hours later. When space is needed, only songs it saved itself go. Smart playlists that
/// are kept downloaded are saved this way too, also while Smart Downloads is off. UI thread.
/// </summary>
public sealed class SmartDownloader
{
    public enum State { Off, Offline, Metered, Battery, Game, BotCheck, Resting, Busy, Loading, Waiting, UpToDate, Nothing, NoSpace }

    /// <summary>Lasting: the song can't be saved (no copy, removed, age-restricted). Passing: the connection or the service,
    /// not the song's fault.</summary>
    internal enum Failure { BotCheck, Disk, Lasting, Passing }

    private const string FileName = "smart-downloads.json", ListsFileName = "smart-downloads-lists.json";
    private const double ListAge = 12 * 3600, ListRetry = 3600;
    /// <summary>The newest songs of a list that are kept in mind.</summary>
    private const int ListSongs = 1000;

    private sealed record SongList(double At, List<Track> Tracks);

    private readonly DownloadCenter _center;
    private readonly AppServices _services;
    private readonly JsonFileStore<SmartDownloads.Record> _file;
    private readonly SmartDownloads.Record _record;
    private readonly string _listsPath;
    private Dictionary<string, SongList>? _lists;
    /// <summary>Lists that couldn't be loaded, and when they're asked for again.</summary>
    private readonly Dictionary<string, double> _listRetry = [];
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _timer;
    private bool _stepping, _started;
    /// <summary>Nothing changes before: which songs are wanted isn't worked out again, and this is what's the matter.</summary>
    private (double Until, State State, string Detail) _quiet;
    /// <summary>Songs went because they had to: the disk may take a moment to show it.</summary>
    private double _trimmedAt;

    internal SmartDownloader(DownloadCenter center, AppServices services)
    {
        _center = center;
        _services = services;
        _file = new JsonFileStore<SmartDownloads.Record>(Path.Combine(center.Store.Folder, FileName), bytes => SmartDownloads.Decode(System.Text.Encoding.UTF8.GetString(bytes)));
        _listsPath = Path.Combine(center.Store.Folder, ListsFileName);
        SmartDownloads.Record? saved = null;
        try
        {
            saved = _file.Load();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Info($"smart downloads: couldn't read what was saved ({e.GetType().Name})");
        }
        _record = saved ?? new SmartDownloads.Record();
        // Before anything goes for the limit: these are the listener's own.
        if (_record.Claim(center.Store.Repaired)) Save();
    }

    private static double Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
    private AppSettings.Data Values => _services.Settings.Values;

    // MARK: Settings

    public bool IsOn
    {
        get => Values.SmartDownloads;
        set
        {
            if (Values.SmartDownloads == value) return;
            Values.SmartDownloads = value;
            SettingsChanged();
            if (!Runs) _center.DropSmart();
            Watch();
        }
    }

    /// <summary>There is something to save: it's on, or a smart playlist is kept downloaded.</summary>
    public bool Runs => IsOn || _center.KeptSmart.Any();

    /// <summary>A collection is kept downloaded or no more, or a kept playlist has other songs.</summary>
    internal void KeptChanged()
    {
        if (!_started) return;
        if (_center.KeptSmart.Any()) _quiet.Until = 0;
        else if (IsOn || _timer is not { IsRunning: true }) return;
        Watch();
    }

    /// <summary>What the songs may take, in GB.</summary>
    public int Limit
    {
        get => SmartDownloads.Limit(Values.SmartLimit);
        set
        {
            Values.SmartLimit = value;
            SettingsChanged();
        }
    }

    public long LimitBytes => (long)Limit << 30;

    public IReadOnlyList<string> Sources => SmartDownloads.ReadSources(Values.SmartSources);

    public void SetSource(string source, bool on)
    {
        Values.SmartSources = [.. SmartDownloads.AllSources.Where(s => s == source ? on : Sources.Contains(s))];
        SettingsChanged();
    }

    public IReadOnlyList<KeptCollection> Playlists => Values.SmartPlaylists;

    public void SetPlaylists(IEnumerable<KeptCollection> playlists)
    {
        Values.SmartPlaylists = [.. playlists.DistinctBy(p => p.Id)];
        SettingsChanged();
    }

    /// <summary>A restored backup's settings.</summary>
    public void Restore(bool on, int limit, IReadOnlyList<string> sources, IEnumerable<KeptCollection> playlists)
    {
        Values.SmartLimit = limit;
        Values.SmartSources = [.. sources];
        SetPlaylists(playlists);
        IsOn = on;
    }

    private void SettingsChanged()
    {
        _services.Settings.Save();
        _quiet.Until = _trimmedAt = 0;
        _center.Raise();
        if (_started) Step();
    }

    // MARK: What is there

    public bool IsSmart(Track track) => _record.Songs.Contains(DownloadStore.SongId(track));

    /// <summary>The ids of all of them.</summary>
    internal IReadOnlyList<string> Ids => [.. _record.Songs];

    private IEnumerable<DownloadedSong> Saved => _record.Songs.Select(_center.Store.Get).OfType<DownloadedSong>();
    public int Count => Saved.Count();
    public long Bytes => Saved.Sum(s => s.Bytes);

    /// <summary>What it's doing or waiting for, and the song or the time that belongs to it.</summary>
    public (State State, string Detail) Status { get; private set; } = (State.Off, "");

    // MARK: What the listener does

    /// <summary>The listener (or Download Liked Songs, Keep Downloaded) wants these: they stay, whatever the limit.</summary>
    internal bool Claim(IEnumerable<Track> tracks)
    {
        if (!_record.Claim(tracks.Select(DownloadStore.SongId))) return false;
        _quiet.Until = 0;
        Save();
        return true;
    }

    /// <summary>Keep Download.</summary>
    public void Keep(IEnumerable<Track> tracks)
    {
        if (Claim(tracks)) _center.Raise();
    }

    /// <summary>The listener removed a download or stopped this one: not again by itself.</summary>
    internal void Decline(Track track)
    {
        if (!Runs && !IsSmart(track)) return;
        _record.Decline(DownloadStore.SongId(track));
        _quiet.Until = 0;
        Save();
    }

    /// <summary>Cancel All, Remove All: nothing starts by itself for an hour.</summary>
    internal void Rest(bool removed = false)
    {
        if (!Runs && _record.Songs.Count == 0) return;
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

    /// <summary>Removes every song saved this way and turns it off; smart playlists aren't kept downloaded any more.</summary>
    public void RemoveAll()
    {
        foreach (var playlist in _center.KeptSmart.ToList()) _center.StopKeeping(playlist);
        IsOn = false;
        foreach (var song in Saved.ToList()) _center.Store.Remove(song.Id);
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
            _file.Save(System.Text.Encoding.UTF8.GetBytes(SmartDownloads.Encode(_record)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Info($"smart downloads: couldn't save ({e.GetType().Name})");
        }
    }

    // MARK: Running

    /// <summary>Once the services restored their sign-ins.</summary>
    internal void Start()
    {
        _started = true;
        // Songs that went another way (a removed file) aren't remembered, unless the list of downloads couldn't be read in
        // full: theirs may be back at the next start.
        if (_center.Store.Problem is null && _record.Songs.RemoveAll(id => _center.Store.Get(id) is null) > 0) Save();
        Watch();
    }

    private void Watch()
    {
        if (!Runs)
        {
            _timer?.Stop();
            _center.DropSmart();
            GameMode.Forget(Step);
            Say(State.Off);
            return;
        }
        if (!_started) return;
        if (_timer is null)
        {
            _timer = _services.Dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromMinutes(1);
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
        if (OwnAccord.IsMetered()) return (State.Metered, "");
        if (!BatteryAllows()) return (State.Battery, "");
        if (GameMode.HoldsBack(Step)) return (State.Game, "");
        if (YouTubeBotCheck.PausedUntil is { } pause) return (State.BotCheck, Clock(pause.ToUnixTimeSeconds()));
        return null;
    }

    private static string Clock(double at) =>
        DateTimeOffset.FromUnixTimeSeconds((long)at).ToLocalTime().ToString("t", System.Globalization.CultureInfo.CurrentCulture);

    internal async void Step()
    {
        if (_stepping || !Runs || !_started) return;
        _stepping = true;
        try
        {
            await StepAsync();
        }
        catch (Exception e)
        {
            Log.Info($"smart downloads: {Log.Redact(e.Message)}");
        }
        finally
        {
            _stepping = false;
        }
    }

    private async Task StepAsync()
    {
        await TrimAsync();
        if (!Runs) return;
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
        if (_center.Pending.FirstOrDefault() is { Track: { } pending })
        {
            if (_center.IsLoadingSmart) Say(State.Loading, pending.DisplayTitle);
            else Say(State.Busy);
            return;
        }
        // A list a time: a few pages every minute at the most.
        if (DueList() is { } due)
        {
            if (Status.State == State.Off) Say(State.Waiting);
            await LoadAsync(due);
            if (!Runs || Hold() is not null || _center.Pending.Count > 0) return;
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
        if (!Runs || Hold() is not null || _center.Pending.Count > 0) return;
        if (order.Count == 0)
        {
            Say(State.Nothing);
            return;
        }
        var ours = _record.Songs.ToHashSet(StringComparer.Ordinal);
        var manual = _center.Store.All.Select(s => s.Id).Where(id => !ours.Contains(id)).ToHashSet(StringComparer.Ordinal);
        var plan = SmartDownloads.Decide(order, Sizes, manual, Held(), LimitBytes, FreeBytes());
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

    /// <summary>What has to go at once does, whatever saving waits for: the limit was lowered, or the disk is filling up.</summary>
    private async Task TrimAsync()
    {
        var now = Now;
        if (_record.Songs.Count == 0 || (_trimmedAt <= now && now - _trimmedAt < 300)) return;
        if (!SmartDownloads.IsOver(Sizes, Held(), LimitBytes, FreeBytes())) return;
        var (order, _) = await OrderAsync();
        if (!Runs) return;
        _trimmedAt = now;
        Remove(SmartDownloads.Surplus(order, Sizes, Held(), LimitBytes, FreeBytes()), "the limit");
    }

    private List<SmartDownloads.Song> Sizes => [.. Saved.Select(s => new SmartDownloads.Song(s.Id, s.Bytes))];

    private void Remove(IReadOnlyList<string> ids, string why)
    {
        if (ids.Count == 0) return;
        foreach (var id in ids)
        {
            _record.Dropped(id);
            _center.Store.Remove(id);
        }
        Save();
        Log.Info($"smart downloads: {ids.Count} songs removed for {why}");
    }

    /// <summary>The songs that play now or next: their files stay.</summary>
    private HashSet<string> Held()
    {
        var player = _services.Player;
        var held = player.UpNext.Take(2).Select(e => DownloadStore.SongId(e.Track)).ToHashSet(StringComparer.Ordinal);
        if (player.Current is { } current) held.Add(DownloadStore.SongId(current));
        return held;
    }

    private long FreeBytes()
    {
#if DEBUG
        if (_forcedFree is { } forced) return forced;
#endif
        try
        {
            return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_center.Store.Folder))!).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return long.MaxValue / 4; // can't tell (a network folder): the limit counts
        }
    }

    // MARK: Which songs

    private async Task<(List<SmartDownloads.Song> Order, Dictionary<string, Track> Songs)> OrderAsync()
    {
        var sources = InUse;
        var player = _services.Player;
        // A private session leaves no trace, also not in the downloads.
        List<Track> next = sources.Contains(SmartDownloads.Next) && !_services.IsPrivateNow
            ? [.. new[] { player.Current }.OfType<Track>().Concat(player.UpNext.Take(SmartDownloads.NextSongs).Select(e => e.Track)).Select(SmartDownloads.Chosen)] : [];
        var imports = _services.PlayImports;
        IReadOnlyList<PlayLog.Play> plays = imports.IsEmpty ? [.. _services.PlayLog.Plays] : (await imports.JoinedAsync()).Plays;
        // The last one while today's isn't made yet; none while the listener has it off.
        IReadOnlyList<Track> mix = sources.Contains(SmartDownloads.DailyMix) && _services.Settings.Values.DailyMix ? _services.Suggestions.Mix?.Tracks ?? [] : [];
        var lists = Lists;
        List<List<Track>> liked = [.. lists.Where(l => l.Key.StartsWith("liked:", StringComparison.Ordinal)).OrderBy(l => l.Key, StringComparer.Ordinal).Select(l => l.Value.Tracks.ToList())];
        List<List<Track>> playlists = sources.Contains(SmartDownloads.Playlists) ? [.. Playlists.Select(SongsOf).OfType<IReadOnlyList<Track>>().Select(l => l.ToList())] : [];
        // What is kept downloaded goes first, after what plays next.
        List<List<Track>> kept = [.. _center.KeptSmart.Select(SongsOf).OfType<IReadOnlyList<Track>>().Select(l => l.ToList())];
        var now = Now;
        var leftOut = _record.Declined.Concat(_record.Failed.Where(f => f.Value > now).Select(f => f.Key)).Concat(_center.Rests.RestingIds()).ToHashSet(StringComparer.Ordinal);
        var services = _services.Providers.Select(p => p.Id).ToHashSet();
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
            var keptSongs = SmartDownloads.Turns([.. kept.Select(l => (IReadOnlyList<string>)Ids(l))]);
            var order = SmartDownloads.Turns([[.. first, .. keptSongs, .. SmartDownloads.Turns([
                sources.Contains(SmartDownloads.Played) ? heard : [],
                Ids(mix.Select(SmartDownloads.Chosen)),
                sources.Contains(SmartDownloads.Liked) ? [.. SmartDownloads.Turns([.. loved.Select(l => l.Where(id => !copies.Contains(id)).ToList())]).Take(200)] : [],
                chosen])]]);
            return (order.Select(id => new SmartDownloads.Song(id, SmartDownloads.Estimate(songs[id].Duration))).ToList(), songs);
        });
    }

    private IReadOnlyList<Track>? SongsOf(KeptCollection playlist) =>
        playlist.Kind == "mix" ? _center.CanStayDownloaded(playlist) && Guid.TryParse(playlist.ProviderID, out var id) ? _services.Mixes.Get(id)?.Tracks : null : Lists.GetValueOrDefault(playlist.Id)?.Tracks;

    private static string LikedKey(ProviderId service) => "liked:" + service.RawValue();

    // MARK: The services' lists

    /// <summary>The liked songs and playlists as last loaded, kept on the disk so a restart doesn't ask for them again.</summary>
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

    /// <summary>The sources that count now: none while only smart playlists are saved.</summary>
    private IReadOnlyList<string> InUse => IsOn ? Sources : [];

    /// <summary>The next list that is missing or too old.</summary>
    private string? DueList()
    {
        if (!IsOn) return null; // the smart playlists are here
        var wanted = new List<string>();
        // Also for playlists: their liked songs come first.
        if (Sources.Contains(SmartDownloads.Liked) || (Sources.Contains(SmartDownloads.Playlists) && Playlists.Count > 0))
            wanted.AddRange(_services.Providers.Where(p => p.AuthStatus.IsSignedIn && p.Capabilities.HasFlag(ProviderCapabilities.Like)).Select(p => LikedKey(p.Id)));
        if (Sources.Contains(SmartDownloads.Playlists)) wanted.AddRange(Playlists.Where(p => p.Kind != "mix").Select(p => p.Id));
        var now = Now;
        var known = Lists;
        foreach (var gone in known.Keys.Where(k => !wanted.Contains(k)).ToList()) known.Remove(gone);
        return wanted.FirstOrDefault(k => _listRetry.GetValueOrDefault(k) < now && now - (known.GetValueOrDefault(k)?.At ?? 0) > ListAge);
    }

    private async Task LoadAsync(string key)
    {
        _listRetry[key] = Now + ListRetry;
        IReadOnlyList<Track>? tracks;
        if (Playlists.FirstOrDefault(p => p.Id == key) is { } playlist) tracks = await _center.KeptTracksAsync(playlist, CancellationToken.None);
        else tracks = _services.Providers.FirstOrDefault(p => LikedKey(p.Id) == key) is { } service ? await NewestLikedAsync(service) : null;
        if (tracks is null || Lists is not { } lists) return;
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
            await File.WriteAllTextAsync(_listsPath, root.ToJsonString());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>The newest liked songs of a service: its first three pages.</summary>
    private static async Task<IReadOnlyList<Track>?> NewestLikedAsync(IMusicProvider service)
    {
        var all = new List<Track>();
        string? token = null;
        for (var page = 0; page < 3 && (page == 0 || token is not null); page++)
        {
            try
            {
                var loaded = await service.LibraryAsync(LibraryKind.LikedSongs, token);
                all.AddRange(loaded.Items.OfType<MediaItem.TrackItem>().Select(t => t.Track));
                token = loaded.Continuation;
            }
            catch (Exception e)
            {
                Log.Info($"smart downloads: liked songs of {service.Id.RawValue()}: {Log.Redact(e.Message)}");
                return all.Count > 0 ? all : null;
            }
        }
        return all;
    }

    // MARK: The PC

    private static bool BatteryAllows()
    {
        try
        {
            if (PowerManager.BatteryStatus == BatteryStatus.NotPresent) return true;
            return SmartDownloads.BatteryAllows(PowerManager.RemainingChargePercent / 100.0, PowerManager.PowerSupplyStatus != PowerSupplyStatus.NotPresent,
                PowerManager.EnergySaverStatus == EnergySaverStatus.On);
        }
        catch (Exception)
        {
            return true;
        }
    }

#if DEBUG
    /// <summary>Debug self-test: as if the connection were metered (or not), null as it is.</summary>
    internal void ForceMetered(bool? metered)
    {
        OwnAccord.ForceMetered(metered);
        Step();
    }

    /// <summary>Debug self-test: the next song may begin at once.</summary>
    internal void DebugHurry()
    {
        _record.StartedAt = _record.RestUntil = null;
        _quiet.Until = 0;
        Step();
    }

    private static long? _forcedFree;

    /// <summary>Debug self-test: as if this much of the disk were free, null as it is.</summary>
    internal void ForceFree(long? bytes)
    {
        _forcedFree = bytes;
        _trimmedAt = 0;
        DebugHurry();
    }

    internal string DebugState => $"{Status.State} {Status.Detail}, {Count} songs, {Bytes / 1024} KB of {Limit} GB, declined {_record.Declined.Count}, failed {_record.Failed.Count}";
#endif
}
