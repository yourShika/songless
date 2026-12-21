using System.Diagnostics;
using OpenMusic.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace OpenMusic.App;

public partial class App : Application
{
    private MainWindow? _window;
    /// <summary>The window was activated: from here on, an unhandled failure no longer ends the launch.</summary>
    private volatile bool _shown;
    private static DispatcherQueue? _dispatcher;
    private static readonly Stopwatch Launch = Stopwatch.StartNew();
    private static readonly List<Uri> Pending = [];
    /// <summary>Songless was opened by hand while it was still starting with Windows: the window shows.</summary>
    private static bool _wanted;

    /// <summary>The app's services, created in <see cref="OnLaunched"/> on the UI thread.</summary>
    public static AppServices Services { get; private set; } = null!;

    public static MainWindow? MainWindow => (Current as App)?._window;

    /// <summary>Milliseconds since the process started, for launch timings in the log.</summary>
    public static double SinceLaunch => Launch.Elapsed.TotalMilliseconds;

    [ThreadStatic] private static bool _tracing;

    public App()
    {
        Interop.AppIdentity.Apply();
        InitializeComponent();
#if DEBUG
        // What laid out again and again before a layout cycle, written to the debugger's output.
        if (Environment.GetEnvironmentVariable("OPENMUSIC_LAYOUT_TRACE") == "1") DebugSettings.LayoutCycleTracingLevel = LayoutCycleTracingLevel.High;
#endif
        UnhandledException += (_, e) =>
        {
            // Before the window shows, a failure that escaped OnLaunched (background work Services.StartAsync began, a
            // WinRT or XAML callback) may have left the launch waiting forever: handling it would keep a process without
            // a window holding the single-instance key, so the launch ends here as one that failed in OnLaunched does.
            if (!_shown)
            {
                StartupFailed(e.Exception ?? new InvalidOperationException(e.Message), Services?.Options);
                return;
            }
            Log.Error("unhandled", e.Exception);
            // Once the window is up, Handled keeps the running app up after a stray failure (not in snapshot runs).
            e.Handled = Services?.Options.IsSnapshot != true;
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("unobserved task", e.Exception);
            e.SetObserved();
        };
        // OPENMUSIC_TRACE_EXCEPTIONS=1: every first-chance exception's type and first line go to the log (redacted like
        // every line), for failures that are caught and swallowed somewhere, such as inside WinRT callbacks.
        if (OpenMusic.Core.LaunchEnvironment.Get("OPENMUSIC_TRACE_EXCEPTIONS") == "1")
        {
            AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
            {
                if (e.Exception is OperationCanceledException || _tracing) return;
                _tracing = true; // logging can throw (and catch) too
                try
                {
                    var line = e.Exception.Message.Split('\n', 2)[0];
                    Log.Info($"first-chance {e.Exception.GetType().FullName}: {(line.Length > 300 ? line[..300] : line)}");
                }
                finally { _tracing = false; }
            };
        }
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        AppOptions? options = null;
        // Until the window is up, a failure ends the process: a Songless without a window would hold the single-instance
        // key and swallow every later start (Program.Main hands them to it).
        try
        {
            options = AppOptions.Parse(Environment.GetCommandLineArgs().Skip(1).ToList());
            Log.Info($"launch {(options.IsDemo ? "demo" : "live")} {string.Join(' ', Environment.GetCommandLineArgs().Skip(1).Where(a => !a.StartsWith(OpenMusic.Core.ProductInfo.UrlScheme + ":", StringComparison.OrdinalIgnoreCase)))}");
            _dispatcher = DispatcherQueue.GetForCurrentThread();
            Services = new AppServices(options, _dispatcher);
            // The language from Settings › Language (or --lang for snapshots), before any page is made.
            Strings.Apply(options.Language ?? Services.Settings.Values.Language);
            // Made with the services, before the language was known (win-2: "Repeat: Off" stayed English until toggled).
            Services.PlayerViewModel.SyncRepeat();
            if (!options.IsDemo) Program.RegisterUrlScheme();
            if (!options.IsDemo) SonglessFiles.RegisterFileType();
            if (!options.IsDemo) AutostartRegistry.Repair();
            await Services.StartAsync();
            Log.Info($"timing: services ready at {SinceLaunch:F0} ms");
#if DEBUG
            // OPENMUSIC_TEST_LAUNCH_FAILURE=1: fail here, to check that a failed launch ends the process.
            if (OpenMusic.Core.LaunchEnvironment.Get("OPENMUSIC_TEST_LAUNCH_FAILURE") == "1") throw new InvalidOperationException("test launch failure (OPENMUSIC_TEST_LAUNCH_FAILURE)");
#endif
            _window = new MainWindow();
            bool hidden;
            lock (Pending) hidden = options.Autostart && !_wanted;
            if (hidden) _window.StartHidden();
            else _window.StartShown();
            _shown = true;
        }
        catch (Exception e)
        {
            StartupFailed(e, options);
            return;
        }
        Log.Info($"timing: window shown at {SinceLaunch:F0} ms");
        List<Uri> early;
        lock (Pending)
        {
            early = [.. Pending];
            Pending.Clear();
        }
        SpotifyHistory.Start(Services, _window);
        ScreenKeeper.Start(Services);
        foreach (var link in early) _window.Shell.HandleLinkOnceOpened(link);
        if (options.Autostart && early.Count == 0 && Services.Settings.Values.AutostartPlay) _ = MainWindow.ResumeAfterAutostartAsync();
        if (OpenMusic.Core.Support.JumpCommand.Find(Environment.GetCommandLineArgs()) is { } jump) _window.Shell.HandleJump(jump);
        if (options.IsSnapshot) await new Snapshotter(_window, options.SnapshotDirectory!).RunAsync();
#if DEBUG
        if (options.SelfTestFile is { } file) _ = SelfTest.RunAsync(file);
#endif
    }

