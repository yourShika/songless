using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Microsoft.UI.Dispatching;

namespace OpenMusic.App.Services;

/// <summary>
/// Keep Linked: a Songless playlist that follows one on a service (iOS: PlaylistLinks.swift). New songs there come in,
/// removed ones stay, go or wait for the listener, what the listener added stays. One way only: nothing is written to the
/// service. Looked at when the playlist is opened, and once a day where that was switched on. UI thread.
/// </summary>
public sealed class PlaylistLinks
{
    private readonly AppServices _services;
    private readonly SharedCollection<PlaylistLink> _links;
    private readonly Dictionary<Guid, Task<Outcome>> _looking = [];
    private readonly Dictionary<Guid, string> _errors = [];
    private readonly string? _file;
    /// <summary>When this PC last looked by itself, by playlist (Unix ms), also when that failed.</summary>
    private readonly Dictionary<string, long> _tried;
    private DispatcherQueueTimer? _timer;

    /// <param name="Added">Songs that came in.</param>
    /// <param name="Removed">Songs that went, because the listener wants that.</param>
    /// <param name="Gone">Songs that are no longer there and wait for a choice.</param>
    public sealed record Outcome(int Added = 0, int Removed = 0, int Gone = 0, string? Error = null);

    internal PlaylistLinks(AppServices services, string? directory)
    {
        _services = services;
        _file = directory is null ? null : Path.Combine(directory, "linked-checks.json");
        _tried = SmallFile.Times(_file);
        _links = services.SharedRecords.Get(PlaylistLink.Shared);
        _links.Changed += _ => Changed?.Invoke();
    }

    /// <summary>A link was made, changed, looked at or ended, or looking began.</summary>
    public event Action? Changed;

    public PlaylistLink? Get(Guid id) => _links.Get(SharedRecords.MixId(id));
    public bool IsLinked(Guid id) => _links.Contains(SharedRecords.MixId(id));
    public bool IsLooking(Guid id) => _looking.ContainsKey(id);
    /// <summary>Why the last look in this run failed.</summary>
    public string? ErrorOf(Guid id) => _errors.GetValueOrDefault(id);
    /// <summary>Makes room for another one when it has to.</summary>
    public bool CanCreate => _services.Mixes.MakeRoom(_links);

    private bool Set(Guid id, PlaylistLink link, bool byHand) => _links.Set(SharedRecords.MixId(id), link, byHand).IsDone();

    /// <summary>The service a link follows, while it can be asked.</summary>
    public IMusicProvider? ServiceOf(PlaylistLink link) =>
        ProviderIdExtensions.Parse(link.Source.Provider) is { } id && _services.Has(id) && _services.ProviderFor(id) is { } service
            && (service.IsSignedIn || ServiceSets.WorksSignedOut(id)) ? service : null;

    /// <summary>Links <paramref name="playlist"/> with a new Songless playlist, or with one there is (its songs stay). Throws
    /// when its songs can't be loaded.</summary>
    public async Task<Mix?> CreateAsync(Playlist playlist, Guid? into, LinkRemoval removal, bool daily)
    {
        if (!CanCreate) return null;
        var (tracks, isWhole, info) = await LoadAsync(_services.ProviderFor(playlist.Provider), playlist.ProviderID, known: null);
        var existing = into is { } there ? _services.Mixes.Get(there) : null;
        var mix = existing ?? _services.Mixes.Create(playlist.Title);
        var link = new PlaylistLink
        {
            Source = new LinkSource { Provider = playlist.Provider.RawValue(), Id = playlist.ProviderID, Title = playlist.Title },
            Removed = PlaylistLink.NameOf(removal), Daily = daily ? true : null,
        };
        if (Apply(mix.Id, link, tracks!, isWhole, info, byHand: true).Error is { } error)
        {
            if (existing is null) _services.Mixes.Delete(mix.Id);
            throw new InvalidOperationException(error);
        }
        return _services.Mixes.Get(mix.Id);
    }

