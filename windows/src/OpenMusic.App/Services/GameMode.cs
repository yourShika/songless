using OpenMusic.App.Interop;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml;

namespace OpenMusic.App.Services;

/// <summary>
/// Settings › General › Game Mode (off by default): while a full-screen game runs, downloads and the measuring of
/// playlist rows wait and Songless' own animations rest, until the game ends. The music itself is left alone, and so is
/// what the next song needs. Windows is asked every three seconds, only while the option is on and there is something to
/// hold back; the game isn't touched.
/// </summary>
internal static class GameMode
{
    private static readonly GameWatch Watch = new();
    private static readonly DispatcherTimer Timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private static readonly HashSet<Action> After = [];
    private static bool? _forced;
    private static bool _elsewhere;

    /// <summary>The Canvas rests too, unless it was asked to go on beside a game on another screen.</summary>
    public static bool StopsCanvas => Active && !(_elsewhere && App.Services.Settings.Values.GameModeCanvas);

    public static bool Active { get; private set; }
    public static string Program => Watch.Program;
    public static event Action? Changed;

    public static void Start(PlayerController player, AppSettings settings)
    {
        var queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        Timer.Tick += (_, _) => Look();
        player.AddChangeHandler(change =>
        {
            if (change is PlayerChange.State) Update();
        });
        var goesOn = settings.Values.GameModeCanvas;
        settings.Changed += () => queue.TryEnqueue(() =>
        {
            Update();
            if (goesOn == settings.Values.GameModeCanvas) return;
            goesOn = settings.Values.GameModeCanvas;
            if (Active) Changed?.Invoke();
        });
        DownloadCenter.Shared.Changed += () => queue.TryEnqueue(Update);
        Update();
    }

    /// <summary>Background work asks before it goes on: true means not now, and <paramref name="goOn"/> is called when
    /// the game is over.</summary>
    public static bool HoldsBack(Action goOn)
    {
        // Nothing was there to hold back until now, so nobody looked.
        if (!Active && !Timer.IsEnabled && App.Services.Settings.Values.GameMode) Look();
        if (!Active) return false;
        After.Add(goOn);
        Update();
        return true;
    }

    /// <summary>What waited is no longer wanted.</summary>
    public static void Forget(Action goOn)
    {
        if (After.Remove(goOn)) Update();
    }

    /// <summary>Looks while there is something to hold back: music (its pictures move), downloads or other waiting work.</summary>
    private static void Update()
    {
        var wanted = App.Services.Settings.Values.GameMode && (App.Services.Player.IsPlaying || DownloadCenter.Shared.Pending.Count > 0 || After.Count > 0);
        if (wanted == Timer.IsEnabled) return;
        if (wanted)
        {
            Timer.Start();
            Look();
        }
        else
        {
            Timer.Stop();
            Watch.Stop();
            Set(false);
        }
    }

    private static void Look()
    {
        Watch.Step(Desktop.NotificationState(), Desktop.Front(), hwnd => Desktop.IsShown(hwnd) && Desktop.Describe(hwnd).FillsScreen);
        var elsewhere = _forcedElsewhere ?? (Watch.Active && WindowSight.Handle is var own && own != IntPtr.Zero
            && GameWatch.IsElsewhere(Desktop.MonitorOf(Watch.Window).Name, Desktop.MonitorOf(own).Name));
        var moved = elsewhere != _elsewhere;
        _elsewhere = elsewhere;
        var before = Active;
        Set(Watch.Active);
        // Songless was moved to the game's screen, or away from it.
        if (moved && before && Active) Changed?.Invoke();
    }

    private static bool? _forcedElsewhere;

    private static void Set(bool active)
    {
        active = _forced ?? active;
        if (active == Active) return;
        Active = active;
        Log.Info($"game mode: {(active ? "on" : "off")}");
        Changed?.Invoke();
        if (active) return;
        var waiting = After.ToList();
        After.Clear();
        foreach (var goOn in waiting) goOn();
        Update(); // what waited has gone on, perhaps the last thing to look for
    }

#if DEBUG
    /// <summary>Debug self-test: as if a game ran (or didn't); null: as it is.</summary>
    internal static void Force(bool? active, bool? elsewhere = null)
    {
        (_forced, _forcedElsewhere) = (active, elsewhere);
        Look();
    }

    /// <summary>Debug self-test: a game starts, and nobody has looked yet.</summary>
    internal static void ForceUnseen() => _forced = true;

    internal static string DebugState => $"{(Active ? "on" : "off")}, looking {(Timer.IsEnabled ? "yes" : "no")}, {After.Count} waiting";
#endif
}
