using System.Globalization;
using OpenMusic.Core.Mock;

namespace OpenMusic.App.Services;

/// <summary>
/// Command-line switches. Without <c>--demo</c> (or <c>--snapshot</c>) the app runs on the real services.
/// <code>
///   --demo                   the mock catalog (no network or sign-in), for screenshots
///   --demo-sync              with --demo: made-up devices in the Devices flyout and on the Devices page
///   --snapshot &lt;dir&gt;        open each main screen at 1440x900 in light and dark, save PNGs, exit
///   --dataset demo|sample    mock catalog (default demo: real chart albums, made-up listener)
///   --demo-art &lt;dir&gt;        downloaded demo covers (scripts/demo-art.sh); default OPENMUSIC_DEMO_ART or %LOCALAPPDATA%\OpenMusic\demo-art
///   --screen &lt;name&gt;         open on home|new|radio|album|artist|playlist|search|songs|albums|artists|liked|recent|nowplaying|devices|settings
///   --pane lyrics|queue      open the right pane
///   --mini                   open the mini player too
///   --play                   start the demo song (paused at 1:12 otherwise)
///   --position &lt;seconds&gt;     where the demo song starts (default 72)
///   --theme light|dark       app theme (default: system)
///   --size WxH               window client size in pixels
///   --mock-audio-url &lt;url&gt;  play this URL for every mock song instead of the generated tone
///   --no-restore             don't restore or save the queue
///   --data-dir &lt;dir&gt;        with --demo or --snapshot: keep every file there, and leave the registry and media flyout alone
///   --onboarding             show the first-run setup even when it was finished before
///   --device-name &lt;name&gt;   the name this PC shows on the Songless Hub, for this run ("Riley's PC" in a demo run)
///   --self-test &lt;file&gt;      Debug builds only: run the steps in this file (UI automation helpers), log to the app log
///   --autostart              started with Windows: the window stays in the notification area until it's asked for
///   --update-check           look for updates on GitHub in a demo run too (they're off there otherwise)
///   --update-feed &lt;file&gt;    Debug builds only: read the releases from this JSON file instead of GitHub (implies --update-check)
/// </code>
/// </summary>
public sealed class AppOptions
{
    public string? SnapshotDirectory { get; private set; }
    public MockDataset Dataset { get; private set; } = MockDataset.Demo;
    public string? DemoArtDirectory { get; private set; }
    public string? Screen { get; private set; }

    /// <summary><c>--overtone</c>: talk to Overtone in a demo run too (tests); <c>--overtone-port N</c> for this run.</summary>
    public bool Overtone { get; private set; }
    /// <summary><c>--discord-log</c>: the Discord status only goes to the log (tests).</summary>
    public bool DiscordLog { get; private set; }
    public int? OvertonePort { get; private set; }
    /// <summary>Devices (the Songless Hub) in a demo run; off there otherwise.</summary>
    public bool Hub { get; private set; }
    /// <summary>Demo runs: the real SoundCloud (signed out, nothing saved) instead of the mock one, to try it with the
    /// sample catalog around it.</summary>
    public bool LiveSoundCloud { get; set; }
    /// <summary>Demo: Spotify songs can't play (as without Spotify Connect), so their YouTube Music stand-ins do.</summary>
    public bool NoSpotifyConnect { get; set; }
    /// <summary>Demo: the real Spotify service, signed out and saving nothing (for its sign-in card).</summary>
    public bool LiveSpotify { get; set; }
    /// <summary>Demo: Canvas clips from the real YouTube (the demo's songs are real songs).</summary>
    public bool LiveCanvas { get; set; }

    /// <summary><c>--lang en|de|pl</c>: the language for this run (snapshots of each language).</summary>
    public string? Language { get; private set; }
    public string? Pane { get; private set; }
    public bool Mini { get; private set; }
    public bool Play { get; private set; }
    public double? Position { get; private set; }
    public string? Theme { get; private set; }
    public (int Width, int Height)? Size { get; private set; }
    public Uri? MockAudioUrl { get; private set; }
    public bool NoRestore { get; private set; }
    public bool Demo { get; private set; }
    /// <summary>Show the first run even when it was done (it changes nothing it hasn't changed before).</summary>
    public bool Onboarding { get; private set; }
    /// <summary><c>--demo-sync</c> with <c>--demo</c>: made-up devices in the Devices flyout and on the Devices page, for
    /// screenshots of the Songless Hub's devices without a second device. (The name is older than the hub.)</summary>
    public bool DemoSync { get; private set; }
    public string? DeviceName { get; private set; }
    public string? SelfTestFile { get; private set; }
    /// <summary>Demo and self-test runs play without sound (they run beside the listener's own music);
    /// OPENMUSIC_TEST_SOUND=1 lets them be heard.</summary>
    public static bool Silent { get; private set; }
    /// <summary><c>--update-check</c>: the update check runs in a demo run too.</summary>
    public bool UpdateCheck { get; private set; }
    /// <summary>Debug builds: <c>--update-feed &lt;file&gt;</c>, a GitHub releases answer to read instead of GitHub's.</summary>
    public string? UpdateFeed { get; private set; }
    /// <summary><c>--autostart</c>: started with Windows (Settings › General), so the window stays in the tray.</summary>
    public bool Autostart { get; private set; }
    /// <summary>A <c>openmusic://</c> link the app was started with (sign-in callbacks).</summary>
    public Uri? Link { get; private set; }

