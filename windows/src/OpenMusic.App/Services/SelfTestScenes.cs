#if DEBUG
using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Windowing;
using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>
/// The self-test's commands for what happens to a song while a transition runs (demo runs, always muted).
/// <c>probe start &lt;file.csv&gt;|stop|note &lt;words&gt;</c> is <see cref="FlowProbe"/>.
/// <c>until ready|due|silent|begun [&lt;s&gt;]|back|cross|over|playing [&lt;timeout&gt;]</c> waits for the transition: planned and
/// the next song open; its start due; the next song running up silently; both playing for so many seconds; the song on its way
/// back to its own tempo; a crossfade; there. <c>goto-mark &lt;s&gt;</c> goes to so many seconds before the planned transition,
/// <c>seek-by &lt;s&gt;</c> on or back from here.
/// <c>next-is remove|move|insert &lt;i&gt;</c> changes the song that follows (away, swapped with the one after it, the demo's
/// i-th song before it), <c>remove-current</c> takes away the one that plays, <c>play-song &lt;i&gt;</c> plays the demo's i-th
/// song and three more. <c>previous</c>, <c>stop</c>, <c>clear-queue</c>, and with on|off: <c>shuffle</c>, <c>autoplay</c>,
/// <c>fade-on-pause</c>, <c>gapless</c>, <c>keep-played</c>, <c>sleep-at-end</c>.
/// <c>kill-next</c> lets the opened next song's stream die, <c>stall-last</c> stops the song that is going out,
/// <c>outside-pause</c> pauses the players behind the engine's back, as Windows does when its device goes.
/// <c>as-next-starts pause|resume|next …</c> does so in the moment between the start of the next song and the player taking it
/// over; <c>back-fails on|off</c> gives the song no second player to go back to its own tempo on.
/// <c>flow-sung none|all</c> is what the lyrics say, <c>flow-measure fail|work</c> lets no song be measured;
/// <c>minimize</c> and <c>restore</c> the window.
/// </summary>
internal static class SelfTestScenes
{
    public static async Task<bool> Run(string command, string arg)
    {
        var services = App.Services;
        var (player, engine) = (services.Player, services.Engine);
        var words = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (command != "probe") FlowProbe.Note($"{command} {arg}");
        switch (command)
        {
            case "probe":
                if (words[0] == "start") FlowProbe.Start(Path.GetFullPath(arg[6..]));
                else if (words[0] == "note") FlowProbe.Note(arg[5..]);
                else FlowProbe.Stop();
                return true;
            case "until":
            {
                var what = words[0];
                var amount = words.Length > 1 ? double.Parse(words[1], CultureInfo.InvariantCulture) : 0;
                var limit = words.Length > 2 ? double.Parse(words[2], CultureInfo.InvariantCulture) : what is "begun" or "back" || words.Length < 2 ? 60 : amount;
                var clock = Stopwatch.StartNew();
                while (!Reached(what, amount))
                {
                    if (clock.Elapsed.TotalSeconds > limit)
                    {
                        FlowProbe.Note($"NOT {what}");
                        throw new TimeoutException($"not {what} within {limit} s");
                    }
                    await Task.Delay(10);
                }
                FlowProbe.Note($"reached {what}");
                return true;
            }
            case "goto-mark":
                player.Seek((engine.ProbePlanned ?? throw new InvalidOperationException("no transition planned")) - double.Parse(arg, CultureInfo.InvariantCulture));
                return true;
            case "seek-by": player.Seek(player.CurrentTime + double.Parse(arg, CultureInfo.InvariantCulture)); return true;
            case "next-is":
                if (words[0] == "remove") player.Remove(player.UpNext[0].Uid);
                else if (words[0] == "move") player.MoveUpNext([0], 2);
                else player.PlayNext([services.Mock!.Catalog.AllTracks[int.Parse(words[1], CultureInfo.InvariantCulture)]]);
                Log.Info($"selftest: next is {player.UpNext.FirstOrDefault()?.Track.Title}");
                return true;
            case "remove-current": player.Remove(player.CurrentEntry!.Uid); return true;
            case "previous": player.Previous(); return true;
            case "autoplay": player.Autoplay = arg != "off"; return true;
            case "fade-on-pause":
                services.Settings.Values.FadeOnPause = arg != "off";
                services.Settings.Save();
                return true;
            case "shuffle": player.Shuffle = arg != "off"; return true;
            case "play-song":
                // The demo's i-th song and those after it, none of them played or measured before.
                player.Play([.. services.Mock!.Catalog.AllTracks.DistinctBy(t => t.Id).Skip(int.Parse(arg, CultureInfo.InvariantCulture)).Take(4)]);
                return true;
            case "stop": player.Stop(); return true;
            case "clear-queue": player.ClearQueue(); return true;
            case "sleep-at-end": if (arg == "off") player.CancelSleepTimer(); else player.SetSleepTimerEndOfTrack(); return true;
            case "gapless": services.Settings.Values.GaplessAlbums = arg != "off"; services.Settings.Save(); return true;
            case "keep-played": services.Played.Limit = arg == "off" ? 0 : 1000 * OpenMusic.Core.Library.PlayedSongs.Megabyte; return true;
            case "kill-next": engine.TestLoseNext(); return true;
            case "stall-last": engine.Players[1 - engine.ProbeState.Active].Pause(); return true;
            case "as-next-starts":
            {
                var heard = engine.OnEvent;
                engine.OnEvent = e =>
                {
                    heard?.Invoke(e);
                    if (e is not PlaybackEvent.Finished) return;
                    engine.OnEvent = heard;
                    FlowProbe.Note($"as the next song starts: {arg}");
                    foreach (var word in words)
                        if (word == "pause") player.Pause();
                        else if (word == "next") player.Next();
                        else player.Resume();
                };
                return true;
            }
            case "back-fails": engine.TestNoWayBack = arg != "off"; return true;
            case "outside-pause":
                foreach (var p in engine.Players) p.Pause();
                return true;
            case "minimize": ((OverlappedPresenter)App.MainWindow!.AppWindow.Presenter).Minimize(); return true;
            case "restore": ((OverlappedPresenter)App.MainWindow!.AppWindow.Presenter).Restore(activateWindow: false); return true;
            case "flow-sung":
                // "flow-sung none": no song's lyrics are known; "flow-sung all": every song is sung throughout, a line each 5 s.
                SungLine[] all = [.. Enumerable.Range(0, 200).Select(i => new SungLine(i * 5, i * 5 + 4))];
                engine.Sung = arg == "none" ? _ => null : _ => all;
                return true;
            case "flow-measure": FlowDecoder.TestFails = arg == "fail"; return true;
        }
        return false;

        bool Reached(string what, double amount)
        {
            var now = engine.ProbeState;
            return what switch
            {
                "ready" => engine.ProbeReady,
                "due" => now.Run >= 1,
                "silent" => now.Run == 2,
                // (a short transition is over sooner than that)
                "begun" => now.Run == 3 && now.T >= Math.Min(amount, now.Length * 0.4),
                "back" => now.Back > 0,
                "cross" => now.Fade == "cross",
                "over" => now is { Run: 0, Back: 0, Fade: "-" } && player.State == PlaybackState.Playing,
                "playing" => player.State == PlaybackState.Playing,
                _ => throw new ArgumentException(what),
            };
        }
    }
}
#endif
