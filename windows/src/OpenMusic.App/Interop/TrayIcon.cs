using System.Runtime.InteropServices;

namespace OpenMusic.App.Interop;

/// <summary>
/// Songless's icon in the notification area (Shell_NotifyIcon, version 4): its tooltip names the song, a left click
/// brings the window back, a right click opens a small menu. It lives only while the process does (removed in
/// <see cref="Dispose"/>, and put back when Explorer restarts), so nothing stays registered after Songless quits.
/// </summary>
internal sealed partial class TrayIcon : IDisposable
{
    /// <param name="Children">A submenu instead of a command.</param>
    public sealed record MenuEntry(string Text, Action Run, bool Enabled = true, bool Separator = false, IReadOnlyList<MenuEntry>? Children = null)
    {
        public static MenuEntry Line { get; } = new("", () => { }, Separator: true);
    }

    private const uint CallbackMessage = 0x8000 + 0x4D; // WM_APP + 77
    private const uint IconId = 1;
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_INFO = 0x10, NIF_SHOWTIP = 0x80;
    private const uint NIIF_WARNING = 0x2, NIIF_RESPECT_QUIET_TIME = 0x80;
    private const uint NOTIFYICON_VERSION_4 = 4;
    private const uint NIN_SELECT = 0x400, NIN_KEYSELECT = 0x401, WM_CONTEXTMENU = 0x7B, WM_LBUTTONDBLCLK = 0x203;
    private const uint MF_STRING = 0, MF_GRAYED = 1, MF_POPUP = 0x10, MF_SEPARATOR = 0x800;
    private const uint TPM_RIGHTBUTTON = 0x2, TPM_RETURNCMD = 0x100, TPM_NONOTIFY = 0x80, TPM_BOTTOMALIGN = 0x20;

    private readonly IntPtr _hwnd;
    private readonly uint _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    private IntPtr _icon;
    private string _tip = "";
    private bool _added;
    /// <summary>It should be there: a taskbar that comes later (right after sign-in) gets it too.</summary>
    private bool _wanted;

    /// <summary>A left click (or Enter on the icon).</summary>
    public event Action? Activated;

    /// <summary>The right-click menu, built when it opens.</summary>
    public Func<IReadOnlyList<MenuEntry>>? Menu { get; set; }

    public TrayIcon(IntPtr hwnd, WindowHook hook, string iconPath)
    {
        _hwnd = hwnd;
        var size = Native.GetSystemMetricsForDpi(Native.SM_CXSMICON, Math.Max(96u, Native.GetDpiForWindow(hwnd)));
        if (File.Exists(iconPath)) _icon = Native.LoadImage(IntPtr.Zero, iconPath, Native.IMAGE_ICON, size, size, Native.LR_LOADFROMFILE);
        hook.Message += OnMessage;
    }

    public bool IsShown => _added;

    public void Show(string tip)
    {
        _tip = tip;
        _wanted = true;
        if (_added)
        {
            Update(tip);
            return;
        }
        var data = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        _added = Shell_NotifyIconW(NIM_ADD, ref data);
        if (!_added) return;
        data.uVersionOrTimeout = NOTIFYICON_VERSION_4;
        Shell_NotifyIconW(NIM_SETVERSION, ref data);
    }

    public void Update(string tip)
    {
        _tip = tip;
        if (!_added) return;
        var data = Data(NIF_TIP | NIF_SHOWTIP);
        Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    /// <summary>A short message from the icon (Windows shows it as a notification; not during Focus or a full-screen game).</summary>
    public void Tell(string title, string text)
    {
        if (!_added) return;
        var data = Data(NIF_INFO);
        data.szInfoTitle = title.Length <= 63 ? title : title[..62] + "…";
        data.szInfo = text.Length <= 255 ? text : text[..254] + "…";
        data.dwInfoFlags = NIIF_WARNING | NIIF_RESPECT_QUIET_TIME;
        Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    public void Hide()
    {
        _wanted = false;
        if (!_added) return;
        var data = Data(0);
        Shell_NotifyIconW(NIM_DELETE, ref data);
        _added = false;
    }

    public void Dispose()
    {
        Hide();
        if (_icon != IntPtr.Zero) Native.DestroyIcon(_icon);
        _icon = IntPtr.Zero;
    }

    /// <summary>The tooltip's text: Windows shows at most 127 characters.</summary>
    public static string Tip(string text) => text.Length <= 127 ? text : text[..126] + "…";

    /// <summary>A song's name as a menu entry: a menu takes '&amp;' for a shortcut letter, and a long name is cut.</summary>
    public static string MenuText(string text) => (text.Length <= 60 ? text : text[..59] + "…").Replace("&", "&&");

    private NOTIFYICONDATAW Data(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _hwnd,
        uID = IconId,
        uFlags = flags,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = Tip(_tip),
        szInfo = "",
        szInfoTitle = "",
    };

    private bool OnMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == _taskbarCreated && _wanted)
        {
            // Explorer restarted (or only now came up): its icons are gone, add ours again.
            _added = false;
            Show(_tip);
            return false;
        }
        if (msg != CallbackMessage) return false;
        var evt = (uint)((long)lParam & 0xFFFF);
        switch (evt)
        {
            case NIN_SELECT or NIN_KEYSELECT or WM_LBUTTONDBLCLK:
                Activated?.Invoke();
                break;
            case WM_CONTEXTMENU:
                var x = (short)((long)wParam & 0xFFFF);
                var y = (short)(((long)wParam >> 16) & 0xFFFF);
                ShowMenu(x, y);
                break;
        }
        return true;
    }

    private void ShowMenu(int x, int y)
    {
        if (Menu?.Invoke() is not { Count: > 0 } entries) return;
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            var commands = new List<MenuEntry>();
            Fill(menu, entries, commands);
            // The menu closes when it loses focus only if the window it belongs to is in front.
            Native.SetForegroundWindow(_hwnd);
            var chosen = TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY | TPM_BOTTOMALIGN, x, y, _hwnd, IntPtr.Zero);
            PostMessageW(_hwnd, 0, IntPtr.Zero, IntPtr.Zero);
            if (chosen > 0 && chosen <= commands.Count && commands[chosen - 1].Enabled) commands[chosen - 1].Run();
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    /// <summary>Adds the entries, submenus too; a command's id is its place in <paramref name="commands"/>, from 1.</summary>
    private static void Fill(IntPtr menu, IReadOnlyList<MenuEntry> entries, List<MenuEntry> commands)
    {
        foreach (var e in entries)
        {
            var flags = e.Enabled ? MF_STRING : MF_GRAYED;
            if (e.Separator) AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, null);
            else if (e.Children is { } children && CreatePopupMenu() is var sub && sub != IntPtr.Zero)
            {
                Fill(sub, children, commands);
                // Closed with the menu it hangs in.
                AppendMenuW(menu, flags | MF_POPUP, (UIntPtr)(nuint)sub, e.Text);
            }
            else
            {
                commands.Add(e);
                AppendMenuW(menu, flags, (UIntPtr)(uint)commands.Count, e.Text);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersionOrTimeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATAW data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string name);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenuW(IntPtr menu, uint flags, UIntPtr id, string? text);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}
