using System.Collections.Concurrent;
using System.Security.Cryptography;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using SkiaSharp;

namespace Songless.Mobile.App;

public sealed partial class MobileSettings
{
    /// <summary>The listener said no to reading the phone's music list: Android isn't asked again.</summary>
    public bool OwnMusicRefused { get; set; }
}

/// <summary>Folders being checked.</summary>
/// <param name="Of">0: the files are only being listed.</param>
public sealed record OwnProgress(int Read, int Of);

/// <summary>A file that wasn't taken in, by its name, for the list on this phone only.</summary>
public sealed record OwnNotAdded(string Name, OwnRefusal Why);

/// <summary>What came of files or a folder the listener added.</summary>
/// <param name="Added">The new songs' ids.</param>
/// <param name="IsFull">There are <see cref="OwnLibrary.MaxSongs"/> already.</param>
public sealed record OwnResult(IReadOnlyList<string> Added, IReadOnlyList<OwnNotAdded> NotAdded, int Found, bool IsFull = false, bool IsCancelled = false);

/// <summary>
/// The listener's own music files (Your Files): the folders, what was read from them, and where a song's file is now. The
/// store is the core's (<see cref="OwnLibrary"/>), the way to the files the phone's (<see cref="Platform"/>). Files are read by
/// two threads that give way to everything else; what they found comes in small portions, so nothing stands still with ten
/// thousand of them. Nobody is asked for anything while files are added. No path and no name goes into the log.
/// UI thread, apart from <see cref="ResolveStreamAsync"/>.
/// </summary>
public sealed partial class OwnFiles : IStreamResolver
{
    /// <summary>The id of the root that is the phone's music list.</summary>
    private const string MusicList = "library";
    private const int LargestCover = 1000, LargestLyrics = 512 * 1024;
    private const long MostPixels = 40_000_000;
    private static readonly TimeSpan Rest = TimeSpan.FromMinutes(10);

    private readonly AppModel _model;
    private readonly DispatcherTimer _soon;
    /// <summary>What was listed, by root and path; empty before the first check. Changed on the UI thread, <see cref="FolderOf"/> reads it on any.</summary>
    private readonly ConcurrentDictionary<(string Root, string Path), OwnEntry> _entries = [];
    /// <summary>Pictures and lyrics beside the music, by root and folder.</summary>
    private readonly Dictionary<(string Root, string Folder), List<OwnEntry>> _beside = [];
    private readonly HashSet<string> _unreachable = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<string, bool>> _away = new(StringComparer.Ordinal);
    /// <summary>Files that couldn't be opened since their root was listed.</summary>
    private readonly HashSet<(string Root, string Path)> _closed = [];
    private readonly SemaphoreSlim _turn = new(1);
    private CancellationTokenSource? _reading;
    private DateTime _checked;
    private Task _first = Task.CompletedTask;

