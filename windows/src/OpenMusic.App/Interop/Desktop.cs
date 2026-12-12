using System.Runtime.InteropServices;
using System.Text;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Interop;

/// <summary>What is on the screen besides Songless: the window in front, the windows lying over ours, the screens. All of
/// it is asked of Windows; no other program is touched.</summary>
internal static class Desktop
{
    /// <summary>The window in front, or null when there is none.</summary>
    public static (IntPtr Handle, FrontWindow Info)? Front() => GetForegroundWindow() is var hwnd && hwnd != IntPtr.Zero ? (hwnd, Describe(hwnd)) : null;

    public static FrontWindow Describe(IntPtr hwnd)
    {
        GetWindowRect(hwnd, out var rect);
        GetWindowThreadProcessId(hwnd, out var process);
        var style = GetWindowLong(hwnd, GWL_STYLE);
        return new FrontWindow(rect, MonitorOf(hwnd).Bounds, IsZoomed(hwnd), (style & WS_CAPTION) == WS_CAPTION, process == Environment.ProcessId,
            hwnd == GetDesktopWindow() || hwnd == GetShellWindow() || ClassOf(hwnd) is "WorkerW" or "Progman" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd",
            ProgramOf(process));
    }

    /// <summary>SHQueryUserNotificationState; 0 when Windows doesn't tell.</summary>
    public static int NotificationState() => SHQueryUserNotificationState(out var state) == 0 ? state : 0;

    /// <summary>Still there, and to be seen.</summary>
    public static bool IsShown(IntPtr hwnd) => IsWindow(hwnd) && IsWindowVisible(hwnd) && !IsIconic(hwnd) && !IsCloaked(hwnd);

    /// <summary>The rectangles of the windows above <paramref name="own"/> one can't see through.</summary>
    public static (ScreenRect Own, List<ScreenRect> Above) Over(IntPtr own)
    {
        var above = new List<ScreenRect>();
        var front = GetForegroundWindow();
        var bounds = Frame(own);
        EnumWindows((hwnd, _) =>
        {
            if (hwnd == own) return false; // the rest lie below
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
            var style = GetWindowLong(hwnd, GWL_STYLE);
            var extra = GetWindowLong(hwnd, GWL_EXSTYLE);
            // Overlays and other see-through windows hide nothing.
            if ((extra & (WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW)) != 0) return true;
            var titled = (style & WS_CAPTION) == WS_CAPTION;
            if (!titled && hwnd != front && (extra & WS_EX_NOREDIRECTIONBITMAP) != 0) return true;
            if (IsCloaked(hwnd)) return true;
            var rect = Frame(hwnd);
            if (!rect.Intersect(bounds).IsEmpty) above.Add(rect);
            return true;
        }, IntPtr.Zero);
        return (bounds, above);
    }