    /// <summary>The removal choice or the daily look changed. Songs that were waiting for a choice have one with it: they go
    /// at once, or stay. Returns how many went, and what undoes it.</summary>
    public (int Removed, Action Undo) SetOptions(Guid id, LinkRemoval removal, bool daily)
    {
        if (Get(id) is not { } link) return (0, () => { });
        var (next, remove) = link.With(removal);
        var gone = TakeOut(id, remove);
        Set(id, next with { Daily = daily ? true : null }, byHand: true);
        return (gone.Count, () =>
        {
            if (Get(id) is { } now) Set(id, now with { Removed = link.Removed, Daily = link.Daily, Gone = link.Gone }, byHand: true);
            gone.Undo();
        });
    }

    /// <summary>Takes songs out, with an earlier version kept.</summary>
    private (int Count, Action Undo) TakeOut(Guid id, IReadOnlyList<string> remove)
    {
        if (_services.Mixes.Get(id) is not { } mix) return (0, () => { });
        var before = mix.Tracks;
        var left = before.Where(t => !remove.Contains(t.Id)).ToList();
        if (left.Count == before.Count) return (0, () => { });
        _services.Mixes.SetTracks(id, left, keep: true);
        return (before.Count - left.Count, () => _services.Mixes.SetTracks(id, before));
    }

    /// <summary>The playlist keeps its songs and no longer follows. Returns what undoes it.</summary>
    public Action Unlink(Guid id)
    {
        var before = Get(id);
        _links.Remove(SharedRecords.MixId(id));
        _errors.Remove(id);
        return () => { if (before is not null) Set(id, before, byHand: true); };
    }

    /// <summary>The listener's choice for songs that are no longer there: <paramref name="remove"/> go, the others stay.
    /// Returns what undoes it.</summary>
    public Action Settle(Guid id, IReadOnlyList<string> remove)
    {
        if (Get(id) is not { Gone: { } gone } link || _services.Mixes.Get(id) is null) return () => { };
        Set(id, link.Settle(gone), byHand: true);
        var taken = TakeOut(id, remove);
        return () =>
        {
            if (Get(id) is { } now) Set(id, now with { Gone = link.Gone }, byHand: true);
            taken.Undo();
        };
    }

    // MARK: Looking