    public OwnFiles(AppModel model, string data)
    {
        _model = model;
        CoverFolder = Path.Combine(data, "own-covers");
        Library = new OwnLibrary(model.IsDemo ? null : Path.Combine(data, "own-files.json"), now: () => _together ?? Clock);
        if (Library.Problem is { } problem) Log.Info("own files: " + problem.Error);
        // Left behind by a version that went on reading a folder that was taken out.
        Library.DropLost();
        Library.SaveError += error => Log.Info("own files: " + error);
        Links = new OwnLinks(Library, model.SharedRecords);
        // A check takes in hundreds of songs a second: what shows them is told a few times a second.
        _soon = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => { _soon!.Stop(); Tell(); });
        _soon.Stop();
        Library.Changed += () => { if (!_soon.IsEnabled) _soon.Start(); };
        StartLookup();
    }

    /// <summary>What one check adds was added at the same time, however long the reading takes: by date it stays by album and
    /// number.</summary>
    private long? _together;

    public OwnLibrary Library { get; }
    public OwnLinks Links { get; }
    /// <summary>The pictures from the files, each once, by what is in it.</summary>
    public string CoverFolder { get; }

    /// <summary>Songs, folders, matches or what is known of them changed; a few times a second at most.</summary>
    public event Action? Changed;
    /// <summary><see cref="Progress"/>, <see cref="Result"/> or the search for covers and lyrics.</summary>
    public event Action? ProgressChanged;

    /// <summary>Goes up with every <see cref="Changed"/>.</summary>
    public int Version { get; private set; }

    private void Tell()
    {
        Version++;
        Changed?.Invoke();
    }

    /// <summary>Null: nothing is being read.</summary>
    public OwnProgress? Progress { get; private set; }
    /// <summary>What came of the last files added, until the listener has seen it.</summary>
    public OwnResult? Result { get; private set; }

    public void Seen()
    {
        Result = null;
        ProgressChanged?.Invoke();
    }

    // MARK: A song

    /// <summary>A song's file that can be opened now, as far as the last check knows.</summary>
    private OwnPlace? PlaceOf(OwnSong song) =>
        song.IsHere ? song.Places.FirstOrDefault(p => !_unreachable.Contains(p.Root) && !_closed.Contains((p.Root, p.Path)) && !(_away.TryGetValue(p.Root, out var away) && away(p.Path))) : null;

    public bool IsHere(OwnSong song) => PlaceOf(song) is not null;

    /// <summary>The song of the listener's plays from its file on this phone.</summary>
    public bool IsHere(Track track) => track.IsOwn && Library.Song(track.Id) is { } song && IsHere(song);

    /// <summary>Which service's song it is.</summary>
    public Track? MatchOf(Track track) => track.IsOwn ? OwnShare.Shared(Links.Of(track)) : null;

    /// <summary>An own song that can't play here at all: no file, and no match to play from.</summary>
    public bool IsLost(Track track) => track.IsOwn && !IsHere(track) && MatchOf(track) is null;

    /// <summary>The song as it is known now, with the match's picture and names; as it came when this phone doesn't know it.</summary>
    public Track Now(Track track) => track.IsOwn && Library.Song(track.Id) is { } song ? song.Track : track;

    /// <summary>Where its picture is now.</summary>
    public Uri? CoverOf(Artwork artwork, int pixels)
    {
        if (OwnCover.SongOf(artwork.Url(pixels)) is not { } key) return artwork.Url(pixels);
        return Library.Picture(OwnSong.IdPrefix + key) switch
        {
            { File: { } file } => new Uri(Path.Combine(CoverFolder, file)),
            { Web: { } web } => web,
            _ => artwork.WebUrl(pixels),
        };
    }

    /// <summary>The folder of a song's file as the phone last listed it: an address of the music list doesn't tell it.</summary>
    public string? FolderOf(OwnSong song) => song.Places is [var place, ..] && _entries.TryGetValue((place.Root, place.Path), out var entry) ? entry.Folder : null;

    // MARK: Adding

    public OwnRoot? MusicListRoot => Library.Roots.FirstOrDefault(r => r.Kind == OwnRoot.LibraryList);

    /// <summary>What a folder is called on the page.</summary>
    public static string NameOf(OwnRoot root) => root.Kind == OwnRoot.LibraryList ? L.T("Music on This Phone") : root.Name;

    public async Task AddFolderAsync()
    {
        try { if (await Platform.Current.PickMusicFolderAsync() is { } root) await AddAsync([root]); }
        catch (Exception e) when (e is not OutOfMemoryException) { NotReadable(e); }
    }

    public async Task AddFilesAsync()
    {
        try { if (await Platform.Current.PickMusicFilesAsync() is { Count: > 0 } files) await AddAsync(files); }
        catch (Exception e) when (e is not OutOfMemoryException) { NotReadable(e); }
    }

    private void NotReadable(Exception e)
    {
        Log.Info($"own files: couldn't be added ({e.GetType().Name})");
        _model.Show(L.T("Songless isn't allowed to read this file."), "exclamationmark.triangle");
    }

    /// <summary>Android's music list, after the listener was told what is asked. False: they said no.</summary>
    public async Task<bool> AddMusicListAsync()
    {
        if (!Platform.Current.MayReadMusicList && !await Platform.Current.AskForMusicListAsync())
        {
            _mayReadList = false;
            _model.Settings.OwnMusicRefused = true;
            _model.Settings.Save();
            return false;
        }
        await AddAsync([new OwnRoot(MusicList, OwnRoot.LibraryList, "Music")]);
        return true;
    }

    /// <summary>Takes in folders or files the listener chose.</summary>
    public async Task<OwnResult?> AddAsync(IReadOnlyList<OwnRoot> chosen)
    {
        var isFiles = chosen.All(r => r.Kind == OwnRoot.File);
        var roots = new List<OwnRoot>();
        var known = new List<OwnRoot>();
        foreach (var root in chosen)
            if (Library.Roots.FirstOrDefault(r => r.Kind == root.Kind && r.Key == root.Key) is { } same) known.Add(same);
            else roots.Add(root);
        // A file added once more by hand: one that was removed from Songless comes back.
        var back = Library.Hidden.Where(s => s.Places.Any(p => known.Any(r => r.Kind == OwnRoot.File && r.Id == p.Root))).Select(s => s.Id).ToList();
        Library.Show(back);
        if (roots.Count == 0)
        {
            // It couldn't be read before (a right that was taken back): now it may be.
            if (known.Any(r => _unreachable.Contains(r.Id))) CheckNow();
            else if (!isFiles) _model.Show(L.T("This folder is already in Your Files."), "folder");
            else if (back.Count == 0) _model.Show(L.T("Nothing new: these songs are already in Your Files."), "checkmark");
            else SetResult(new OwnResult(back, [], back.Count));
            return null;
        }
        foreach (var root in roots) Library.AddRoot(root);
        var result = await CheckAsync(roots, byHand: isFiles);
        foreach (var root in roots)
        {
            // A picked file that can't be kept isn't a folder that is out for now: it goes, and is said.
            if (isFiles && _unreachable.Contains(root.Id)) result = result with { NotAdded = [.. result.NotAdded, new OwnNotAdded(root.Name, OwnRefusal.NoAccess)] };
            else if (result.Found > 0 || result.IsCancelled || _unreachable.Contains(root.Id) || root.Kind == OwnRoot.LibraryList) continue;
            Drop(root);
        }
        if (result.IsCancelled && result.Added.Count == 0) return result;
        if (result.Found == 0 && result.NotAdded.Count == 0)
        {
            _model.Show(L.T(roots.Any(r => _unreachable.Contains(r.Id)) ? "This folder can't be reached right now." : "No music in this folder."), "folder");
            return result;
        }
        if (result.Added.Count == 0 && result.NotAdded.Count == 0)
            _model.Show(result.IsFull ? FullText : L.T("Nothing new: these songs are already in Your Files."), result.IsFull ? "exclamationmark.triangle" : "checkmark");
        else SetResult(result);
        _ = MatchKnownAsync(result.Added);
        return result;
    }

    /// <summary>Said where songs were left out because of <see cref="OwnLibrary.MaxSongs"/>.</summary>
    internal static string FullText => L.T("Your Files holds 20,000 songs at most.");

    private void SetResult(OwnResult result)
    {
        Result = result;
        ProgressChanged?.Invoke();
        var added = result.Added;
        // On the page itself it stands there.
        if (Shell.Current is { } shell && shell.IsQuiet && shell.Stack.Top is Pages.OwnFilesPage) return;
        if (result.IsFull) _model.Show(FullText, "exclamationmark.triangle", L.T("Your Files"), () => _model.Open(new Pages.OwnFilesPage()));
        else if (added.Count > 0) _model.Show(L.F("%lld songs added", added.Count), "music.note.list", L.T("Add to Playlist"),
            () => _model.ShowSheet(new Lists.SelectSongsSheet(L.T("Your Files"), () => Task.FromResult<AppModel.TrackList?>(new(TracksOf(added)))) { PicksAll = true }));
        else _model.Show(L.F("%lld files not added", result.NotAdded.Count), "exclamationmark.triangle", L.T("Your Files"), () => _model.Open(new Pages.OwnFilesPage()));
    }

    public IReadOnlyList<Track> TracksOf(IEnumerable<string> ids) => [.. ids.Select(Library.Track).OfType<Track>()];

    /// <summary>Takes a folder out. Its files stay as they are, and so do the songs in playlists.</summary>
    public void Remove(OwnRoot root) => Drop(root);

    private void Drop(OwnRoot root)
    {
        Library.RemoveRoot(root.Id);
        _unreachable.Remove(root.Id);
        _away.Remove(root.Id);
        Forget(root.Id);
        Platform.Current.LetGo(root);
    }

    private void Forget(string root)
    {
        foreach (var key in _entries.Keys.Where(k => k.Root == root).ToList()) _entries.TryRemove(key, out _);
        foreach (var key in _beside.Keys.Where(k => k.Root == root).ToList()) _beside.Remove(key);
    }

    /// <summary>Remove from Songless, with Undo.</summary>
    public void Hide(IReadOnlyList<Track> tracks)
    {
        var ids = tracks.Where(t => t.IsOwn && Library.Song(t.Id) is not null && !Library.IsHidden(t.Id)).Select(t => t.Id).ToList();
        if (ids.Count == 0) return;
        Library.Hide(ids);
        _model.Show(ids.Count == 1 ? L.T("The file stays where it is.") : L.F("%lld songs removed from Your Files", ids.Count), "minus.circle", () => Library.Show(ids));
    }

    // MARK: Checking

    /// <summary>All folders can't be reached or some: for the page.</summary>
    public bool IsReachable(OwnRoot root) => !_unreachable.Contains(root.Id);
    public bool IsChecking { get; private set; }

    /// <summary>The app started, or is in front again: what is new or gone is found by itself, at most every ten minutes.</summary>
    public void CheckNowAndThen()
    {
        if (Library.Roots.Count == 0 || IsChecking || DateTime.UtcNow - _checked < Rest) return;
        var check = CheckAllAsync(again: false);
        if (_first.IsCompleted) _first = check;
        Watch(check);
    }

    /// <summary>What Android said about the music list when it was last asked.</summary>
    private bool _mayReadList = Platform.Current.MayReadMusicList;

    /// <summary>The songs of the music list can't be read because Android doesn't let Songless: after a no, or taken back later (Android
    /// does that by itself to apps that weren't used for months).</summary>
    public bool LacksAccess => Platform.Current.HasMusicList && MusicListRoot is not null && !Platform.Current.MayReadMusicList;

    /// <summary>The app is in front again. What the listener did meanwhile shows at once, not only after the next check: access to
    /// music given or taken in the settings, a card that is back.</summary>
    public void CameBack()
    {
        var isOther = Platform.Current.MayReadMusicList != _mayReadList;
        _mayReadList = Platform.Current.MayReadMusicList;
        if (isOther) Tell();
        if (IsChecking) return;
        if (Library.Roots.Where(r => _unreachable.Contains(r.Id) || isOther && r.Kind == OwnRoot.LibraryList).ToList() is { Count: > 0 } away && DateTime.UtcNow - _checked < Rest)
            Watch(CheckAwayAsync(away));
        else CheckNowAndThen();
    }

    private async Task CheckAwayAsync(IReadOnlyList<OwnRoot> away) => await MatchKnownAsync((await CheckAsync(away)).Added);

    /// <summary>Check Now and Try Again: what the listener may have put right is read once more.</summary>
    public void CheckNow()
    {
        if (Library.Roots.Count > 0) Watch(CheckAllAsync(again: true));
    }

    /// <summary>Only the kind of an error is told: its message may have a file's name.</summary>
    private static async void Watch(Task work)
    {
        try { await work; }
        catch (Exception e) { Log.Info($"own files: a check broke off ({e.GetType().Name})"); }
    }

    private async Task CheckAllAsync(bool again)
    {
        _checked = DateTime.UtcNow;
        var result = await CheckAsync([.. Library.Roots], again: again);
        await MatchKnownAsync(result.Added);
    }

    /// <summary>Stops the reading; what was read stays.</summary>
    public void Cancel() => _reading?.Cancel();

    private async Task<OwnResult> CheckAsync(IReadOnlyList<OwnRoot> roots, bool again = false, bool byHand = false)
    {
        await _turn.WaitAsync();
        using var stop = _reading = new CancellationTokenSource();
        var (added, notAdded, found, isFull) = (new List<string>(), new List<OwnNotAdded>(), 0, false);
        IsChecking = true;
        _mayReadList = Platform.Current.MayReadMusicList;
        _together = Clock;
        // Many small folders are listed in no time: nothing flickers for a check that finds nothing.
        Show(byHand || again || roots.Any(r => !_entries.Keys.Any(k => k.Root == r.Id)) && Library.All.Count == 0 ? new OwnProgress(0, 0) : null);
        try
        {
            var listings = await OnQuietThread(() => roots.Select(r => (Root: r, Listing: Platform.Current.ListOwn(r, stop.Token))).ToList());
            foreach (var (root, listing) in listings)
            {
                // (taken out meanwhile)
                if (Library.Roots.All(r => r.Id != root.Id)) continue;
                Take(root, listing);
                found += listing.Files.Count;
            }
            var plan = Library.Check(listings.Where(l => Library.Roots.Any(r => r.Id == l.Root.Id))
                .Select(l => new OwnFound(l.Root.Id, l.Listing.IsReachable, WithAway(l.Root.Id, l.Listing))), again, _ => true);
            await ReadAsync(plan.Read, byHand, stop.Token, (place, outcome, id, isBack, why) =>
            {
                if (outcome == OwnOutcome.New || isBack) added.Add(id!);
                else if (outcome == OwnOutcome.Full) isFull = true;
                else if (outcome is null) notAdded.Add(new OwnNotAdded(NameOf(place), why));
            });
            if (!stop.IsCancellationRequested) Library.Settle(plan);
            await BesideAsync();
            if (plan.Read.Count + plan.Gone.Count + plan.Back.Count > 0 || plan.Unreachable.Count > 0)
                Log.Info($"own files: {found} listed, {plan.Read.Count} to read, {added.Count} new, {notAdded.Count} refused, {plan.Gone.Count} gone, {plan.Unreachable.Count} folders out of reach");
            return new OwnResult(InOrder(added), notAdded, found, isFull, stop.IsCancellationRequested);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return new OwnResult(InOrder(added), notAdded, found, isFull, IsCancelled: true);
        }
        finally
        {
            IsChecking = false;
            _together = null;
            _reading = null;
            Show(null);
            _turn.Release();
            Tell();
        }
    }

    /// <summary>Two threads finish files in any order; an album goes into a playlist in its own.</summary>
    private List<string> InOrder(List<string> ids) => [.. OwnShelves.Sorted(ids.Distinct().Select(Library.Song).OfType<OwnSong>(), OwnSort.Album, L.Culture).Select(s => s.Id)];

    private void Show(OwnProgress? progress)
    {
        if (Equals(Progress, progress)) return;
        Progress = progress;
        ProgressChanged?.Invoke();
    }

    private void Take(OwnRoot root, OwnListing listing)
    {
        if (!listing.IsReachable)
        {
            _unreachable.Add(root.Id);
            return;
        }
        _unreachable.Remove(root.Id);
        _closed.RemoveWhere(c => c.Root == root.Id);
        if (listing.IsAway is { } away) _away[root.Id] = away;
        Forget(root.Id);
        foreach (var file in listing.Files) _entries[(root.Id, file.Path)] = file;
        foreach (var file in listing.Beside)
            if (_beside.TryGetValue((root.Id, file.Folder), out var there)) there.Add(file);
            else _beside[(root.Id, file.Folder)] = [file];
    }

    /// <summary>The files of a card that is out count as unchanged: they aren't gone, only away.</summary>
    private IReadOnlyList<OwnListed> WithAway(string root, OwnListing listing)
    {
        var files = listing.Files.Select(f => new OwnListed(f.Path, f.Size, f.Changed, f.IsCloud));
        if (listing.IsAway is not { } away) return [.. files];
        return [.. files, .. Library.All.SelectMany(s => s.Places).Where(p => p.Root == root && away(p.Path)).Select(p => new OwnListed(p.Path, p.Size, p.Changed))];
    }

    /// <summary>A file's name, for the listener only.</summary>
    public string NameOf(OwnPlace place) => _entries.TryGetValue((place.Root, place.Path), out var entry) && entry.Name.Length > 0 ? entry.Name
        : place.Path.Length == 0 ? Library.Roots.FirstOrDefault(r => r.Id == place.Root)?.Name ?? "?"
        : Uri.UnescapeDataString(place.Path) is var path ? path[(path.LastIndexOf('/') + 1)..] : "?";

    private sealed record Read(OwnPlace Place, OwnFile? File, OwnRefusal? Why, string? Cover);

    /// <summary>Reads files with two threads and takes them in here, in portions of a few milliseconds.</summary>
    private async Task ReadAsync(IReadOnlyList<OwnPlace> places, bool byHand, CancellationToken ct, Action<OwnPlace, OwnOutcome?, string?, bool, OwnRefusal> done)
    {
        if (places.Count == 0) return;
        var roots = Library.Roots.ToDictionary(r => r.Id);
        // What a leading number in a name means depends on the other names in the folder; two are enough to tell.
        var names = _entries.GroupBy(e => (e.Key.Root, e.Value.Folder)).ToDictionary(g => g.Key, g => g.Select(e => e.Value.Name).ToList());
        var jobs = new ConcurrentQueue<(OwnPlace Place, OwnRoot Root, string Name, List<string> Others)>(places.Where(p => roots.ContainsKey(p.Root)).Select(p =>
        {
            var entry = _entries.GetValueOrDefault((p.Root, p.Path));
            return (p, roots[p.Root], entry?.Name ?? roots[p.Root].Name, names.GetValueOrDefault((p.Root, entry?.Folder ?? "")) ?? []);
        }));
        var (all, handled) = (jobs.Count, 0);
        Show(new OwnProgress(0, all));
        var finished = new ConcurrentQueue<Read>();
        var readers = Task.WhenAll(Enumerable.Range(0, 2).Select(_ => OnQuietThread(() =>
        {
            while (!ct.IsCancellationRequested && jobs.TryDequeue(out var job))
            {
                if (ReadOne(job.Place, job.Root, job.Name, job.Others, ct) is { } read) finished.Enqueue(read);
            }
            return true;
        })));
        var folders = new HashSet<(string Root, string Folder)>();
        while (true)
        {
            var isLast = readers.IsCompleted;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 8 && finished.TryDequeue(out var read))
            {
                handled++;
                TakeIn(read, byHand, done);
                if (_entries.TryGetValue((read.Place.Root, read.Place.Path), out var entry)) folders.Add((read.Place.Root, entry.Folder));
            }
            Show(new OwnProgress(handled, all));
            if (isLast && finished.IsEmpty) break;
            await Task.Delay(finished.IsEmpty ? 60 : 16);
        }
        await readers;
        NameAlbums(folders);
        ct.ThrowIfCancellationRequested();
    }

    private void TakeIn(Read read, bool byHand, Action<OwnPlace, OwnOutcome?, string?, bool, OwnRefusal> done)
    {
        if (Library.Roots.All(r => r.Id != read.Place.Root)) return;
        if (read.File is not { } file)
        {
            Library.Refuse(read.Place, read.Why!.Value);
            done(read.Place, null, null, false, read.Why.Value);
            return;
        }
        // Its folder was taken out earlier, or it was removed and is chosen again: for the listener it is added like a new one.
        var isBack = file.Print is { } print && Library.Song(OwnSong.IdPrefix + print) is { } was && (Library.IsHidden(was.Id) ? byHand : was.Places.Count == 0);
        if (Library.Add(file, byHand) is not { } one)
        {
            done(read.Place, null, null, false, file.Facts.Problem switch { OwnProblem.Protected => OwnRefusal.Protected, OwnProblem.Unsupported => OwnRefusal.Unsupported, _ => OwnRefusal.Damaged });
            return;
        }
        var (outcome, id) = one;
        if (outcome != OwnOutcome.Full && Library.Song(id) is { } song)
        {
            // A copy elsewhere doesn't take the picture away.
            if (read.Cover is not null || song.Places is [var first, ..] && first == read.Place) Library.SetCover(id, read.Cover ?? (song.Cover is { } had && outcome != OwnOutcome.New ? Kept(song, had) : null));
            if (outcome == OwnOutcome.New) Links.Settle(id);
        }
        done(read.Place, outcome, id, isBack, default);
    }

    /// <summary>A picture that lay beside the file stays when the file is read again; one out of its tags went with them.</summary>
    private string? Kept(OwnSong song, string cover) => _besideCovers.Contains(cover) ? cover : null;

    private readonly HashSet<string> _besideCovers = new(StringComparer.Ordinal);

    /// <summary>Opens one file. Null: it isn't there any more, or the listener stopped.</summary>
    private Read? ReadOne(OwnPlace place, OwnRoot root, string name, List<string> others, CancellationToken ct)
    {
        try
        {
            using var bytes = new OwnBytes(Platform.Current.OpenOwn(root, place.Path));
            var file = OwnFile.Read(bytes, place, name, others.Where(o => o != name));
            if (file.Facts.Problem is not null) return new Read(place, file, null, null);
            if (!Platform.Current.CanPlayAsync(Platform.Current.OwnAddress(root, place.Path), file.Facts.Format, ct).GetAwaiter().GetResult()) return new Read(place, null, OwnRefusal.Unsupported, null);
            return new Read(place, file, null, file.Facts.Tags.Picture?.Read(bytes) is { } picture ? SaveCover(picture) : null);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or OperationCanceledException)
        {
            return null;
        }
        catch (Exception e)
        {
            // Nothing is known about what is in it: Try Again reads it once more.
            Log.Info($"own files: a {Path.GetExtension(name)} couldn't be read ({e.GetType().Name})");
            return new Read(place, null, OwnRefusal.NoAccess, null);
        }
    }

    /// <summary>Folders whose files name no album are the album.</summary>
    private void NameAlbums(HashSet<(string Root, string Folder)> folders)
    {
        folders.RemoveWhere(f => f.Folder.Length == 0);
        if (folders.Count == 0) return;
        var songs = new Dictionary<(string, string), (string Name, HashSet<string> Ids)>();
        foreach (var song in Library.All)
            foreach (var place in song.Places)
                if (_entries.TryGetValue((place.Root, place.Path), out var entry) && folders.Contains((place.Root, entry.Folder)))
                {
                    if (!songs.TryGetValue((place.Root, entry.Folder), out var there)) songs[(place.Root, entry.Folder)] = there = (entry.FolderName, []);
                    there.Ids.Add(song.Id);
                }
        foreach (var (name, ids) in songs.Values) Library.NameAlbum(name, isRoot: false, ids);
    }

    /// <summary>Threads of their own that give way to everything else.</summary>
    private static Task<T> OnQuietThread<T>(Func<T> work) => Task.Factory.StartNew(() =>
    {
        try { Thread.CurrentThread.Priority = ThreadPriority.Lowest; }
        catch (Exception e) when (e is ThreadStateException or PlatformNotSupportedException) { }
        return work();
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    // MARK: Pictures and lyrics beside the music

    /// <summary>After each check: cover.jpg for songs without a picture of their own, and which songs have an .lrc.</summary>
    private async Task BesideAsync()
    {
        if (_beside.Count == 0 && Library.All.All(s => s.Text != OwnSong.Beside)) return;
        var covers = new Dictionary<(string, string), List<string>>();
        var (with, without) = (new List<string>(), new List<string>());
        foreach (var song in Library.All)
        {
            if (song.Places.Count == 0 || !_entries.TryGetValue((song.Places[0].Root, song.Places[0].Path), out var entry)) continue;
            var there = _beside.GetValueOrDefault((song.Places[0].Root, entry.Folder));
            if (song.Cover is null && there?.Any(b => !IsLyrics(b.Name)) == true)
            {
                if (covers.TryGetValue((song.Places[0].Root, entry.Folder), out var list)) list.Add(song.Id);
                else covers[(song.Places[0].Root, entry.Folder)] = [song.Id];
            }
            var has = LyricsBeside(there, entry.Name) is not null;
            if (has && song.Text != OwnSong.Beside) with.Add(song.Id);
            else if (!has && song.Text == OwnSong.Beside) without.Add(song.Id);
        }
        foreach (var id in with) Library.SetText(id, OwnSong.Beside);
        foreach (var id in without) Library.SetText(id, null);
        foreach (var ((root, folder), songs) in covers)
        {
            if (Library.Roots.FirstOrDefault(r => r.Id == root) is not { } from) continue;
            var picture = _beside[(root, folder)].Where(b => !IsLyrics(b.Name)).OrderBy(b => Path.GetFileNameWithoutExtension(b.Name).ToLowerInvariant() switch { "cover" => 0, "folder" => 1, _ => 2 }).First();
            if (picture.Size > 32 * 1024 * 1024 || await OnQuietThread(() => SaveCover(ReadAll(from, picture))) is not { } file) continue;
            _besideCovers.Add(file);
            foreach (var id in songs) Library.SetCover(id, file);
        }
    }

    private static bool IsLyrics(string name) => name.EndsWith(".lrc", StringComparison.OrdinalIgnoreCase);

    private static OwnEntry? LyricsBeside(List<OwnEntry>? there, string name) => there?.FirstOrDefault(b => IsLyrics(b.Name) && b.Size <= LargestLyrics
        && Path.GetFileNameWithoutExtension(b.Name).Equals(Path.GetFileNameWithoutExtension(name), StringComparison.OrdinalIgnoreCase));

    private static byte[] ReadAll(OwnRoot root, OwnEntry file)
    {
        try
        {
            using var stream = Platform.Current.OpenOwn(root, file.Path);
            using var all = new MemoryStream();
            stream.CopyTo(all);
            return all.ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Draws a picture anew, 1000 pixels at most, and keeps it under what is in it: an album's is kept once. Null: it
    /// is none. One of more than 40 megapixels isn't opened, it would take the memory of the phone.</summary>
    private string? SaveCover(byte[] picture)
    {
        try
        {
            var name = Convert.ToHexStringLower(SHA1.HashData(picture)) + ".jpg";
            var path = Path.Combine(CoverFolder, name);
            if (File.Exists(path)) return name;
            using var codec = SKCodec.Create(new MemoryStream(picture));
            if (codec is null || (long)codec.Info.Width * codec.Info.Height is <= 0 or > MostPixels) return null;
            var longer = Math.Max(codec.Info.Width, codec.Info.Height);
            var k = Math.Min(1.0, LargestCover / (double)longer);
            var size = codec.GetScaledDimensions((float)k);
            using var read = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            if (codec.GetPixels(read.Info, read.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) return null;
            // The codec only knows halves and quarters. On white, where a PNG lets something through.
            var info = new SKImageInfo(Math.Max(1, (int)Math.Round(codec.Info.Width * k)), Math.Max(1, (int)Math.Round(codec.Info.Height * k)), SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var drawn = SKSurface.Create(info);
            drawn.Canvas.Clear(SKColors.White);
            using (var image = SKImage.FromBitmap(read)) drawn.Canvas.DrawImage(image, new SKRect(0, 0, info.Width, info.Height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            using var result = drawn.Snapshot();
            using var jpeg = result.Encode(SKEncodedImageFormat.Jpeg, 88);
            Directory.CreateDirectory(CoverFolder);
            var part = $"{path}.{Environment.CurrentManagedThreadId}.part";
            using (var file = File.Create(part)) jpeg.SaveTo(file);
            File.Move(part, path, true);
            return name;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The lyrics in the file or beside it: those beside it and the timed ones go before what is found elsewhere, the
    /// plain ones in it after.</summary>
    public async Task<(Lyrics? First, Lyrics? Plain)> LyricsAsync(Track track)
    {
        // What lies beside a file is known from the first check on.
        await Task.WhenAny(_first, Task.Delay(TimeSpan.FromSeconds(5)));
        if (Library.Song(track.Id) is not { } song || PlaceOf(song) is not { } place || Library.Roots.FirstOrDefault(r => r.Id == place.Root) is not { } root) return default;
        var entry = _entries.GetValueOrDefault((place.Root, place.Path));
        var beside = entry is null ? null : LyricsBeside(_beside.GetValueOrDefault((place.Root, entry.Folder)), entry.Name);
        if (beside is null && song.Text != OwnSong.Embedded) return default;
        var name = entry?.Name ?? root.Name;
        return await Task.Run(() =>
        {
            if (beside is not null && Of(Text(ReadAll(root, beside)), null) is { } lies) return (lies, null);
            try
            {
                using var bytes = new OwnBytes(Platform.Current.OpenOwn(root, place.Path));
                var tags = OwnFacts.Read(bytes, Path.GetExtension(name)).Tags;
                return (Of(tags.TimedText, null), Of(null, tags.Text));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return default((Lyrics?, Lyrics?)); }
        });

        static string Text(byte[] bytes)
        {
            using var reader = new StreamReader(new MemoryStream(bytes), System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        static Lyrics? Of(string? timed, string? plain)
        {
            if (timed is not null && LrcLibClient.ParseLrc(timed) is { Count: > 0 } lines) return new Lyrics(lines, L.T("Your Files"));
            var text = (plain ?? timed)?.ReplaceLineEndings("\n").Trim('\n', ' ');
            return string.IsNullOrWhiteSpace(text) ? null : new Lyrics([.. text.Split('\n').Select(l => new LyricLine(null, l.Trim()))], L.T("Your Files"));
        }
    }

    // MARK: Playing

    /// <summary>The file a song plays from. It is looked for before the player gets it, so that a file that is gone is told from
    /// one that is damaged. Any thread.</summary>
    public async Task<PlayableStream> ResolveStreamAsync(Track track, bool forceRefresh, CancellationToken ct)
    {
        while (true)
        {
            var at = await OnUi(() => Library.Song(track.Id) is { } song && PlaceOf(song) is { } place && Library.Roots.FirstOrDefault(r => r.Id == place.Root) is { } root
                ? (Song: song, Place: place, Root: root) : default).ConfigureAwait(false);
            if (at.Song is null) throw ProviderException.Unplayable("File not found.");
            ct.ThrowIfCancellationRequested();
            var isThere = await Task.Run(() =>
            {
                try
                {
                    using var file = Platform.Current.OpenOwn(at.Root, at.Place.Path);
                    return (bool?)true;
                }
                catch (FileNotFoundException) { return false; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
            }, ct).ConfigureAwait(false);
            if (isThere == true)
                return new PlayableStream(Platform.Current.OwnAddress(at.Root, at.Place.Path))
                {
                    Duration = at.Song.Seconds > 0 ? at.Song.Seconds : null, Bitrate = at.Song.Kbps * 1000, MimeType = MimeOf(at.Song.Format),
                    LoudnessDb = at.Song.Loudness - LoudnessMeter.Reference,
                };
            // The song may have another place; with none left it is missing, until a check finds it again.
            await OnUi(() => { Lose(at.Song.Id, at.Place, isGone: isThere == false); return true; }).ConfigureAwait(false);
        }
    }

    private void Lose(string id, OwnPlace place, bool isGone)
    {
        Log.Info(isGone ? "own files: a file is gone" : "own files: a file can't be opened now");
        if (!isGone) _closed.Add((place.Root, place.Path));
        else if (Library.Song(id) is { } song && song.Places.Any(p => p == place)) Library.Settle(new OwnPlan([], [place], [], [], [], [], []));
        else return;
        Tell();
    }

    private static async Task<T> OnUi<T>(Func<T> ask) => Dispatcher.UIThread.CheckAccess() ? ask() : await Dispatcher.UIThread.InvokeAsync(ask);

    private static string MimeOf(string format) => format switch
    {
        "mp3" => "audio/mpeg", "aac" => "audio/aac", "m4a" or "alac" => "audio/mp4", "webm" => "audio/webm", "mka" => "audio/x-matroska", _ => "audio/" + format,
    };

    /// <summary>The song's file is there, but Android doesn't let Songless read it.</summary>
    public bool IsNotAllowed(OwnSong song) => LacksAccess && song.State is OwnState.Ok or OwnState.Missing && song.Places.Any(p => p.Root == MusicListRoot!.Id);

    /// <summary>Nothing more is known than that the song's file isn't there.</summary>
    public bool IsJustGone(Track track) => Library.Song(track.Id) is not { } song || song.State is OwnState.Ok or OwnState.Missing && !IsNotAllowed(song);

    /// <summary>Why a song of the listener's didn't play.</summary>
    public string WhyNot(Track track)
    {
        if (Library.Song(track.Id) is not { } song) return L.T("The file isn't on this device, and it has no match.");
        if (IsHere(song)) return L.T("This file is damaged.");
        if (IsNotAllowed(song)) return Reason(OwnRefusal.NoAccess);
        return Reason(song.State);
    }

    public static string Reason(OwnState state) => L.T(state switch
    {
        OwnState.Damaged => "This file is damaged.",
        OwnState.Protected => "This file is copy-protected. Songless can't play it.",
        OwnState.Unsupported => "This device can't play this format.",
        _ => "File not found.",
    });

    public static string Reason(OwnRefusal why) => L.T(why switch
    {
        OwnRefusal.Protected => "This file is copy-protected. Songless can't play it.",
        OwnRefusal.Damaged => "This file is damaged.",
        OwnRefusal.NoAccess => "Songless isn't allowed to read this file.",
        OwnRefusal.Cloud => "This file is only in the cloud. Download it first.",
        _ => "This device can't play this format.",
    });

    public void Flush() => Library.Flush();
}
