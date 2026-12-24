using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Security.Cryptography;
using Microsoft.UI.Dispatching;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>
/// The listener's own music files on this PC (docs/own-files.md): looks through their folders, reads new files two at a time
/// on threads of low priority, keeps covers, and says where a song plays from. It never writes in a folder of the listener's
/// and never opens a file that is only in the cloud. Looking things up on the services is in OwnFiles.Lookup.cs.
/// Use from the UI thread, where <see cref="Library"/> lives; everything that touches a disk runs elsewhere.
/// </summary>
public sealed partial class OwnFiles
{
    /// <summary>How long Songless is in front before it looks for new files again.</summary>
    private static readonly TimeSpan CheckAgain = TimeSpan.FromMinutes(10);
    private const int Readers = 2;
    private const int MaxLrc = 512 * 1024;

    private readonly AppServices _services;
    private readonly string _covers;
    /// <summary>Folders that couldn't be reached last time.</summary>
    private readonly HashSet<string> _away = new(StringComparer.Ordinal);
    /// <summary>Folders taken out while the app runs: one that is being read isn't read to its end. Any thread.</summary>
    private readonly ConcurrentDictionary<string, bool> _removed = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _turn = new(1);
    private readonly DispatcherQueueTimer _told;
    private CancellationTokenSource? _reading;
    private DateTime _checkedAt;

    public OwnLibrary Library { get; }
    public OwnLinks Links { get; }

    /// <summary>What a run did with the files it read.</summary>
    /// <param name="Added">The ids of the new songs, in their order.</param>
    /// <param name="There">Of the files the listener chose, those that were songs already.</param>
    /// <param name="Refused">Files that weren't taken.</param>
    /// <param name="IsFull">There is no room for more songs.</param>
    /// <param name="WasStopped">The listener stopped it; what was read stays.</param>
    public sealed record Report(IReadOnlyList<string> Added, int There, int Refused, bool IsFull, bool WasStopped, int Seen);

    /// <summary>How far reading is. <paramref name="Of"/> is 0 while the folders are looked through.</summary>
    /// <param name="ByHand">The listener asked for it: a quiet look at launch shows nothing until it has something to read.</param>
    public sealed record Progress(int Done, int Of, bool ByHand);

    public Progress? Reading { get; private set; }

    /// <summary>Songs, folders or what is known of them changed (gathered; UI thread).</summary>
    public event Action? Changed;
    /// <summary><see cref="Reading"/> or <see cref="Fetching"/> moved on (UI thread).</summary>
    public event Action? Progressed;

    /// <summary>A song's cover is another one now (its <see cref="Track.ProviderID"/>).</summary>
    public event Action<string>? CoverChanged;

    public OwnFiles(AppServices services, SharedRecordStore records)
    {
        _services = services;
        var demo = services.IsDemo ? "-demo" : "";
        _covers = Path.Combine(AppServices.DataDirectory, "own-covers" + demo);
        Library = new OwnLibrary(Path.Combine(AppServices.DataDirectory, $"own-files{demo}.json"));
        services.ReportFileProblem("Your Files", Library.Problem);
        // Left behind by a version that went on reading a folder that was taken out.
        Library.DropLost();
        Library.SaveError += message => Log.Info($"own files: couldn't save ({message})");
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Library.Flush();
        Links = new OwnLinks(Library, records);
        _told = services.Dispatcher.CreateTimer();
        _told.IsRepeating = false;
        _told.Interval = TimeSpan.FromMilliseconds(250);
        _told.Tick += (_, _) => Changed?.Invoke();
        Library.Changed += () =>
        {
            (_albums, _artists) = (null, null);
            Tell();
        };
        StartLookup();
    }

    /// <summary>Tells once for many changes in a row; the first of them isn't put off by the later ones.</summary>
    private void Tell()
    {
        if (!_told.IsRunning) _told.Start();
    }

    // MARK: Where songs are

