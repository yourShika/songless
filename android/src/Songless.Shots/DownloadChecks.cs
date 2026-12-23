using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenMusic.Core;
using OpenMusic.Core.Library;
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
        ("downloads-smart-removal", () => SmartRemoval(model, pump)),
        ("downloads-any-thread", () => AnyThread(model, pump)),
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
        var temp = Path.Combine(folder, DownloadStore.IndexFileName + ".tmp");
        var isLinux = OperatingSystem.IsLinux();
        // There a full disk can be had; elsewhere the file just can't be written.
        if (isLinux) File.CreateSymbolicLink(temp, "/dev/full");
        else Directory.CreateDirectory(temp);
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
            if (isLinux && told[0] != L.T("There isn't enough free space on this phone.")) return "he was told: " + told[0];
        }
        finally
        {
            model.ToastShown -= Tell;
            if (isLinux) File.Delete(temp);
            else Directory.Delete(temp);
            downloads.Flush();
            (all, left) = (Listed(), Line());
            downloads.RemoveAll();
            downloads.Flush();
        }
        if (!songs.All(t => all.Contains(t.Id))) return $"with space again the list has {all.Count} songs instead of 6";
        return left.Count == 0 ? null : $"with space again {left.Count} saved songs still wait";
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

    /// <summary>A small file for every song, after a moment.</summary>
    private sealed class Quick : IStreamResolver
    {
        private readonly string _file = Path.Combine(Path.GetTempPath(), "songless-checks.m4a");
        public TimeSpan Takes { get; set; }

        public Quick() => File.WriteAllBytes(_file, new byte[20_000]);

        public async Task<PlayableStream> ResolveStreamAsync(Track track, bool forceRefresh, CancellationToken ct)
        {
            if (Takes > TimeSpan.Zero) await Task.Delay(Takes, ct);
            return new PlayableStream(new Uri(_file)) { Duration = track.Duration, MimeType = "audio/mp4" };
        }
    }
}
