#if DEBUG
using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Dispatching;
using OpenMusic.App.Pages;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>The self-test's commands for Your Files, without a file picker and with sounds the test made itself:
/// <c>own add &lt;path|path&gt;</c> as the page's buttons do, <c>own view Songs|Albums|Artists|Folders</c>,
/// <c>own play|menu|match|open &lt;n&gt;</c> for the n-th song of the page, <c>own pick &lt;n&gt;</c> and <c>own ask</c> in Change Match…,
/// <c>own check|stop|state|find|hide|watch|scroll</c>, <c>own remove &lt;n&gt;</c> for a folder, <c>own share &lt;file&gt;</c> (the first playlist with a file), <c>own move &lt;from|to&gt;</c> and <c>own erase &lt;path&gt;</c> for a test file
/// while it plays.</summary>
internal static class SelfTestOwn
{
    public static async Task<bool> Run(string command, string arg)
    {
        if (command != "own") return false;
        var own = App.Services.Own;
        var shell = ShellPage.Current;
        var player = App.Services.Player;
        var page = shell.ContentFrameElement.Content as OwnFilesPage;
        var (what, rest) = arg.Split(' ', 2) is { Length: 2 } two ? (two[0], two[1]) : (arg, "");
        var n = int.TryParse(rest, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : 0;
        var watch = Stopwatch.StartNew();
        switch (what)
        {
            case "add":
                if (page is not null) await page.AddAsync(rest.Split('|'));
                else await own.AddAsync(rest.Split('|'));
                break;
            case "add-later":
                _ = page?.AddAsync(rest.Split('|'));
                await Task.Delay(300);
                break;
            case "fill": _ = own.AddAsync([rest]); break;
            case "scroll": page?.ScrollFolders(n); break;
            case "view": page?.ShowView(rest); await Task.Delay(500); break;
            case "find": page?.FindWords(rest); await Task.Delay(700); break;
            case "check": await own.CheckAsync(); break;
            case "stop": own.Stop(); break;
            case "remove": own.RemoveRoot(own.Library.Roots[n].Id); break;
            case "play": player.Play(Newest(), n, context: OwnFiles.ContextOfAll); await Task.Delay(2500); break;
            case "open": Open(n); await Task.Delay(600); break;
            case "menu": page?.ShowRowMenu(Newest()[n]); await Task.Delay(500); break;
            case "match": _ = OwnMatchDialog.ShowAsync(Newest()[n]); await Task.Delay(600); break;
            case "ask": await OwnMatchDialog.Current!.AskAsync(rest); break;
            case "pick": Log.Info($"selftest: own {OwnMatchDialog.Current!.Pick(n)}"); break;
            case "hide": own.Remove([Newest()[n]]); break;
            case "hidden": own.Library.Show([.. own.Library.Hidden.Select(s => s.Id)]); break;
            case "share":
                if (App.Services.Mixes.All.FirstOrDefault(m => m.Tracks.Any(t => t.IsOwn)) is { } mix) await PlaylistTransfer.SaveSonglessAsync(rest, mix.Title, mix.Tracks, mix);
                break;
            case "fetch": _ = own.FetchAsync(); await Task.Delay(500); break;
            case "move": Moving(() => File.Move(rest.Split('|')[0], rest.Split('|')[1])); break;
            case "erase": Moving(() => File.Delete(rest)); break;
            case "search":
                foreach (var words in rest.Split('|'))
                {
                    watch.Restart();
                    var hits = own.Library.Search(words).Count;
                    Log.Info($"selftest: own search of {own.Library.Shown.Count()} songs: {hits} hits in {watch.Elapsed.TotalMilliseconds:F1} ms");
                }
                break;
            case "watch": Watch(rest != "off"); break;
            case "state": break;
            default: throw new ArgumentException(what);
        }
        var library = own.Library;
        Log.Info($"selftest: own {what} after {watch.ElapsedMilliseconds} ms: {library.Shown.Count()} songs, {library.Roots.Count} roots, {library.Refused.Count} refused ({string.Join(", ", library.Refused.GroupBy(r => r.Why).Select(g => $"{g.Key} {g.Count()}"))}), {library.Hidden.Count()} hidden, {library.Shown.Count(s => !own.IsHere(s))} away, {library.Shown.Count(s => s.Cover is not null)} with a cover, {library.Shown.Count(s => s.Link?.Song is not null)} matched; "
            + $"player {player.State} {(player.Current is { } now ? now.IsOwn ? "an own song" : now.Provider.RawValue() : "nothing")} at {player.CurrentTime:F1} of {player.Duration:F1}{(player.Current is { IsOwn: true } t && own.Library.Song(t.Id) is { } s ? $" ({s.Format}, {s.State}, {s.Loudness?.ToString("F1", CultureInfo.InvariantCulture) ?? "-"} LUFS)" : "")}");
        return true;

        List<Track> Newest() => [.. OwnShelves.Sorted([.. own.Library.Shown], OwnSort.Added, OwnFiles.Culture).Select(s => s.Track)];

        void Open(int at)
        {
            var shown = own.Library.Shown.ToList();
            var context = rest.StartsWith("artist", StringComparison.Ordinal) ? OwnFiles.ContextOf(OwnShelves.Artists(shown, OwnFiles.Culture)[0]) : OwnFiles.ContextOf(OwnShelves.Albums(shown, OwnFiles.Culture)[at]);
            shell.Navigate("ownlist", context.Id);
        }

        static void Moving(Action run)
        {
            try
            {
                run();
                Log.Info("selftest: own the file could be changed");
            }
            catch (IOException e)
            {
                Log.Info($"selftest: own the file is held ({e.GetType().Name})");
            }
        }
    }

    private static DispatcherQueueTimer? _beat;
    private static long _last;
    private static readonly List<long> Gaps = [];

    /// <summary>How long the UI thread was busy at a stretch, between "own watch" and "own watch off".</summary>
    private static void Watch(bool on)
    {
        if (!on)
        {
            _beat?.Stop();
            var sorted = Gaps.Order().ToList();
            if (sorted.Count > 0) Log.Info($"selftest: own UI thread: {sorted.Count} beats, median {sorted[sorted.Count / 2]} ms, 99% under {sorted[sorted.Count * 99 / 100]} ms, longest {string.Join(", ", sorted.TakeLast(5))} ms, over 100 ms: {sorted.Count(g => g > 100)}");
            return;
        }
        Gaps.Clear();
        _last = Environment.TickCount64;
        _beat = App.Services.Dispatcher.CreateTimer();
        _beat.Interval = TimeSpan.FromMilliseconds(15);
        _beat.Tick += (_, _) =>
        {
            var now = Environment.TickCount64;
            Gaps.Add(now - _last);
            _last = now;
        };
        _beat.Start();
    }
}
#endif