    /// <summary>The song plays from its file: it isn't missing or refused, and its folder can be reached.</summary>
    public bool IsHere(OwnSong song) => song.IsHere && song.Places.Any(p => !_away.Contains(p.Root));

    public bool IsHere(Track track) => track.IsOwn && Library.Song(track.Id) is { } song && !Library.IsHidden(song.Id) && IsHere(song);

    public bool IsAway(OwnRoot root) => _away.Contains(root.Id);

    /// <summary>The service's song a file is matched to; null for every other song and without a match.</summary>
    public Track? MatchOf(Track track) => track.IsOwn ? OwnShare.Shared(Links.Of(track)) : null;

    /// <summary>The song can't be played here at all: no file and no match.</summary>
    public bool IsLost(Track track) => track.IsOwn && !IsHere(track) && MatchOf(track) is null;

    private string? PathOf(OwnPlace place) => Library.Roots.FirstOrDefault(r => r.Id == place.Root)?.Key is { } root ? PathOf(root, place.Path) : null;

    private static string PathOf(string root, string path) => path.Length == 0 ? root : Path.Combine(root, path.Replace('/', '\\'));

    /// <summary>What a list says of a song that can't be played, in the app's language; null: nothing is wrong.</summary>
    public string? Trouble(Track track)
    {
        if (!track.IsOwn || IsHere(track)) return null;
        return Library.Song(track.Id)?.State switch
        {
            OwnState.Damaged => Strings.T("This file is damaged."),
            OwnState.Protected => Strings.T("This file is copy-protected. Songless can't play it."),
            OwnState.Unsupported => Strings.T("This device can't play this format."),
            _ => MatchOf(track) is { } match
                ? Strings.F("The file isn't on this device. Playing from {0}.", match.Provider.DisplayName())
                : Strings.T("The file isn't on this device, and it has no match."),
        };
    }

    /// <summary>Why a file isn't among the songs.</summary>
    public static string Why(OwnRefusal why) => why switch
    {
        OwnRefusal.Protected => Strings.T("This file is copy-protected. Songless can't play it."),
        OwnRefusal.Damaged => Strings.T("This file is damaged."),
        OwnRefusal.NoAccess => Strings.T("Songless isn't allowed to read this file."),
        OwnRefusal.Cloud => Strings.T("This file is only in the cloud. Download it first."),
        _ => Strings.T("This device can't play this format."),
    };

    // MARK: Playing

    /// <summary>What the engine asks for a song from a file. Any thread.</summary>
    public IStreamResolver Streams => new Resolver(this);

    private sealed class Resolver(OwnFiles own) : IStreamResolver
    {
        public async Task<PlayableStream> ResolveStreamAsync(Track track, bool forceRefresh, CancellationToken ct)
        {
            var (song, paths) = await own.OnUiAsync(() =>
            {
                Log.HideSong(track);
                var known = own.Library.Song(track.Id);
                return (known, (known?.Places.Select(own.PathOf).OfType<string>().ToList()) ?? []);
            }).ConfigureAwait(false);
            if (song is { State: OwnState.Protected }) throw Unplayable(OwnState.Protected);
            // A drive that sleeps, or a network share that is gone, answers after seconds.
            var there = await Task.Run(() => paths.Find(File.Exists), ct).ConfigureAwait(false);
            if (song is null || there is null)
            {
                await own.OnUiAsync(() => own.LookFor(song)).ConfigureAwait(false);
                throw Unplayable(OwnState.Missing);
            }
            return new PlayableStream(OwnAudio.UriOf(there)) { MimeType = OwnAudio.MimeOf(song.Format), Duration = song.Seconds > 0 ? song.Seconds : null, LoudnessDb = song.Loudness - LoudnessMeter.Reference, AudioId = track.Id };
        }

        private static ProviderException Unplayable(OwnState why) => ProviderException.Unplayable($"own file: {why}");
    }

