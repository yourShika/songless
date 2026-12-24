using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Mock;
using Songless.Mobile.App;
using Songless.Mobile.Design;
using Songless.Mobile.Pages;
using Songless.Mobile.Views;

/// <summary>
/// <c>songless-shots &lt;folder&gt; --checks</c>: hundreds of songs come quickly from another device while hundreds are saved
/// and wait, with the Downloads page and a playlist's row on screen. The app has to stay usable, and what was cancelled or
/// removed must not come back. Made-up songs from a file, no network.
/// </summary>
internal static class DownloadChecks
{
    private const int Saved = 300, Waiting = 500;

    public static IEnumerable<(string, Func<string?>)> All(AppModel model, Shell shell, Action<double> pump) =>
    [
        ("downloads-pace", Pace),
        ("downloads-pour", () => Pour(model, shell, pump)),
        ("downloads-stay-gone", () => StayGone(model, pump)),
        ("downloads-disk-full", () => DiskFull(model, pump)),
        ("downloads-full-queued-cancelled", () => FullQueuedCancelled(model, pump)),
        ("downloads-full-missed-notice", () => FullMissedNotice(model, pump)),
        ("downloads-full-line-refused", () => FullLineRefused(model, pump)),
        ("downloads-smart-removal", () => SmartRemoval(model, pump)),
        ("downloads-stand-in", () => StandIn(model, pump)),
        ("downloads-failed-copies", () => FailedCopies(model, shell, pump)),
        ("downloads-any-thread", () => AnyThread(model, pump)),
        ("downloads-liked-copy", () => LikedCopy(model, pump)),
        ("downloads-liked-rest", () => LikedRest(model, pump)),
        ("downloads-pieces-rest", () => PiecesRest(model, pump)),
    ];

    private static List<Track> Songs(string name, int count) =>
    [
        .. Enumerable.Range(0, count).Select(i => new Track
        {
            ProviderID = $"{name}{i}", Provider = ProviderId.SoundCloud, Title = $"Test Song {name} {i}", Duration = 200,
            Artists = [new ArtistRef(null, "Sample Artist")], Extra = new Dictionary<string, string> { ["permalink"] = $"https://example.com/sample/{name}{i}" },
        }),
    ];

    /// <summary>The cases of RedrawPaceTests.swift.</summary>
    private static string? Pace()
    {
        static TimeSpan At(double seconds) => TimeSpan.FromSeconds(seconds);
        var pace = new RedrawPace();
        if (pace.Changed(At(10)) != At(0)) return "the first change isn't shown at once";
        if (pace.Changed(At(10)) is not null) return "a second one before that is shown for itself";
        pace.Shown(At(10));
        if (pace.Changed(At(10.1)) != At(0.4)) return "a change soon after isn't shown half a second after the last";
        if (pace.Changed(At(10.3)) is not null) return "more changes on the way are shown for themselves";
        pace.Shown(At(10.5));
        if (pace.Changed(At(12)) != At(0)) return "a change after a quiet time isn't shown at once";
        // Shown for another reason meanwhile: the next change counts from there.
        pace.Shown(At(12.2));
        return pace.Changed(At(12.3)) == At(0.4) ? null : "what was shown in between doesn't count";
    }