    /// <summary>The playlist was opened: looked at when the last time is half an hour ago. Null: not now.</summary>
    public async Task<Outcome?> OpenedAsync(Guid id) =>
        Get(id) is { } link && link.IsDue(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), opened: true) && ServiceOf(link) is not null && DownloadCenter.Shared.IsOnline
            ? await CheckAsync(id) : null;

    public Task<Outcome> CheckAsync(Guid id)
    {
        if (_looking.TryGetValue(id, out var running)) return running;
        var task = Look(id);
        if (task.IsCompleted) return task;
        _looking[id] = task;
        Changed?.Invoke();
        return task;

        async Task<Outcome> Look(Guid mix)
        {
            await Task.Yield();
            try
            {
                if (Get(mix) is not { } link) return new Outcome();
                if (ServiceOf(link) is not { } service) return Failed(Strings.F("Sign in to {0} to look at it.", ServiceName(link)));
                var (tracks, isWhole, version) = await LoadAsync(service, link.Source.Id, link.Version);
                _errors.Remove(mix);
                if (Get(mix) is not { } now || now.Source != link.Source || _services.Mixes.Get(mix) is null) return new Outcome();
                if (tracks is null)
                {
                    // The service says it is the version looked at last.
                    Set(mix, now with { Checked = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }, byHand: true);
                    return new Outcome(Gone: now.Gone?.Count ?? 0);
                }
                return Apply(mix, now, tracks, isWhole, version, byHand: true);
            }
            catch (Exception e)
            {
                Log.Info($"linked playlist: {Log.Redact(e.Message)}");
                return Failed(PageViewModel.Friendly(e, Get(mix) is { } l ? ProviderIdExtensions.Parse(l.Source.Provider) : null));
            }
            finally
            {
                _looking.Remove(mix);
                Changed?.Invoke();
            }

            Outcome Failed(string why)
            {
                _errors[mix] = why;
                return new Outcome(Error: why);
            }
        }
    }

    public static string ServiceName(PlaylistLink link) => ProviderIdExtensions.Parse(link.Source.Provider)?.DisplayName() ?? link.Source.Provider;

    /// <summary>The playlist's songs as the service has them now; none (null) when it still is version
    /// <paramref name="known"/>.</summary>
    private static async Task<(IReadOnlyList<Track>? Tracks, bool IsWhole, string? Version)> LoadAsync(IMusicProvider service, string id, string? known)
    {
        var detail = await service.UncachedPlaylistAsync(id);
        var version = detail.Playlist.Extra.GetValueOrDefault("snapshot");
        if (version is not null && version == known) return (null, true, version);
        var pager = new PlaylistPager(detail);
        await pager.LoadRestAsync((token, c) => service.UncachedPlaylistTracksAsync(token, c));
        return (pager.Tracks, pager.IsComplete && pager.Error is null, version);
    }

    private Outcome Apply(Guid id, PlaylistLink link, IReadOnlyList<Track> tracks, bool isWhole, string? version, bool byHand)
    {
        if (_services.Mixes.Get(id) is not { } mix) return new Outcome();
        var change = link.Compare(tracks, isWhole, mix.Tracks.Select(t => t.Id), version, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        // First the record: were it refused (too large, no room), the next look would bring back what was taken out here.
        if (!Set(id, change.Link, byHand)) return new Outcome(Error: Strings.T("This playlist is too long to stay linked."));
        if (!change.IsEmpty)
        {
            var remove = change.Remove.ToHashSet(StringComparer.Ordinal);
            _services.Mixes.SetTracks(id, mix.Tracks.Where(t => !remove.Contains(t.Id)).Concat(change.Add), keep: remove.Count > 0);
            Log.Info($"linked playlist: {change.Add.Count} new, {remove.Count} removed");
        }
        return new Outcome(change.Add.Count, change.Remove.Count, change.Link.Gone?.Count ?? 0);
    }

    /// <summary>Called once, when the shell is there. Every hour it looks which playlists are due, only those with the daily
    /// look switched on.</summary>
    public void Start(DispatcherQueue queue)
    {
        if (_timer is not null || _services.IsDemo) return;
        OwnAccord.Resumed += () =>
        {
            // Not at once after the start: the timer's first look hasn't been yet.
            if (_timer?.Interval > TimeSpan.FromMinutes(3)) CheckAgain();
        };
        _timer = queue.CreateTimer();
        _timer.Interval = TimeSpan.FromMinutes(3);
        _timer.Tick += (_, _) =>
        {
            _timer.Interval = TimeSpan.FromHours(1);
            _ = CheckDueAsync();
        };
        _timer.Start();
    }

    private void CheckAgain() => _ = CheckDueAsync();

    internal async Task CheckDueAsync()
    {
        foreach (var mix in _services.Mixes.All.ToList())
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var key = SharedRecords.MixId(mix.Id);
            if (Get(mix.Id) is not { } link || !link.IsDue(now, opened: false, _tried.TryGetValue(key, out var tried) ? tried : null)) continue;
            if (!OwnAccord.MayLoad(CheckAgain)) return;
            // One service that is signed out doesn't keep the others' playlists waiting.
            if (ServiceOf(link) is null || link.Source.Provider == ProviderId.YouTubeMusic.RawValue() && YouTubeBotCheck.IsPaused) continue;
            _tried[key] = now;
            SaveTried();
            await CheckAsync(mix.Id);
        }
    }

    private Task _writing = Task.CompletedTask;

    private void SaveTried()
    {
        if (_file is not { } file) return;
        foreach (var gone in _tried.Keys.Where(k => !_links.Contains(k)).ToList()) _tried.Remove(gone);
        var json = System.Text.Json.JsonSerializer.Serialize(_tried);
        _writing = _writing.ContinueWith(_ => SmallFile.Write(file, json), TaskScheduler.Default);
    }
}