    /// <summary>The song's file isn't where it was: its folder is away, or the song is missing. True when it was changed.</summary>
    private async Task<bool> LookFor(OwnSong? song)
    {
        if (song is null) return false;
        var roots = song.Places.Select(p => Library.Roots.FirstOrDefault(r => r.Id == p.Root)).OfType<OwnRoot>().DistinctBy(r => r.Id).ToList();
        var away = await Task.Run(() => roots.Where(r => !IsReachable(r)).Select(r => r.Id).ToList());
        foreach (var id in away) _away.Add(id);
        if (away.Count < roots.Count || roots.Count == 0) Library.SetState(song.Id, OwnState.Missing);
        Tell();
        return true;
    }

    /// <summary>The engine couldn't play a song from its file, or it broke off: the file is gone, or it is damaged.</summary>
    /// <param name="damaged">Because of what is in it, not for want of an audio device.</param>
    internal async Task FailedAsync(Track track, bool damaged)
    {
        if (Library.Song(track.Id) is not { } song) return;
        var paths = song.Places.Select(PathOf).OfType<string>().ToList();
        if (!await Task.Run(() => paths.Exists(File.Exists))) await LookFor(song);
        else if (damaged)
        {
            Log.Info($"own files: {song.Id} ({song.Format}) can't be played");
            Library.SetState(song.Id, OwnState.Damaged);
        }
    }

    private Task<T> OnUiAsync<T>(Func<T> ask) => OnUiAsync(() => Task.FromResult(ask()));

