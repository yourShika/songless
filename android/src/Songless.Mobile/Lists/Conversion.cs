using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.Lists;

/// <summary>What is converted: a service's playlist or album, a Songless playlist, or a list of songs that are only names
/// so far (a text, a file).</summary>
public sealed class ConvertSource
{
    public required string Title { get; init; }
    /// <summary>What a conversion that broke off is found by again.</summary>
    public required string Key { get; init; }
    /// <summary>The service it lives on; null for the listener's own.</summary>
    public ProviderId? Service { get; init; }
    public MediaItem? Item { get; private init; }
    public Guid? Mix { get; private init; }
    /// <summary>The songs of a list, as the service they are looked up on first gets them.</summary>
    public Func<ProviderId, IReadOnlyList<Track>>? List { get; private init; }

    public static ConvertSource Of(MediaItem item) => new() { Title = item.Title, Key = item.Id, Service = item.Provider, Item = item };
    public static ConvertSource Of(Mix mix) => new() { Title = mix.Title, Key = $"mix:{mix.Id}", Mix = mix.Id };
    public static ConvertSource Of(string name, Func<ProviderId, IReadOnlyList<Track>> songs) =>
        new() { Title = name.Length == 0 ? L.T("New Playlist") : name, Key = $"list:{Guid.NewGuid()}", List = songs };
}

/// <summary>A conversion from the choice of service to the finished playlist (ConvertSession.swift's phases around the
/// shared <see cref="ConvertSession"/>, which matches and fills).</summary>
public sealed class Conversion
{
    public enum Step { Choosing, Loading, Matching, Review, Creating, Filling, Stopped, Deleting, Failed }

    private static AppModel Model => AppModel.Current;
    private CancellationTokenSource _work = new();
    /// <summary>The unfinished one picked from the list of them: its songs were matched another day.</summary>
    private ConvertJob? _picked;
    private bool _closed;

    public Conversion(ConvertSource source) => (Source, Name) = (source, source.Title);

    public ConvertSource Source { get; }
    public Step Now { get; private set; }
    /// <summary>Why it stopped or failed; empty when the listener stopped it.</summary>
    public string Message { get; private set; } = "";
    public ConvertSession? Session { get; private set; }
    public ProviderId? Target { get; private set; }
    /// <summary>Songs matched so far.</summary>
    public int Matched { get; private set; }
    public string Name { get; set; }
    /// <summary>Adds "(from Spotify)" to the new playlist's name.</summary>
    public bool NamesOrigin { get; set; }
    /// <summary>Rows picked or skipped here: leaving asks first.</summary>
    private readonly HashSet<ConvertRow> _touched = [];
    public bool HasChanges => _touched.Count > 0;
    /// <summary>The playlist being filled, or one that broke off.</summary>
    public ConvertJob? Job => Session?.Job ?? _picked;

    /// <summary>Another step, or progress within one.</summary>
    public event Action? Changed;
    /// <summary>The new playlist is there: the sheet closes and its page opens.</summary>
    public event Action<Action>? Finished;

    public bool IsList => Source.List is not null;
    /// <summary>Not by a swipe while the playlist is made, or once songs were picked by hand.</summary>
    public bool Stays => Now is Step.Creating or Step.Filling or Step.Deleting || (Now == Step.Review && (HasChanges || Job is not null));

    private string Origin => Source.Service?.DisplayName() ?? ProductInfo.Name;
    public string OriginTitle => L.F("Add “(from %@)” to the Name", Origin);

    public string FinalName
    {
        get
        {
            var name = Name.Trim() is { Length: > 0 } typed ? typed : Source.Title;
            return NamesOrigin ? L.F("%@ (from %@)", name, Origin) : name;
        }
    }

    /// <summary>Why a service can't take the new playlist, or null when it can.</summary>
    public string? Unavailable(ProviderId id) =>
        Model.Provider(id) is not { } service ? L.T("Not available")
        : id == Source.Service ? L.F("The playlist is already on %@.", id.DisplayName())
        : !service.IsSignedIn ? L.F("Sign in to %@ in Settings first.", id.DisplayName())
        : !service.Capabilities.HasFlag(ProviderCapabilities.PlaylistEditing) ? L.F("%@ doesn't let Songless make playlists.", id.DisplayName())
        : null;

    /// <summary>A service that only finds the songs: it can't make the playlist.</summary>
    public bool NeedsMix => Target is not { } id || Unavailable(id) is not null;

