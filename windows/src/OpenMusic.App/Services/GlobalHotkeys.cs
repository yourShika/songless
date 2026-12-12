using System.Runtime.InteropServices;
using OpenMusic.App.Interop;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>
/// System-wide hotkeys (RegisterHotKey on the main window): Play/Pause, Next, Previous, Like and volume (and, once the
/// listener gives them keys, what's playing, 10 seconds back and forward, shuffle and the mini player), working while
/// another app is in front. Off by default (Settings › General). Windows releases them when the window goes, so nothing
/// outlives the process; isolated, demo and snapshot runs never register any. The media keys work without them
/// (<see cref="SystemMediaControls"/>).
/// </summary>
internal sealed class GlobalHotkeys
{
    private const uint WM_HOTKEY = 0x0312;
    private const uint MOD_NOREPEAT = 0x4000;
    private const int FirstId = 0x5300;

    private readonly IntPtr _hwnd;
    private readonly AppSettings _settings;
    private readonly bool _allowed;
    private readonly Dictionary<int, HotkeyAction> _registered = [];
    private string _applied = "";

    /// <summary>Actions whose keys another app holds (RegisterHotKey refused them), for Settings to say so.</summary>
    public IReadOnlyDictionary<HotkeyAction, string> Failures => _failures;
    private readonly Dictionary<HotkeyAction, string> _failures = [];

    public event Action? Changed;

    public static GlobalHotkeys? Current { get; private set; }

    /// <summary>Whether this run may register hotkeys at all (not isolated, demo or snapshot runs).</summary>
    public bool Allowed => _allowed;

    public GlobalHotkeys(IntPtr hwnd, WindowHook hook, AppSettings settings, bool allowed)
    {
        _hwnd = hwnd;
        _settings = settings;
        _allowed = allowed;
        Current = this;
        hook.Message += (msg, wParam, _) =>
        {
            if (msg != WM_HOTKEY || !_registered.TryGetValue((int)(long)wParam, out var action)) return false;
            Run(action);
            return true;
        };
        settings.Changed += Apply;
        Apply();
    }

    /// <summary>Registers what Settings asks for, when it changed since the last time.</summary>
    public void Apply()
    {
        var values = _settings.Values;
        var map = values.GlobalHotkeys && _allowed ? HotkeyGesture.Resolve(values.Hotkeys) : new Dictionary<HotkeyAction, HotkeyGesture>();
        var shape = string.Join(';', map.Select(p => $"{p.Key}={p.Value}"));
        if (shape == _applied) return;
        _applied = shape;
        UnregisterAll();
        _failures.Clear();
        foreach (var (action, gesture) in map)
        {
            var id = FirstId + (int)action;
            if (RegisterHotKey(_hwnd, id, (uint)gesture.Modifiers | MOD_NOREPEAT, gesture.Key)) _registered[id] = action;
            else
            {
                var error = Marshal.GetLastPInvokeError();
                _failures[action] = gesture.ToString();
                Log.Info($"hotkeys: {gesture} for {action} is taken (error {error})");
            }
        }
        if (map.Count > 0) Log.Info($"hotkeys: registered {_registered.Count} of {map.Count}");
        Changed?.Invoke();
    }

    /// <summary>Lets go of the keys while Settings records new ones (ours would swallow them).</summary>
    public void Suspend()
    {
        UnregisterAll();
        _applied = "suspended";
    }

    public void Resume() => Apply();

    public void UnregisterAll()
    {
        foreach (var id in _registered.Keys) UnregisterHotKey(_hwnd, id);
        _registered.Clear();
    }

    internal static void Run(HotkeyAction action)
    {
        switch (action)
        {
            case HotkeyAction.PlayPause: Transport.TogglePlayPause(); break;
            case HotkeyAction.Next: Transport.Next(); break;
            case HotkeyAction.Previous: Transport.Previous(); break;
            case HotkeyAction.Like: _ = App.Services.PlayerViewModel.ToggleLike(); break;
            case HotkeyAction.VolumeUp: Transport.VolumeBy(0.05); break;
            case HotkeyAction.VolumeDown: Transport.VolumeBy(-0.05); break;
            case HotkeyAction.WhatsPlaying: SongOverlayHost.Current?.Show(); break;
            case HotkeyAction.Back10: Transport.SeekBy(-10); break;
            case HotkeyAction.Forward10: Transport.SeekBy(10); break;
            case HotkeyAction.Shuffle: App.Services.Player.Shuffle = !App.Services.Player.Shuffle; break;
            case HotkeyAction.MiniPlayer: App.MainWindow?.ToggleMiniPlayer(); break;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