    /// <summary>A window's visible frame, without its shadow.</summary>
    public static ScreenRect Frame(IntPtr hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out Rect rect, Marshal.SizeOf<Rect>()) != 0) GetWindowRect(hwnd, out rect);
        return rect;
    }

    public static bool IsCloaked(IntPtr hwnd) => DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    // MARK: Screens

    /// <param name="Name">Windows' own name for it ("\\.\DISPLAY1"), which stays while it's connected.</param>
    public sealed record Screen(string Name, ScreenRect Bounds, ScreenRect WorkArea, bool Primary, double Scale);

    public static IReadOnlyList<Screen> Screens()
    {
        var all = new List<Screen>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, ref Rect _, IntPtr _) =>
        {
            all.Add(Read(monitor));
            return true;
        }, IntPtr.Zero);
        // Left to right, as they stand on the desk.
        return [.. all.OrderBy(s => s.Bounds.Left).ThenBy(s => s.Bounds.Top)];
    }

    public static Screen MonitorOf(IntPtr hwnd) => Read(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST));

    private static Screen Read(IntPtr monitor)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return new("", default, default, false, 1);
        var scale = GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1;
        return new(info.Device, info.Monitor, info.Work, (info.Flags & 1) != 0, scale);
    }

    // MARK: A window nobody can touch

    /// <summary>Clicks go through it, it never takes the focus, and neither the taskbar nor Alt+Tab lists it.</summary>
    public static void MakeUntouchable(IntPtr hwnd)
    {
        var extra = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, (extra | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST) & ~WS_EX_APPWINDOW);
        DropFrame(hwnd);
        SetOpacity(hwnd, 0);
        var round = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
    }

    /// <summary>No frame of any kind. A window without border and title bar keeps a thin one, and the Windows App SDK puts
    /// its style back whenever it's taken away; so the window says its content goes to the edge and draws no frame.</summary>
    private static void DropFrame(IntPtr hwnd) => Native.SetWindowSubclass(hwnd, Frameless, 1, 0);

    private static readonly Native.SubclassProc Frameless = (hwnd, msg, wParam, lParam, _, _) => msg switch
    {
        WM_NCCALCSIZE when wParam != IntPtr.Zero => IntPtr.Zero,
        WM_NCPAINT => IntPtr.Zero,
        WM_NCACTIVATE => 1,
        _ => Native.DefSubclassProc(hwnd, msg, wParam, lParam),
    };
    private const uint WM_NCCALCSIZE = 0x83, WM_NCPAINT = 0x85, WM_NCACTIVATE = 0x86;

    public static bool IsUntouchable(IntPtr hwnd)
    {
        const int all = WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
        return (GetWindowLong(hwnd, GWL_EXSTYLE) & all) == all;
    }

    public static void SetOpacity(IntPtr hwnd, double opacity) => SetLayeredWindowAttributes(hwnd, 0, (byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255), LWA_ALPHA);

    /// <summary>Moves it above everything without activating it.</summary>
    public static void PlaceOnTop(IntPtr hwnd, ScreenRect rect) =>
        SetWindowPos(hwnd, new IntPtr(-1), rect.Left, rect.Top, rect.Width, rect.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_NOOWNERZORDER | SWP_FRAMECHANGED);

    public static void Hide(IntPtr hwnd) => ShowWindow(hwnd, 0);

    // MARK: Windows

    private static string ClassOf(IntPtr hwnd)
    {
        var name = new StringBuilder(64);
        GetClassName(hwnd, name, name.Capacity);
        return name.ToString();
    }

    private static string ProgramOf(uint process)
    {
        const uint QueryLimitedInformation = 0x1000;
        var handle = OpenProcess(QueryLimitedInformation, false, process);
        if (handle == IntPtr.Zero) return "";
        try
        {
            var path = new StringBuilder(1024);
            var length = path.Capacity;
            return QueryFullProcessImageName(handle, 0, path, ref length) ? Path.GetFileNameWithoutExtension(path.ToString()) : "";
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private const int GWL_STYLE = -16, GWL_EXSTYLE = -20, WS_CAPTION = 0xC00000;
    /// <summary>WS_EX_DLGMODALFRAME, WINDOWEDGE, CLIENTEDGE and STATICEDGE.</summary>
    private const int WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000, WS_EX_LAYERED = 0x80000,
        WS_EX_NOREDIRECTIONBITMAP = 0x200000, WS_EX_NOACTIVATE = 0x8000000;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9, DWMWA_CLOAKED = 14;
    private const uint MONITOR_DEFAULTTONEAREST = 2, LWA_ALPHA = 2, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40, SWP_NOOWNERZORDER = 0x200, SWP_FRAMECHANGED = 0x20;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
        public static implicit operator ScreenRect(Rect r) => new(r.Left, r.Top, r.Right, r.Bottom);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);
    private delegate bool EnumMonitorsProc(IntPtr monitor, IntPtr dc, ref Rect rect, IntPtr param);

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr param);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, EnumMonitorsProc proc, IntPtr param);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Rect value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint process);
    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder path, ref int length);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