    private static PlaylistWriteAccount AccountOf(IMusicProvider service) => new(service.AuthStatus.Account?.Id, service.Session);

    /// <summary>Conversions of this source that broke off earlier, each only for the account its playlist is on.</summary>
    public IReadOnlyList<ConvertJob> Unfinished =>
        [.. Model.ConvertJobs.All.Where(j => j.Source == Source.Key && Model.Provider(j.Target) is { IsSignedIn: true } service && j.IsOf(AccountOf(service).AccountId))];

    private void Go(Step step, string message = "")
    {
        if (_closed) return;
        (Now, Message) = (step, message);
        Changed?.Invoke();
    }

    private CancellationToken Begin()
    {
        _work.Cancel();
        _work = new CancellationTokenSource();
        return _work.Token;
    }

    // MARK: Matching

    /// <summary>To a service (match, then check), or into a Songless playlist (copied as it is; a list's songs are looked up
    /// first).</summary>
    public async void Start(ProviderId? target)
    {
        target ??= IsList ? Model.BrowseProviders(ProviderCapabilities.Search).FirstOrDefault()?.Id : null;
        var ct = Begin();
        (Target, Session, _picked, Matched) = (target, null, null, 0);
        _touched.Clear();
        Go(Step.Loading);
        IReadOnlyList<Track> tracks;
        if (Source.List is { } list) tracks = list(target ?? ProviderId.YouTubeMusic);
        else if (Source.Mix is { } id) tracks = Model.Mixes.Get(id)?.Tracks ?? [];
        else
        {
            var all = await Model.AllTracksAsync(Source.Item!);
            if (ct.IsCancellationRequested) return;
            if (all is null) { Go(Step.Failed, L.T("Couldn't load the songs.")); return; }
            var taken = await AppModel.ConfirmedAsync(all);
            if (ct.IsCancellationRequested) return;
            if (!taken) { Go(Step.Choosing); return; }
            tracks = all.Tracks;
        }
        if (tracks.Count == 0) { Go(Step.Failed, L.T("This playlist has no songs.")); return; }
        if (target is not { } to)
        {
            // Every service's songs fit into a Songless playlist: nothing to match.
            Finish(Model.Mixes.Create(FinalName, [.. tracks.Select(SmartLibrary.Chosen)]));
            return;
        }
        var session = Session = new ConvertSession(Source.Title, Source.Key, tracks, Model.Provider(to)!, Model.ConvertMemory, Model.ConvertJobs, line => Log.Info("convert: " + line))
        {
            Others = IsList ? [.. Model.BrowseProviders(ProviderCapabilities.Search).Where(p => p.Id != to)] : [], SaveAsMix = IsList, MatchOf = Model.Own.MatchOf,
        };
        Go(Step.Matching);
        try
        {
            await session.MatchAsync(n =>
            {
                Matched = n;
                if (!ct.IsCancellationRequested) Changed?.Invoke();
            }, ct);
        }
        catch (OperationCanceledException) { return; }
        if (!ct.IsCancellationRequested) Go(Step.Review);
    }

    // MARK: Choices

    public void Choose(ConvertRow row, Track track)
    {
        _touched.Add(row);
        Session!.Choose(row, track);
    }

    public void SetSkipped(ConvertRow row, bool skipped)
    {
        _touched.Add(row);
        Session!.SetSkipped(row, skipped);
    }

    /// <summary>The picks of a conversion that was left: the next one starts from them.</summary>
    private void Keep()
    {
        if (Target is not { } target || _touched.Count == 0) return;
        Model.ConvertMemory.Remember([.. _touched.Where(r => r.Skipped || r.Choice is not null).Select(r => (r.Source, r.Skipped ? null : r.Choice))], target);
        _touched.Clear();
    }

    // MARK: Creating

    public void Create()
    {
        if (Session is not { } session || Now != Step.Review) return;
        if (session.SaveAsMix && session.Job is null)
        {
            session.Remember();
            _touched.Clear();
            Finish(Model.Mixes.Create(FinalName, session.Included));
            return;
        }
        _ = FillAsync(session.Job is null ? Step.Creating : Step.Filling);
    }

    /// <summary>On where it broke off, in the same playlist.</summary>
    public void Resume()
    {
        if (Now != Step.Stopped || Job is not { } job) return;
        if (Unavailable(job.Target) is { } reason) Go(Step.Stopped, reason);
        else _ = FillAsync(Step.Filling);
    }