    /// <summary>The mock catalog: <c>--demo</c>, and always for snapshots.</summary>
    public bool IsDemo => Demo || IsSnapshot;

    public bool IsSnapshot => SnapshotDirectory is not null;

    public static AppOptions Parse(IReadOnlyList<string> args)
    {
        var o = new AppOptions();
        for (var i = 0; i < args.Count; i++)
        {
            string Next() => i + 1 < args.Count ? args[++i] : "";
            switch (args[i])
            {
                case "--snapshot": o.SnapshotDirectory = Path.GetFullPath(Next()); break;
                case "--dataset": o.Dataset = Next() == "sample" ? MockDataset.Sample : MockDataset.Demo; break;
                case "--demo-art": o.DemoArtDirectory = Path.GetFullPath(Next()); break;
                case "--screen": o.Screen = Next(); break;
                case "--lang": o.Language = Next(); break;
                case "--overtone": o.Overtone = true; break;
                case "--discord-log": o.DiscordLog = true; break;
                case "--hub": o.Hub = true; break;
                case "--live-soundcloud": o.LiveSoundCloud = true; break;
                case "--no-spotify-connect": o.NoSpotifyConnect = true; break;
                case "--live-spotify": o.LiveSpotify = true; break;
                case "--live-canvas": o.LiveCanvas = true; break;
                case "--overtone-port": o.OvertonePort = int.TryParse(Next(), out var op) ? op : null; break;
                case "--pane": o.Pane = Next(); break;
                case "--mini": o.Mini = true; break;
                case "--play": o.Play = true; break;
                case "--position": o.Position = double.TryParse(Next(), NumberStyles.Float, CultureInfo.InvariantCulture, out var pos) ? pos : null; break;
                case "--theme": o.Theme = Next(); break;
                case "--size":
                    var parts = Next().Split('x');
                    if (parts.Length == 2 && int.TryParse(parts[0], CultureInfo.InvariantCulture, out var w) && int.TryParse(parts[1], CultureInfo.InvariantCulture, out var h))
                        o.Size = (w, h);
                    break;
                case "--mock-audio-url": o.MockAudioUrl = Uri.TryCreate(Next(), UriKind.Absolute, out var u) ? u : null; break;
                case "--no-restore": o.NoRestore = true; break;
                case "--data-dir": Next(); break; // read by AppPaths before anything starts
                case "--demo": o.Demo = true; break;
                case "--demo-sync": o.DemoSync = true; break;
                case "--device-name": o.DeviceName = Next(); break;
                case "--onboarding": o.Onboarding = true; break;
                case "--update-check": o.UpdateCheck = true; break;
                case OpenMusic.Core.Support.Autostart.Flag: o.Autostart = true; break;
#if DEBUG
                case "--self-test": o.SelfTestFile = Path.GetFullPath(Next()); break;
                case "--update-feed": o.UpdateFeed = Path.GetFullPath(Next()); o.UpdateCheck = true; break;
#endif
                default:
                    if (args[i].StartsWith(OpenMusic.Core.ProductInfo.UrlScheme + ":", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(args[i], UriKind.Absolute, out var link)) o.Link = link;
                    // A .songless file opened in Explorer.
                    else if (OpenMusic.Core.Support.SonglessCommand.FindFile($"\"{args[i]}\"") is { } opened) o.Link = opened;
                    break;
            }
        }
        o.DemoArtDirectory ??= OpenMusic.Core.LaunchEnvironment.Get("OPENMUSIC_DEMO_ART") is { Length: > 0 } env ? env : DefaultDemoArt();
        if (o.IsSnapshot) o.NoRestore = true;
        Silent = (o.Demo || o.SelfTestFile is not null) && Environment.GetEnvironmentVariable("OPENMUSIC_TEST_SOUND") != "1";
        return o;
    }

    private static string? DefaultDemoArt()
    {
        foreach (var dir in new[]
        {
            Path.Combine(AppContext.BaseDirectory, "demo-art"),
            Path.Combine(AppPaths.Root, "demo-art"),
        })
        {
            if (Directory.Exists(dir)) return dir;
        }
        return null;
    }
}
