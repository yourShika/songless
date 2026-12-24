#if DEBUG
using System.Globalization;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>
/// The self-test's commands for playback itself (demo runs, always muted). <c>crossfade &lt;s&gt;</c>,
/// <c>skip-silence on|off</c>, <c>sound-check on|off</c> and <c>repeat off|one|all</c> set what Settings and the bar do;
/// <c>loudness &lt;dB&gt;|off</c> is the loudness the demo's next streams report; <c>streams fail|work</c> lets every stream
/// that isn't downloaded fail as without a network, <c>streams refuse &lt;why&gt;</c> as refused by the service;
/// <c>levels</c> logs both players; <c>watch-gap &lt;s&gt;</c> logs how long nothing moved between two songs;
/// <c>break-download &lt;i&gt; [file]</c> writes rubbish (or that file) into the i-th download's file; <c>play-downloads</c> plays the downloads,
/// oldest first.
/// </summary>
internal static class SelfTestPlayback
{
    public static Task<bool> Run(string command, string arg)
    {
        var services = App.Services;
        var engine = services.Engine;
        var values = services.Settings.Values;
        switch (command)
        {
            case "crossfade": values.CrossfadeSeconds = double.Parse(arg, CultureInfo.InvariantCulture); services.Settings.Save(); break;
            case "skip-silence": values.SkipSilence = arg != "off"; services.Settings.Save(); break;
            case "sound-check": services.Player.NormalizationEnabled = arg != "off"; break;
            case "repeat": services.Player.RepeatMode = arg switch { "one" => RepeatMode.One, "all" => RepeatMode.All, _ => RepeatMode.Off }; break;
            case "loudness": MockAudioResolver.LoudnessDb = arg == "off" ? null : double.Parse(arg, CultureInfo.InvariantCulture); break;
            case "streams":
                MockAudioResolver.Fails = arg == "fail";
                MockAudioResolver.Refusal = arg.StartsWith("refuse ", StringComparison.Ordinal) ? arg[7..] : null;
                break;
            case "levels": Log.Info($"selftest: levels {engine.Levels}"); break;
            case "watch-gap": _ = WatchGap(double.Parse(arg, CultureInfo.InvariantCulture)); break;
            case "play-downloads": services.Player.Play(Downloads().ConvertAll(s => s.Track), startAt: 0); break;
            case "break-download":
            {
                var store = DownloadCenter.Shared.Store;
                var words = arg.Split(' ', 2);
                File.WriteAllBytes(store.PathOf(Downloads()[int.Parse(words[0], CultureInfo.InvariantCulture)]), words.Length > 1 ? File.ReadAllBytes(words[1]) : [.. Enumerable.Range(0, 50_000).Select(i => (byte)(i * 31))]);
                break;
            }
            default: return Task.FromResult(false);
        }
        return Task.FromResult(true);
    }

    private static List<DownloadedSong> Downloads() => [.. DownloadCenter.Shared.Store.All.Reverse()];

    private static async Task WatchGap(double seconds)
    {
        var engine = App.Services.Engine;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var player = engine.ActivePlayer;
        var position = player.PlaybackSession.Position;
        var song = App.Services.Player.Current?.Title;
        var moved = clock.Elapsed;
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            await Task.Delay(2);
            var now = engine.ActivePlayer.PlaybackSession.Position;
            if (ReferenceEquals(player, engine.ActivePlayer) && now == position) continue;
            if (!ReferenceEquals(player, engine.ActivePlayer) && now.TotalSeconds < 0.005) continue;
            var still = (clock.Elapsed - moved).TotalMilliseconds;
            if (App.Services.Player.Current?.Title != song || still > 250)
                Log.Info(FormattableString.Invariant($"selftest: gap {still:F0} ms between {song} and {App.Services.Player.Current?.Title}"));
            (player, position, moved, song) = (engine.ActivePlayer, now, clock.Elapsed, App.Services.Player.Current?.Title);
        }
        Log.Info("selftest: gap watch over");
    }
}
#endif