    private Task<T> OnUiAsync<T>(Func<Task<T>> ask)
    {
        if (_services.Dispatcher.HasThreadAccess) return ask();
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_services.Dispatcher.TryEnqueue(async () =>
            {
                try { done.SetResult(await ask()); }
                catch (Exception e) { done.SetException(e); }
            })) done.SetCanceled();
        return done.Task;
    }

    // MARK: Adding and removing

    /// <summary>Adds a folder and reads what is in it; null: it is there already.</summary>
    public async Task<Report?> AddFolderAsync(string path)
    {
        path = Whole(path);
        if (Library.Roots.Any(r => r is { Kind: OwnRoot.Folder, Key: { } key } && IsIn(path, key))) return null;
        var root = new OwnRoot(NewId(), OwnRoot.Folder, NameOf(path), path);
        // Folders that were added on their own are part of this one now.
        var inside = Library.Roots.Where(r => r.Key is { } key && IsIn(key, path)).Select(r => r.Id).ToList();
        Library.AddRoot(root);
        var report = await RunAsync([root], byHand: true, again: false);
        if (!report.WasStopped && !_away.Contains(root.Id)) foreach (var id in inside) RemoveRoot(id);
        return report;
    }

    /// <summary>Adds what was picked or dropped: files, and folders with all they hold.</summary>
    /// <param name="songs">Gets the ids of all songs among the files, also of those that were there.</param>
    public async Task<Report> AddAsync(IReadOnlyList<string> paths, List<string>? songs = null)
    {
        var (folders, files) = await Task.Run(() => (paths.Where(Directory.Exists).ToList(), paths.Where(File.Exists).ToList()));
        var all = new Report([], 0, 0, false, false, 0);
        foreach (var folder in folders)
        {
            if (await AddFolderAsync(folder) is { } report) all = Sum(all, report);
            else all = all with { There = all.There + 1 };
            // Cancel is for all that was chosen, not for one folder of it.
            if (all.WasStopped) return all;
        }
        var chosen = new List<(OwnRoot Root, string Path)>();
        foreach (var file in files.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // A file of a folder that is here needs no place of its own.
            if (Library.Roots.FirstOrDefault(r => r.Key is { } key && (r.Kind == OwnRoot.Folder ? IsIn(file, key) : Same(file, key))) is { } known)
            {
                chosen.Add((known, known.Kind == OwnRoot.Folder ? Path.GetRelativePath(known.Key!, file).Replace('\\', '/') : ""));
                continue;
            }
            var root = new OwnRoot(NewId(), OwnRoot.File, Path.GetFileName(file), file);
            Library.AddRoot(root);
            chosen.Add((root, ""));
        }
        if (chosen.Count > 0) all = Sum(all, await RunAsync([], byHand: true, again: true, chosen, songs));
        return all;
    }

    private static Report Sum(Report a, Report b) =>
        new([.. a.Added, .. b.Added], a.There + b.There, a.Refused + b.Refused, a.IsFull || b.IsFull, a.WasStopped || b.WasStopped, a.Seen + b.Seen);

    /// <summary>Takes a folder out. The files stay as they are.</summary>
    public void RemoveRoot(string id)
    {
        _removed[id] = true;
        _away.Remove(id);
        Library.RemoveRoot(id);
    }

    private static string NewId() => Guid.NewGuid().ToString("N")[..12];
    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Without the separator at its end, which only a drive keeps.</summary>
    private static string Whole(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool IsIn(string path, string folder) =>
        Same(path, folder) || path.StartsWith(folder.EndsWith('\\') ? folder : folder + '\\', StringComparison.OrdinalIgnoreCase);

    private static string NameOf(string path) => Path.GetFileName(path) is { Length: > 0 } name ? name : path;

    /// <summary>Windows' own music folder, to suggest it. Nothing in it is read before the listener adds it.</summary>
    public static string? MusicFolder => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic) is { Length: > 0 } path ? path : null;

    public bool HasMusicFolder => MusicFolder is { } music && Library.Roots.Any(r => r is { Kind: OwnRoot.Folder, Key: { } key } && IsIn(music, key));

    // MARK: Checking

    /// <summary>A quiet look for new files a moment after the start.</summary>
    internal void Start()
    {
        var timer = _start = _services.Dispatcher.CreateTimer();
        timer.IsRepeating = false;
        timer.Interval = TimeSpan.FromSeconds(4);
        timer.Tick += (_, _) =>
        {
            CheckByItself();
            ResumeFetching();
        };
        timer.Start();
    }

    /// <summary>Held: nothing else keeps a timer from being collected before it ticks.</summary>
    private DispatcherQueueTimer? _start;

    /// <summary>Songless came to the front.</summary>
    internal void WindowActivated()
    {
        if (_checkedAt != default && DateTime.UtcNow - _checkedAt > CheckAgain) CheckByItself();
    }

    private async void CheckByItself()
    {
        if (Library.Roots.Count == 0 || Reading is not null || GameMode.HoldsBack(CheckByItself)) return;
        try
        {
            await RunAsync(Library.Roots, byHand: false, again: false);
        }
        catch (Exception e)
        {
            Log.Error("own files: check", e);
        }
    }

    /// <summary>Check Now and Try Again: also looks once more at files that couldn't be read.</summary>
    public Task<Report> CheckAsync() => RunAsync(Library.Roots, byHand: true, again: true);

    /// <summary>Stops reading. What was read stays.</summary>
    public void Stop() => _reading?.Cancel();

    /// <summary>One file as it was read, on its way to the library.</summary>
    private sealed record Read(OwnPlace Place, OwnFile? File, OwnRefusal? Why, string? Cover, bool HasLrc);

    private async Task<Report> RunAsync(IReadOnlyList<OwnRoot> roots, bool byHand, bool again, IReadOnlyList<(OwnRoot Root, string Path)>? files = null, List<string>? songs = null)
    {
        await _turn.WaitAsync();
        var stop = _reading = new CancellationTokenSource();
        var watch = Stopwatch.StartNew();
        var (added, there, refused, isFull) = (new List<string>(), 0, 0, false);
        var taken = new List<string>();
        var plan = new OwnPlan([], [], [], [], [], [], []);
        var seen = 0;
        try
        {
            Reading = byHand ? new Progress(0, 0, true) : null;
            Progressed?.Invoke();
            // (one taken out while this waited its turn)
            roots = [.. roots.Where(r => !_removed.ContainsKey(r.Id))];
            IReadOnlyList<OwnPlace> read;
            var folders = new Dictionary<(string Root, string Folder), List<string>>();
            try
            {
                if (files is null)
                {
                    var found = await Task.Run(() => Lowered(() => roots.Select(r => List(r, stop.Token)).ToList()), stop.Token);
                    found.RemoveAll(f => _removed.ContainsKey(f.Root));
                    seen = found.Sum(f => f.Files.Count);
                    foreach (var root in found)
                        if (root.IsReachable) _away.Remove(root.Root);
                        else _away.Add(root.Root);
                    plan = Library.Check(found, again);
                    read = plan.Read;
                    refused += plan.Cloud.Count;
                    foreach (var root in found)
                        foreach (var file in root.Files)
                            Names(folders, root.Root, FolderOf(file.Path)).Add(NameIn(file.Path, roots, root.Root));
                }
                else
                {
                    var listed = await Task.Run(() => files.Select(f => Look(f.Root, f.Path)).ToList(), stop.Token);
                    foreach (var (place, isCloud) in listed.Where(l => l.IsCloud)) Library.Refuse(place!, OwnRefusal.Cloud);
                    refused += listed.Count(l => l.IsCloud);
                    read = [.. listed.Where(l => l is { Place: not null, IsCloud: false }).Select(l => l.Place!)];
                    seen = listed.Count;
                    foreach (var place in read) Names(folders, place.Root, FolderOf(place.Path)).Add(NameIn(place.Path, Library.Roots, place.Root));
                }
            }
            catch (OperationCanceledException)
            {
                return new Report([], 0, 0, false, true, 0);
            }
            if (read.Count > 0) await ReadAllAsync();
            // Stopped in the middle, a file that is gone may be one that moved and wasn't read yet.
            if (!stop.IsCancellationRequested) Library.Settle(plan);
            // Also songs whose tags were changed: what the folder's name gave them went with the old ones.
            NameAlbums(taken);
            added = InOrder(added);
            if (songs is { Count: > 1 } && InOrder(songs) is var inOrder)
            {
                songs.Clear();
                songs.AddRange(inOrder);
            }
            if (added.Count > 0) await CompareAsync(added);
            if (files is null && !stop.IsCancellationRequested) await CleanCoversAsync();
            if (read.Count > 0 || byHand)
                Log.Info($"own files: {seen} files, {read.Count} read, {added.Count} songs added, {refused} not, {plan.Unreachable.Count} folders away, {watch.ElapsedMilliseconds} ms{(stop.IsCancellationRequested ? ", stopped" : "")}");
            return new Report(added, there, refused, isFull, stop.IsCancellationRequested, seen);

            async Task ReadAllAsync()
            {
                var paths = read.Select(p => PathOf(p)).ToList();
                var next = -1;
                var results = new ConcurrentQueue<Read>();
                var covers = new ConcurrentDictionary<string, string?>(StringComparer.Ordinal);
                var threads = Enumerable.Range(0, Math.Min(Readers, read.Count)).Select(_ => Task.Factory.StartNew(() => Lowered(() =>
                {
                    while (!stop.IsCancellationRequested && Interlocked.Increment(ref next) is var i && i < read.Count)
                    {
                        var place = read[i];
                        if (_removed.ContainsKey(place.Root)) continue;
                        var others = folders.GetValueOrDefault((place.Root, FolderOf(place.Path))) ?? [];
                        if (paths[i] is { } path && ReadFile(place, path, others, covers, stop.Token) is { } result) results.Enqueue(result);
                    }
                    return true;
                }), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
                var all = Task.WhenAll(threads);
                var done = 0;
                Reading = new Progress(0, read.Count, byHand);
                Progressed?.Invoke();
                while (true)
                {
                    var last = all.IsCompleted;
                    // Songs come in as they are read, a few milliseconds of the UI thread at a time.
                    var slice = Stopwatch.StartNew();
                    while (slice.ElapsedMilliseconds < 6 && results.TryDequeue(out var result))
                    {
                        Take(result);
                        done++;
                    }
                    Reading = new Progress(done, read.Count, byHand);
                    Progressed?.Invoke();
                    if (last && results.IsEmpty) break;
                    if (results.IsEmpty) await Task.WhenAny(all, Task.Delay(120));
                    else await Task.Delay(10);
                }
                await all;
            }

            void Take(Read read)
            {
                // Its folder was taken out while it was read: a song from it would belong to nothing.
                if (_removed.ContainsKey(read.Place.Root)) return;
                if (read.Why is { } why)
                {
                    Library.Refuse(read.Place, why);
                    refused++;
                    return;
                }
                if (Library.Add(read.File!, byHand: files is not null) is not var (outcome, id))
                {
                    refused++;
                    return;
                }
                if (outcome == OwnOutcome.Full)
                {
                    isFull = true;
                    return;
                }
                if (outcome == OwnOutcome.New) added.Add(id);
                else if (files is not null && outcome != OwnOutcome.Hidden) there++;
                songs?.Add(id);
                taken.Add(id);
                if (Library.Song(id) is not { } song) return;
                // A copy of a song has a say only where the first file has nothing.
                if (read.Cover != song.Cover && (read.Cover is not null || song.Places[0] == read.Place))
                {
                    Library.SetCover(id, read.Cover);
                    CoverChanged?.Invoke(song.Key);
                }
                if (read.HasLrc) Library.SetText(id, OwnSong.Beside);
                else if (song.Text == OwnSong.Beside && song.Places[0] == read.Place) Library.SetText(id, null);
                Links.Settle(id);
            }
        }
        finally
        {
            _reading = null;
            stop.Dispose();
            if (files is null) _checkedAt = DateTime.UtcNow;
            Reading = null;
            _turn.Release();
            Tell();
            Progressed?.Invoke();
        }

        static List<string> Names(Dictionary<(string, string), List<string>> folders, string root, string folder) =>
            folders.TryGetValue((root, folder), out var names) ? names : folders[(root, folder)] = [];
        static string NameIn(string path, IReadOnlyList<OwnRoot> roots, string root) => path.Length == 0 ? roots.First(r => r.Id == root).Name : path[(path.LastIndexOf('/') + 1)..];
    }

    /// <summary>Two threads finish files in any order; an album goes into a playlist in its own.</summary>
    private List<string> InOrder(List<string> ids) => [.. OwnShelves.Sorted(ids.Distinct().Select(Library.Song).OfType<OwnSong>(), OwnSort.Album, Culture).Select(s => s.Id)];

    private static string FolderOf(string path) => path.LastIndexOf('/') is >= 0 and var slash ? path[..slash] : "";

    /// <summary>Runs on a thread of its own or the pool's, behind everything that is heard or seen.</summary>
    internal static T Lowered<T>(Func<T> work)
    {
        var before = Thread.CurrentThread.Priority;
        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        try { return work(); }
        finally { Thread.CurrentThread.Priority = before; }
    }

    // MARK: Looking through folders

    private static bool IsReachable(OwnRoot root) => root.Key is { } key && (root.Kind == OwnRoot.File ? Directory.Exists(Path.GetDirectoryName(key)) : Directory.Exists(key));

    /// <summary>A folder's music files with those of the folders in it. One that may not be read is left out, and one behind a
    /// link is looked through once.</summary>
    private static OwnFound List(OwnRoot root, CancellationToken ct)
    {
        try
        {
            if (root.Key is not { } key || !IsReachable(root)) return new OwnFound(root.Id, false, []);
            if (root.Kind == OwnRoot.File)
            {
                var file = new FileInfo(key);
                return new OwnFound(root.Id, true, file.Exists ? [new OwnListed("", file.Length, Seconds(file.LastWriteTimeUtc), IsCloud(file.Attributes))] : []);
            }
            var files = new List<OwnListed>();
            var links = new List<string>();
            var waiting = new Stack<(string Path, string From)>([(key, "")]);
            while (waiting.TryPop(out var folder))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    foreach (var (name, size, changed, attributes, isFolder) in new FileSystemEnumerable<(string, long, DateTimeOffset, FileAttributes, bool)>(folder.Path,
                        (ref FileSystemEntry e) => (e.FileName.ToString(), e.Length, e.LastWriteTimeUtc, e.Attributes, e.IsDirectory),
                        new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System }))
                    {
                        if (!isFolder)
                        {
                            if (OwnScan.IsMusic(name)) files.Add(new OwnListed(folder.From + name, size, Seconds(changed), IsCloud(attributes)));
                            continue;
                        }
                        var path = Path.Combine(folder.Path, name);
                        if (attributes.HasFlag(FileAttributes.ReparsePoint) && Target(path) is { } target)
                        {
                            // Into this folder or above it, or a second way to the same place.
                            if (IsIn(target, key) || IsIn(key, target) || links.Exists(l => IsIn(target, l) || IsIn(l, target))) continue;
                            links.Add(target);
                        }
                        waiting.Push((path, $"{folder.From}{name}/"));
                    }
                }
                catch (Exception e) when (e is UnauthorizedAccessException or IOException && folder.From.Length > 0)
                {
                    Log.Info($"own files: a folder couldn't be looked through ({e.GetType().Name})");
                }
            }
            files.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
            return new OwnFound(root.Id, true, files);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            Log.Info($"own files: a folder can't be reached ({e.GetType().Name})");
            return new OwnFound(root.Id, false, []);
        }

        // Null for the folders of OneDrive, which are reparse points too but lead nowhere else.
        static string? Target(string path)
        {
            try { return Directory.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName is { } target ? Whole(target) : null; }
            catch (IOException) { return null; }
        }
    }

    private static (OwnPlace? Place, bool IsCloud) Look(OwnRoot root, string path)
    {
        var file = new FileInfo(PathOf(root.Key!, path));
        return file.Exists ? (new OwnPlace(root.Id, path, file.Length, Seconds(file.LastWriteTimeUtc)), IsCloud(file.Attributes)) : (null, false);
    }

    private static long Seconds(DateTimeOffset at) => at.ToUnixTimeSeconds();

    /// <summary>Opening it would download it (OneDrive and the like): FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS, _ON_OPEN, OFFLINE.</summary>
    private static bool IsCloud(FileAttributes attributes) => ((int)attributes & (0x400000 | 0x40000 | 0x1000)) != 0;

    // MARK: Reading a file

    /// <summary>Null: it is gone meanwhile, or reading was stopped.</summary>
    private Read? ReadFile(OwnPlace place, string path, IReadOnlyList<string> others, ConcurrentDictionary<string, string?> covers, CancellationToken ct)
    {
        try
        {
            using var bytes = OwnBytes.Open(path);
            var name = Path.GetFileName(path);
            var file = OwnFile.Read(bytes, place, name, others.Where(o => o != name));
            if (file.Facts.Problem is not null) return new Read(place, file, null, null, false);
            using (var audio = OwnAudio.Open(path, OwnAudio.MimeOf(file.Facts.Format)))
                if (!OwnProbe.Plays(audio, ct)) return new Read(place, null, OwnRefusal.Unsupported, null, false);
            var cover = file.Facts.Tags.Picture?.Read(bytes) is { } picture ? Cover(picture, covers) : null;
            return new Read(place, file, null, cover ?? CoverBeside(Path.GetDirectoryName(path)!, covers), LrcOf(path) is { Exists: true, Length: <= MaxLrc });
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new Read(place, null, OwnRefusal.NoAccess, null, false);
        }
        catch (Exception e)
        {
            Log.Info($"own files: a {Path.GetExtension(path)} file couldn't be read ({e.GetType().Name})");
            return new Read(place, null, OwnRefusal.Damaged, null, false);
        }
    }

    private static FileInfo LrcOf(string path) => new(Path.ChangeExtension(path, ".lrc"));

    /// <summary>The lyrics that are in the file or beside it.</summary>
    /// <returns>With times from the <c>.lrc</c>, with times from the file, without.</returns>
    internal async Task<(Lyrics? Beside, Lyrics? Timed, Lyrics? Plain)> LyricsAsync(Track track)
    {
        if (Library.Song(track.Id) is not { IsHere: true } song) return default;
        var paths = song.Places.Select(PathOf).OfType<string>().ToList();
        return await Task.Run(() =>
        {
            Lyrics? beside = null, timed = null, plain = null;
            foreach (var path in paths.Where(File.Exists))
            {
                try
                {
                    if (beside is null && LrcOf(path) is { Exists: true, Length: <= MaxLrc } lrc) beside = TextFile(File.ReadAllBytes(lrc.FullName)) is var words ? Of(words) ?? Words(words) : null;
                    if (song.Text != OwnSong.Embedded && beside is not null) break;
                    using var bytes = OwnBytes.Open(path);
                    var tags = OwnFacts.Read(bytes, Path.GetExtension(path)).Tags;
                    timed ??= Of(tags.TimedText);
                    plain ??= Words(tags.Text);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Log.Info($"own files: no lyrics from {song.Id} ({e.GetType().Name})");
                }
            }
            return (beside, timed, plain);
        });

        static Lyrics? Words(string? text) => string.IsNullOrWhiteSpace(text) ? null
            : new Lyrics([.. text.ReplaceLineEndings("\n").Trim().Split('\n').Select(l => new LyricLine(null, l.Trim()))], Strings.T("Your Files"));
        static Lyrics? Of(string? lrc) => lrc is not null && LrcLibClient.ParseLrc(lrc) is { Count: > 0 } lines ? new Lyrics(lines, Strings.T("Your Files")) : null;
    }

    /// <summary>A text file as Windows programs write them: UTF-8, UTF-16 with its mark, or Latin-1.</summary>
    private static string TextFile(byte[] bytes)
    {
        if (bytes is [0xFF, 0xFE, ..]) return System.Text.Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes is [0xFE, 0xFF, ..]) return System.Text.Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        var start = bytes is [0xEF, 0xBB, 0xBF, ..] ? 3 : 0;
        try { return new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, start, bytes.Length - start); }
        catch (System.Text.DecoderFallbackException) { return System.Text.Encoding.Latin1.GetString(bytes); }
    }

    /// <summary>Folders whose files name no album are the album.</summary>
    private void NameAlbums(IReadOnlyList<string> added)
    {
        var touched = added.Select(Library.Song).OfType<OwnSong>().Where(s => s.Album is null).SelectMany(s => s.Places).Select(p => (p.Root, FolderOf(p.Path))).ToHashSet();
        if (touched.Count == 0) return;
        var roots = Library.Roots.Where(r => r.Kind == OwnRoot.Folder).ToDictionary(r => r.Id);
        var songs = new Dictionary<(string Root, string Folder), List<string>>();
        foreach (var song in Library.All)
            foreach (var place in song.Places)
                if ((place.Root, FolderOf(place.Path)) is var folder && touched.Contains(folder))
                    if (songs.TryGetValue(folder, out var there)) there.Add(song.Id);
                    else songs[folder] = [song.Id];
        foreach (var (folder, ids) in songs)
            if (roots.TryGetValue(folder.Root, out var root))
                Library.NameAlbum(folder.Folder.Length == 0 ? root.Name : folder.Folder[(folder.Folder.LastIndexOf('/') + 1)..], folder.Folder.Length == 0, ids);
    }
}