    private async Task FillAsync(Step first)
    {
        var service = Model.Provider(Target!.Value)!;
        var ct = Begin();
        Go(first);
        void Progress()
        {
            if (Job is not null && Now is Step.Creating or Step.Filling) Go(Step.Filling);
        }
        try
        {
            ConvertJob done;
            if (Session is { } session)
            {
                session.Name = FinalName;
                session.Changed += Progress;
                try
                {
                    done = await session.CreateAsync(AccountOf(service), IsList ? L.T("Made with Songless.") : L.F("Converted from %@ with Songless.", Origin), ct);
                }
                finally { session.Changed -= Progress; }
                _touched.Clear();
            }
            else
                done = await Model.ConvertJobs.FillAsync(_picked!, service, AccountOf(service), resumes: true, job => { _picked = job; Progress(); }, ct);
            Opened(done, done.Total);
            Model.Show(L.F("Created %@ on %@", done.Title, service.Id.DisplayName()), "checkmark.circle.fill");
        }
        catch (Exception e)
        {
            var stopped = e is OperationCanceledException && ct.IsCancellationRequested;
            if (!stopped) Log.Error("convert", e);
            Model.Forget("library:");
            if (Job is not null) Go(Step.Stopped, stopped ? "" : AppModel.Describe(e));
            else
            {
                Go(Step.Review);
                if (!stopped) Model.Report(e);
            }
        }
    }

    private void Finish(Mix mix)
    {
        Model.Show(L.F("Created %@", mix.Title), "checkmark.circle.fill");
        Finished?.Invoke(() => Model.Open(new Pages.MixPage(mix.Id)));
    }

    private void Opened(ConvertJob job, int count)
    {
        Model.Forget("library:");
        var playlist = new Playlist { ProviderID = job.PlaylistId, Provider = job.Target, Title = job.Title, TrackCount = count, IsEditable = true };
        Finished?.Invoke(() => Model.Open(MediaItem.Of(playlist)));
    }

    /// <summary>Stops after what is in, and asks what to do with the playlist.</summary>
    public void StopFilling()
    {
        if (Now == Step.Filling) _work.Cancel();
    }

    // MARK: One that broke off

    /// <summary>Asks what to do with it before anything is sent.</summary>
    public void ShowUnfinished(ConvertJob job)
    {
        if (Now != Step.Choosing) return;
        (_picked, Target) = (job, job.Target);
        Go(Step.Stopped);
    }

    /// <summary>Its songs were matched here: they can be checked once more.</summary>
    public bool CanCheckAgain => Session?.Job is not null;
    public void CheckAgain() { if (CanCheckAgain) Go(Step.Review); }
    public void BackToStopped() => Go(Step.Stopped);

    /// <summary>Leaves the unfinished playlist as it is and converts anew.</summary>
    public void StartAnew()
    {
        if (Now != Step.Stopped || Job is not { } job) return;
        Model.ConvertJobs.Remove(job.Id);
        Start(job.Target);
    }

    /// <summary>Leaves the playlist with the songs it has.</summary>
    public void KeepAsItIs()
    {
        if (Now != Step.Stopped || Job is not { } job) return;
        Model.ConvertJobs.Remove(job.Id);
        Opened(job, job.Done);
    }

    /// <summary>Deletes the unfinished playlist on its service.</summary>
    public async void Delete()
    {
        if (Now != Step.Stopped || Job is not { } job || Model.Provider(job.Target) is not { } service) return;
        Go(Step.Deleting);
        try
        {
            if (Session is { } session) await session.DiscardAsync(AccountOf(service));
            else await Model.ConvertJobs.DeleteAsync(job, service, AccountOf(service));
            _picked = null;
            Model.Forget("library:");
            Model.Show(L.F("Deleted “%@”", job.Title), "trash");
            Go(Session is null ? Step.Choosing : Step.Review);
        }
        catch (Exception e)
        {
            Log.Error("convert", e);
            Go(Step.Stopped, AppModel.Describe(e));
        }
    }

    /// <summary>The sheet went: what runs stops, except a deletion the listener confirmed.</summary>
    public void Close()
    {
        if (_closed) return;
        Keep();
        _closed = true;
        if (Now != Step.Deleting) _work.Cancel();
    }
}