    /// <summary>
    /// The launch failed before the window showed (in OnLaunched, or unhandled elsewhere before it): logs it, tells the listener where the log is (a plain message box, as
    /// XAML may be what failed; not in snapshot and self-test runs, which nobody watches) and ends the process with exit
    /// code 1, which also lets go of the single-instance key so the next start is a fresh one.
    /// </summary>
    private static void StartupFailed(Exception e, AppOptions? options)
    {
        try { Log.Error("launch failed", e); } catch (Exception) { }
        if (options is not { IsSnapshot: true } && options?.SelfTestFile is null)
        {
            try
            {
                var name = OpenMusic.Core.ProductInfo.Name;
                var text = Strings.F("{0} couldn't start.", name) + "\n\n" + Strings.F("What went wrong is in its log: {0}", Log.Path);
                Interop.Native.MessageBox(IntPtr.Zero, text, name, Interop.Native.MB_OK | Interop.Native.MB_ICONERROR | Interop.Native.MB_SETFOREGROUND);
            }
            catch (Exception) { }
        }
        Environment.Exit(1);
    }

    /// <summary>A second launch or a <c>songless://</c> link went to this instance: bring the window up and handle the link.
    /// Arrives on a worker thread.</summary>
    public static void OnRedirected(AppActivationArguments activation)
    {
        Uri? link = null;
        // A taskbar jump list entry (--jump next): handled by the running app, mostly without coming to the front.
        if (activation.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs { Arguments: var jumpArgs }
            && OpenMusic.Core.Support.JumpCommand.FindIn(jumpArgs) is { } jump)
        {
            _dispatcher?.TryEnqueue(() => MainWindow?.Shell.HandleJump(jump));
            return;
        }
        if (activation.Kind == ExtendedActivationKind.Protocol && activation.Data is Windows.ApplicationModel.Activation.IProtocolActivatedEventArgs protocol)
            link = protocol.Uri;
        else if (activation.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch)
            link = OpenMusic.Core.Support.SonglessCommand.FindLink(launch.Arguments) ?? OpenMusic.Core.Support.SonglessCommand.FindFile(launch.Arguments);
        // songless://next and the like work the player without bringing the window up.
        var background = link is not null && OpenMusic.Core.Support.SonglessCommand.Parse(link) is { StaysInBackground: true };
        var atSignIn = activation.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs { Arguments: var started }
            && OpenMusic.Core.Support.Autostart.IsAutostart(started);
        lock (Pending)
        {
            if (_dispatcher is null || MainWindow is null)
            {
                // Still starting: OnLaunched hands these over once the window is up.
                if (link is not null) Pending.Add(link);
                _wanted |= !background && !atSignIn;
                return;
            }
        }
        if (atSignIn) return; // it runs already: nothing to show
        _dispatcher.TryEnqueue(() =>
        {
            if (!background) MainWindow?.BringToFront();
            if (link is not null) MainWindow?.Shell.HandleLinkOnceOpened(link);
        });
    }
}