    private static string? Pour(AppModel model, Shell shell, Action<double> pump)
    {
        var downloads = model.Downloads;
        var audio = new Quick();
        model.Streams.ForAll(audio);
        var (first, more) = (Songs("a", Saved), Songs("b", Waiting));
        var filling = Stopwatch.StartNew();
        downloads.Download(first);
        while (downloads.PendingCount > 0 && filling.Elapsed < TimeSpan.FromMinutes(3)) pump(0.05);
        if (downloads.PendingCount > 0) return $"{downloads.PendingCount} of {Saved} songs still wait after {filling.Elapsed.TotalSeconds:0} s";
        Console.WriteLine($"     {Saved} songs saved in {filling.Elapsed.TotalSeconds:0.0} s");

        audio.Takes = TimeSpan.FromSeconds(0.9); // two at a time: about two songs a second
        model.Tab = AppTab.Library;
        model.Open(new DownloadsPage());
        var row = new Window { Width = 412, Height = 300, Content = new DownloadRow(() => more, new KeptCollection { Kind = "playlist", ProviderID = "p" }, new PageTint(null)) };
        row.Show();
        downloads.Download(more);
        pump(2);
        var changes = 0;
        void Count() => changes++;
        downloads.Changed += Count;
        var stalls = 0;
        var (before, busy, longest, clock) = (Saved + Waiting - downloads.PendingCount, 0.0, 0.0, Stopwatch.StartNew());
        while (clock.Elapsed < TimeSpan.FromSeconds(12))
        {
            var start = clock.Elapsed.TotalMilliseconds;
            Dispatcher.UIThread.RunJobs();
            Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var took = clock.Elapsed.TotalMilliseconds - start;
            busy += took;
            longest = Math.Max(longest, took);
            if (took > 120) stalls++;
            Thread.Sleep(5);
        }
        downloads.Changed -= Count;
        var came = Saved + Waiting - downloads.PendingCount - before;
        Console.WriteLine($"     {came} songs in 12 s: UI thread busy {busy / 12000:P0}, {busy / Math.Max(1, came):0} ms a song, longest {longest:0} ms ({stalls} over 120), {changes / 12.0:0.0} changes a second");
        row.Close();
        downloads.CancelAll();
        pump(1.5);
        var said = string.Join('|', shell.Stack.Top.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        shell.Stack.Pop();
        pump(0.8);
        if (came < 12) return $"only {came} songs came";
        if (changes > 12 * 2.5) return $"the views were told {changes} times in 12 s";
        // A song comes every half second. Once or twice it may be the computer, busy with something else.
        if (stalls > 4) return $"the UI thread stood still {stalls} times, for up to {longest:0} ms";
        return said.Contains(downloads.Summary) ? null : "the page doesn't show the last state";
    }

    /// <summary>What the files say, as the next start reads them.</summary>
    private static string? StayGone(AppModel model, Action<double> pump)
    {
        var downloads = model.Downloads;
        var audio = new Quick();
        model.Streams.ForAll(audio);
        var songs = Songs("c", 12);
        downloads.Download(songs.Take(6));
        for (var i = 0; i < 200 && downloads.PendingCount > 0; i++) pump(0.05);
        audio.Takes = TimeSpan.FromSeconds(30);
        downloads.Download(songs.Skip(6));
        downloads.Cancel(songs[6]);
        downloads.Cancel(songs[11]);
        downloads.Remove(songs[..2]);
        downloads.Flush();
        var store = new DownloadStore(downloads.Store.Folder);
        var line = new DownloadQueueFile(downloads.Store.Folder).Load().Songs.Select(t => t.Id).ToList();
        downloads.RemoveAll();
        downloads.Flush();
        if (songs.Take(2).Any(store.IsDownloaded)) return "a removed song is still in the list";
        if (!songs.Skip(2).Take(4).All(store.IsDownloaded)) return "a saved song is missing";
        if (line.Contains(songs[6].Id) || line.Contains(songs[11].Id)) return "a cancelled song waits again";
        if (!line.Order().SequenceEqual(songs.Skip(7).Take(4).Select(t => t.Id).Order())) return $"{line.Count} songs wait instead of 4";
        return new DownloadStore(downloads.Store.Folder).Count == 0 ? null : "Remove All left songs";
    }

    /// <summary>The list of saved songs can't be written: the songs stay in the line on the disk, so the next start fetches
    /// them again, the listener is told once, and with space again both files are right.</summary>
    private static string? DiskFull(AppModel model, Action<double> pump)
    {
        var downloads = model.Downloads;
        model.Streams.ForAll(new Quick());
        var songs = Songs("d", 6);
        downloads.Download(songs[..2]);
        for (var i = 0; i < 200 && downloads.PendingCount > 0; i++) pump(0.05);
        downloads.Flush();
        var folder = downloads.Store.Folder;
        var full = new Full(folder, DownloadStore.IndexFileName);
        var told = new List<string>();
        void Tell(Toast toast) => told.Add(toast.Text);
        model.ToastShown += Tell;
        HashSet<string> Listed() => [.. new DownloadStore(folder).All.Select(s => s.Id)];
        HashSet<string> all;
        List<string> left;
        List<string> Line() => [.. new DownloadQueueFile(folder).Load().Songs.Select(t => t.Id)];
        try
        {
            downloads.Download(songs[2..]);
            for (var i = 0; i < 200 && downloads.PendingCount > 0; i++) pump(0.05);
            if (downloads.PendingCount > 0) return "the songs didn't come";
            pump(2.5);
            downloads.Flush();
            pump(0.1);
            var (listed, line) = (Listed(), Line());
            if (listed.Count != 2) return $"the list on the disk has {listed.Count} songs: nothing was refused";
            if (songs[2..].FirstOrDefault(t => !line.Contains(t.Id)) is { } lost) return $"{lost.Id} is in neither file: lost at the next start";
            if (!songs.All(downloads.IsDownloaded)) return "a saved song isn't shown as saved";
            if (told.Count != 1) return $"the listener was told {told.Count} times";
            if (Full.IsReal && told[0] != L.T("There isn't enough free space on this phone.")) return "he was told: " + told[0];
        }
        finally
        {
            model.ToastShown -= Tell;
            full.Dispose();
            downloads.Flush();
            (all, left) = (Listed(), Line());
            downloads.RemoveAll();
            downloads.Flush();
        }
        if (!songs.All(t => all.Contains(t.Id))) return $"with space again the list has {all.Count} songs instead of 6";
        return left.Count == 0 ? null : $"with space again {left.Count} saved songs still wait";
    }

    /// <summary>A file the disk refuses until this is disposed.</summary>
    private sealed class Full : IDisposable
    {
        /// <summary>On Linux a full disk can be had; elsewhere the file just can't be written.</summary>
        public static bool IsReal => OperatingSystem.IsLinux();
        private readonly string _temp;

        public Full(string folder, string file)
        {
            _temp = Path.Combine(folder, file + ".tmp");
            if (IsReal) File.CreateSymbolicLink(_temp, "/dev/full");
            else Directory.CreateDirectory(_temp);
        }

        public void Dispose()
        {
            if (IsReal) File.Delete(_temp);
            else if (Directory.Exists(_temp)) Directory.Delete(_temp);
        }
    }

    /// <summary>The dispatcher's own loop for a while: its timers run there, and hardly otherwise.</summary>
    internal static void Loop(double seconds)
    {
        using var over = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        Dispatcher.UIThread.MainLoop(over.Token);
    }

    /// <summary>The next start: the songs that are there, and those that are downloaded then.</summary>
    private static (HashSet<string> Here, List<string> Waiting) NextStart(string folder)
    {
        var store = new DownloadStore(folder, gathers: TimeSpan.FromHours(1));
        var queue = new DownloadQueue();
        foreach (var list in new DownloadLine(store, new DownloadQueueFile(folder), new DownloadQueueFile(Path.Combine(folder, "auto"))).Read())
            queue.Enqueue(list.Songs, store.IsDownloaded);
        return ([.. store.All.Select(s => s.Id)], [.. queue.Waiting.Select(j => j.Id)]);
    }

    /// <summary>The list of saved songs can't be written, and the listener goes on: what he queues is there at the next start,
    /// what he cancels or removes stays gone, and what is saved isn't downloaded again.</summary>
    private static string? FullQueuedCancelled(AppModel model, Action<double> pump)
    {
        var downloads = model.Downloads;
        var audio = new Quick();
        model.Streams.ForAll(audio);
        var songs = Songs("g", 9);
        var folder = downloads.Store.Folder;
        downloads.Download(songs[..2]);
        for (var i = 0; i < 200 && downloads.PendingCount > 0; i++) pump(0.05);
        // One of the two places is taken for as long as this runs.
        audio.Takes = TimeSpan.FromSeconds(60);
        downloads.Download([songs[6]]);
        pump(0.2);
        downloads.Flush();
        using var full = new Full(folder, DownloadStore.IndexFileName);
        try
        {
            audio.Takes = TimeSpan.Zero;
            downloads.Download(songs[2..5]);
            for (var i = 0; i < 200 && downloads.PendingCount > 1; i++) pump(0.05);
            Loop(1.5);
            audio.Takes = TimeSpan.FromSeconds(60);
            downloads.Download([songs[5], songs[7], songs[8]]);
            downloads.Cancel(songs[6]);
            downloads.Remove(songs[4]);
            downloads.Flush();
            // Android ends the app here.
            if (new DownloadStore(folder, gathers: TimeSpan.FromHours(1)).Count != 2) return "nothing was refused";
            var (here, waiting) = NextStart(folder);
            var wrong = new List<string>();
            if (waiting.Contains(songs[6].Id)) wrong.Add("a cancelled song comes back");
            if (here.Contains(songs[4].Id) || waiting.Contains(songs[4].Id)) wrong.Add("a removed song comes back");
            if (new[] { 5, 7, 8 }.Count(i => !waiting.Contains(songs[i].Id)) is > 0 and var lost) wrong.Add($"{lost} songs queued since are lost");
            if (songs[..4].Count(t => !here.Contains(t.Id)) is > 0 and var gone) wrong.Add($"{gone} saved songs aren't there, {songs[..4].Count(t => waiting.Contains(t.Id))} are downloaded a second time");
            if (wrong.Count == 0 && waiting.Count != 3) wrong.Add($"{waiting.Count} songs wait instead of 3");
            return wrong.Count == 0 ? null : string.Join("; ", wrong);
        }
        finally
        {
            full.Dispose();
            downloads.RemoveAll();
            downloads.Flush();
            pump(0.1);
        }
    }

    /// <summary>The disk refuses while the app is in the background: the listener hears of it when he comes back, once, and
    /// only if it still doesn't work.</summary>
    private static string? FullMissedNotice(AppModel model, Action<double> pump)
    {
        var downloads = model.Downloads;
        model.Streams.ForAll(new Quick());
        var songs = Songs("h", 2);
        downloads.Flush();
        pump(0.1);
        var told = 0;
        void Tell(Toast toast) => told++;
        model.ToastShown += Tell;
        var full = new Full(downloads.Store.Folder, DownloadStore.IndexFileName);
        void Away(Track song)
        {
            ShotPlatform.IsAway = true;
            model.Flush();
            downloads.Download([song]);
            for (var i = 0; i < 200 && downloads.PendingCount > 0; i++) pump(0.05);
            Loop(2.5);
        }
        void Back()
        {
            ShotPlatform.IsAway = false;
            model.CameBack();
            Loop(0.5);
        }
        try
        {
            Away(songs[0]);
            if (told > 0) return "told while nobody looks";
            Back();
            if (told != 1) return $"back in the app the listener was told {told} times";
            Away(songs[1]);
            Back();
            if (told != 1) return "told again";
            full.Dispose();
            downloads.Flush();
            pump(0.1);
            full = new Full(downloads.Store.Folder, DownloadStore.IndexFileName);
            ShotPlatform.IsAway = true;
            downloads.Remove(songs[0]);
            Loop(0.5);
            full.Dispose();
            Back();
            return told == 1 ? null : "told although there is space again";
        }
        finally
        {
            ShotPlatform.IsAway = false;
            model.ToastShown -= Tell;
            full.Dispose();
            downloads.RemoveAll();
            downloads.Flush();
            pump(0.1);
        }
    }

    /// <summary>The line itself is refused: it is written by itself later, and when the app goes to the background.</summary>
    private static string? FullLineRefused(AppModel model, Action<double> pump)
    {
        var downloads = model.Downloads;
        model.Streams.ForAll(new Quick { Takes = TimeSpan.FromSeconds(60) });
        var songs = Songs("i", 3);
        var folder = downloads.Store.Folder;
        downloads.Flush();
        pump(0.1);
        var told = 0;
        void Tell(Toast toast) => told++;
        model.ToastShown += Tell;
        var full = new Full(folder, DownloadQueueFile.FileName);
        try
        {
            downloads.TriesAgainAfter = TimeSpan.FromSeconds(1.5);
            downloads.Download(songs);
            pump(0.5);
            if (NextStart(folder).Waiting.Count > 0) return "nothing was refused";
            if (told != 1) return $"the listener was told {told} times";
            full.Dispose();
            Loop(2.5);
            if (NextStart(folder).Waiting.Count is not 3 and var by) return $"with space again {by} of 3 songs are in the line: it isn't tried again by itself";
            downloads.TriesAgainAfter = TimeSpan.FromMinutes(1);
            full = new Full(folder, DownloadQueueFile.FileName);
            downloads.Cancel(songs[2]);
            pump(0.5);
            full.Dispose();
            downloads.Flush();
            return NextStart(folder).Waiting.Count == 2 ? null : "going to the background doesn't try again";
        }
        finally
        {
            downloads.TriesAgainAfter = RefusedWrites.Again;
            model.ToastShown -= Tell;
            full.Dispose();
            downloads.RemoveAll();
            downloads.Flush();
            pump(0.1);
        }
    }

    /// <summary>Smart Downloads make room by themselves: what is on screen hears of it.</summary>
    private static string? SmartRemoval(AppModel model, Action<double> pump)
    {
        var downloads = model.Downloads;
        model.Streams.ForAll(new Quick());
        var songs = Songs("e", 3);
        downloads.Download(songs);
        for (var i = 0; i < 200 && downloads.PendingCount > 0; i++) pump(0.05);
        foreach (var song in songs) downloads.Smart.Finished(song.Id);
        pump(1);
        var shown = downloads.SavedSongs.Count;
        void Show() => shown = downloads.SavedSongs.Count;
        downloads.Changed += Show;
        downloads.Smart.Remove([songs[0].Id, songs[1].Id], "the limit");
        pump(1);
        downloads.Changed -= Show;
        var there = downloads.SavedSongs.Count;
        downloads.RemoveAll();
        downloads.Flush();
        if (there != 1) return $"{there} songs are left instead of 1";
        return shown == there ? null : $"the views still show {shown} songs";
    }

    /// <summary>Measuring and the players ask for files away from the UI thread, while songs come and go on it. Every answer
    /// counts: a file asked for again after that didn't play.</summary>
    private static string? AnyThread(AppModel model, Action<double> pump)
    {
        var downloads = model.Downloads;
        model.Streams.ForAll(new Quick());
        var songs = Songs("f", 400);
        using var over = new CancellationTokenSource();
        var asking = Enumerable.Range(0, 8).Select(_ => Task.Factory.StartNew(() =>
        {
            while (!over.IsCancellationRequested)
                foreach (var song in songs) downloads.Local(song, again: false);
        }, TaskCreationOptions.LongRunning)).ToArray();
        try
        {
            downloads.Download(songs);
            for (var i = 0; i < 1200 && downloads.PendingCount > 0; i++)
            {
                pump(0.05);
                if (i % 10 == 0 && downloads.SavedSongs.Count > 20) downloads.Remove([.. downloads.SavedSongs.Take(3).Select(s => s.Track)]);
            }
            pump(0.5);
            over.Cancel();
            try { Task.WaitAll(asking); }
            catch (AggregateException e) { return "asked from another thread: " + e.InnerException!.Message; }
            if (downloads.PendingCount > 0) return $"{downloads.PendingCount} songs still wait";
            var forgotten = downloads.SavedSongs.Count(s => downloads.Local(s.Track, again: true) is not null);
            pump(0.1);
            return forgotten == 0 ? null : $"{forgotten} files that were handed out aren't known";
        }
        finally
        {
            over.Cancel();
            downloads.RemoveAll();
            downloads.Flush();
        }
    }

    /// <summary>A song that plays as a copy is saved as itself with that copy as its audio, also when the app ends in
    /// between, and when Cancel All is taken back.</summary>
    private static string? StandIn(AppModel model, Action<double> pump)
    {
        var downloads = model.Downloads;
        var audio = new Quick { Takes = TimeSpan.FromSeconds(30) };
        model.Streams.ForAll(audio);
        var copy = Songs("copy", 1)[0];
        copy = copy with { Extra = new Dictionary<string, string>(copy.Extra) { ["substituteFor"] = "spotify:sample1", ["substituteFrom"] = "spotify" } };
        try
        {
            downloads.Download([copy]);
            pump(0.2);
            downloads.Flush();
            var next = new DownloadQueue();
            next.Enqueue(new DownloadQueueFile(downloads.Store.Folder).Load().Songs);
            if (next.Waiting is not [{ Id: "spotify:sample1", Source: { } known }] || known.Id != copy.Id) return "the copy isn't known after a restart";
            var back = downloads.CancelAll();
            audio.Takes = TimeSpan.Zero;
            back();
            for (var i = 0; i < 100 && downloads.PendingCount > 0; i++) pump(0.05);
            if (downloads.Get("spotify:sample1") is not { } song) return "it isn't saved as the song it stands in for";
            if (song.Source?.Id != copy.Id) return $"saved from {song.Source?.Id ?? "the song itself"}";
            // It is the match of a file that isn't here: the saved copy plays, or the version of it that was picked since.
            var file = new Track { Provider = ProviderId.Local, ProviderID = new string('0', 40), Title = "Testton", Artists = [new ArtistRef(null, "Testkünstler")], Extra = new Dictionary<string, string> { [OwnShare.LinkKey] = song.Id } };
            string? Plays()
            {
                var asked = model.Player.Substitute!(file, ProviderException.Unplayable("the file is gone"));
                for (var i = 0; i < 100 && !asked.IsCompleted; i++) pump(0.02);
                return asked.IsCompletedSuccessfully ? asked.Result?.Id : null;
            }
            if (Plays() is var first && first != copy.Id) return $"a file's match plays from {first}, not from its download";
            var picked = Songs("picked", 1)[0];
            model.Choices.Set(picked, song.Id);
            if (Plays() is var then && then != picked.Id) return $"a file's match plays from {then}, not the version picked for it";
            downloads.ForceOffline(true);
            return Plays() is var without && without == copy.Id ? null : $"without a connection a file's match plays from {without}, not from its download";
        }
        finally
        {
            downloads.ForceOffline(null);
            model.Choices.Set(null, "spotify:sample1");
            downloads.RemoveAll();
            downloads.Flush();
        }
    }

    /// <summary>Two songs that play as the same copy, which can't be saved: the page lists both.</summary>
    private static string? FailedCopies(AppModel model, Shell shell, Action<double> pump)
    {
        var downloads = model.Downloads;
        model.Streams.ForAll(new Refused());
        var copy = Songs("gone", 1)[0];
        List<Track> songs = [.. new[] { "sample1", "sample2" }.Select(id => copy with
        {
            Title = $"Listed {id}", Extra = new Dictionary<string, string>(copy.Extra) { ["substituteFor"] = "spotify:" + id, ["substituteFrom"] = "spotify" },
        })];
        try
        {
            downloads.Download(songs);
            for (var i = 0; i < 100 && downloads.PendingCount > 0; i++) pump(0.05);
            if (downloads.Failures.Count != 2) return $"{downloads.Failures.Count} songs failed";
            model.Tab = AppTab.Library;
            model.Open(new DownloadsPage());
            pump(1);
            var said = shell.Stack.Top.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            shell.Stack.Pop();
            pump(0.8);
            return songs.All(s => said.Contains(s.Title)) ? null : "the page doesn't list both";
        }
        catch (ArgumentException e)
        {
            return $"the page can't be drawn: {e.Message}";
        }
        finally
        {
            foreach (var song in songs) downloads.DismissFailure(song);
            downloads.RemoveAll();
            downloads.Flush();
        }
    }

    private sealed class Refused : IStreamResolver
    {
        public Task<PlayableStream> ResolveStreamAsync(Track track, bool forceRefresh, CancellationToken ct) => throw ProviderException.Unplayable("gone");
    }

    /// <summary>A small file for every song, after a moment.</summary>
    /// <summary>Download Liked Songs saves one copy of a song liked on two services. When that one can't be saved, the other
    /// one goes in line.</summary>
    private static string? LikedCopy(AppModel model, Action<double> pump)
    {
        var downloads = model.Downloads;
        var you = model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.YouTubeMusic);
        var spotify = model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.Spotify);
        T Of<T>(Task<T> task)
        {
            while (!task.IsCompleted) pump(0.05);
            return task.Result;
        }
        var there = Of(you.SearchAsync("love", SearchScope.Songs)).Tracks;
        var one = Of(spotify.SearchAsync("love", SearchScope.Songs)).Tracks.First(t => there.Any(y => y.Title == t.Title));
        var other = there.First(t => t.Title == one.Title);
        var (wasLiked, wasOther) = (spotify.IsLiked(one), you.IsLiked(other));
        void Like(bool here, bool too)
        {
            Of(Task.WhenAll(spotify.SetLikedAsync(one, here).ContinueWith(_ => 0), you.SetLikedAsync(other, too).ContinueWith(_ => 0)));
        }
        try
        {
            Like(true, true);
            model.Streams.ForAll(new Quick { Refuses = other.Id });
            downloads.DownloadLiked = true;
            for (var i = 0; i < 400 && downloads.StatusOf(other) != DownloadCenter.Status.Failed; i++)
            {
                pump(0.05);
                if (downloads.StatusOf(one) != DownloadCenter.Status.None && downloads.StatusOf(other) != DownloadCenter.Status.Failed) return "both copies are saved";
            }
            if (downloads.StatusOf(other) != DownloadCenter.Status.Failed) return $"the first copy didn't fail ({downloads.StatusOf(other)})";
            pump(0.5);
            return downloads.StatusOf(one) == DownloadCenter.Status.None ? "the copy that can't be saved keeps the other one from being saved" : null;
        }
        finally
        {
            downloads.DownloadLiked = false;
            downloads.RemoveAll();
            Like(wasLiked, wasOther);
        }
    }

    /// <summary>A liked song that can't be saved isn't asked for again at the next start, and still counts as failed. The
    /// listener's own download is.</summary>
    private static string? LikedRest(AppModel model, Action<double> pump)
    {
        var you = model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.YouTubeMusic);
        T Of<T>(Task<T> task)
        {
            while (!task.IsCompleted) pump(0.05);
            return task.Result;
        }
        var song = Of(you.SearchAsync("love", SearchScope.Songs)).Tracks[0];
        var wasLiked = you.IsLiked(song);
        var (first, audio) = (model.Downloads, new Quick { Refuses = song.Id });
        DownloadCenter? next = null;
        try
        {
            Of(you.SetLikedAsync(song, true).ContinueWith(_ => 0));
            model.Streams.ForAll(audio);
            // Another check may have refused it already.
            first.DismissFailure(song);
            first.Rests.Forget([song.Id]);
            first.DownloadLiked = true;
            for (var i = 0; i < 1200 && first.StatusOf(song) != DownloadCenter.Status.Failed; i++) pump(0.05);
            if (first.StatusOf(song) != DownloadCenter.Status.Failed) return $"the song didn't fail ({first.StatusOf(song)})";
            first.Flush();
            var asked = audio.Refused;
            if (asked == 0) return "the song was never asked for";

            // The next start, with what the first one left on disk (in a folder of its own: the first one still runs).
            var folder = Directory.CreateTempSubdirectory("songless-rests-").FullName;
            File.Copy(Path.Combine(first.Store.Folder, DownloadRestStore.FileName), Path.Combine(folder, DownloadRestStore.FileName));
            model.Settings.LikedSynced = null;
            next = new DownloadCenter(model, folder);
            next.Start();
            for (var i = 0; i < 100 && model.Settings.LikedSynced is null; i++) pump(0.05);
            pump(1);
            if (model.Settings.LikedSynced is null) return "the liked songs weren't looked at";
            if (audio.Refused != asked) return $"the song was asked for again at the next start ({audio.Refused - asked} times)";
            if (next.StatusOf(song) != DownloadCenter.Status.Failed) return $"the song doesn't count as failed any more ({next.StatusOf(song)})";
            next.Download([song]);
            for (var i = 0; i < 1200 && audio.Refused == asked; i++) pump(0.05);
            return audio.Refused == asked + 1 ? null : "the listener's own download was held back";
        }
        finally
        {
            first.DownloadLiked = false;
            next?.DismissFailure(song);
            next?.RemoveAll();
            next?.Flush();
            first.DismissFailure(song);
            first.RemoveAll();
            Of(you.SetLikedAsync(song, wasLiked).ContinueWith(_ => 0));
        }
    }

    /// <summary>A YouTube song that only comes in pieces rests, but not when its file only couldn't be read now.</summary>
    private static string? PiecesRest(AppModel model, Action<double> pump)
    {
        var downloads = model.Downloads;
        string? Try(Track song, bool file, bool rests)
        {
            model.Streams.ForAll(new InPieces { MayComeAsFile = file });
            downloads.Download([song]);
            for (var i = 0; i < 1200 && downloads.StatusOf(song) != DownloadCenter.Status.Failed; i++) pump(0.05);
            if (downloads.StatusOf(song) != DownloadCenter.Status.Failed) return $"{song.Id} didn't fail ({downloads.StatusOf(song)})";
            return downloads.Rests.RestingIds().Contains(song.Id) == rests ? null : $"{song.Id} {(rests ? "doesn't rest" : "rests")}";
        }
        List<Track> songs = [.. Songs("pieces", 2).Select(t => t with { Provider = ProviderId.YouTubeMusic })];
        try { return Try(songs[0], file: false, rests: true) ?? Try(songs[1], file: true, rests: false); }
        finally
        {
            foreach (var song in songs) downloads.DismissFailure(song);
            downloads.Rests.Forget(songs.Select(t => t.Id));
            model.Streams.ForAll(new Quick());
        }
    }

    private sealed class InPieces : IStreamResolver
    {
        public bool MayComeAsFile { get; init; }

        public Task<PlayableStream> ResolveStreamAsync(Track track, bool forceRefresh, CancellationToken ct) =>
            Task.FromResult(new PlayableStream(new Uri("https://pieces.invalid/song.m3u8")) { MimeType = "application/vnd.apple.mpegurl", MayComeAsFile = MayComeAsFile });
    }

    internal sealed class Quick : IStreamResolver
    {
        private readonly string _file = Path.Combine(Path.GetTempPath(), "songless-checks.m4a");
        public TimeSpan Takes { get; set; }
        /// <summary>The song that can't be played.</summary>
        public string? Refuses { get; init; }
        /// <summary>How often it was asked for.</summary>
        public int Refused { get; private set; }

        public Quick() => File.WriteAllBytes(_file, new byte[20_000]);

        public async Task<PlayableStream> ResolveStreamAsync(Track track, bool forceRefresh, CancellationToken ct)
        {
            if (Takes > TimeSpan.Zero) await Task.Delay(Takes, ct);
            if (track.Id == Refuses)
            {
                Refused++;
                throw ProviderException.Unplayable("Refused");
            }
            return new PlayableStream(new Uri(_file)) { Duration = track.Duration, MimeType = "audio/mp4" };
        }
    }
}
