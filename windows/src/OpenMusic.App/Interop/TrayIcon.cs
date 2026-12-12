using System.Runtime.InteropServices;

namespace OpenMusic.App.Interop;

/// <summary>
/// Songless's icon in the notification area (Shell_NotifyIcon, version 4): its tooltip names the song, a left click
/// brings the window back, a right click opens a small menu. It lives only while the process does (removed in
/// <see cref="Dispose"/>, and put back when Explorer restarts), so nothing stays registered after Songless quits.
/// </summary>
internal sealed partial class TrayIcon : IDisposable
{
    public sealed record MenuEntry(string Text, Action Run, bool Enabled = true, bool Separator = false)
    {
        public static MenuEntry Line { get; } = new("", () => { }, Separator: true);
    }

    private const uint CallbackMessage = 0x8000 + 0x4D; // WM_APP + 77
    private const uint IconId = 1;
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_SHOWTIP = 0x80;
    private const uint NOTIFYICON_VERSION_4 = 4;
    private const uint NIN_SELECT = 0x400, NIN_KEYSELECT = 0x401, WM_CONTEXTMENU = 0x7B, WM_LBUTTONDBLCLK = 0x203;
    private const uint MF_STRING = 0, MF_GRAYED = 1, MF_SEPARATOR = 0x800;
    private const uint TPM_RIGHTBUTTON = 0x2, TPM_RETURNCMD = 0x100, TPM_NONOTIFY = 0x80, TPM_BOTTOMALIGN = 0x20;

    private readonly IntPtr _hwnd;
    private readonly uint _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    private IntPtr _icon;
    private string _tip = "";
    private bool _added;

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

    public void Hide()
    {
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
        if (msg == _taskbarCreated && _added)
        {
            // Explorer restarted: its icons are gone, add ours again.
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
            for (var i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e.Separator) AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, null);
                else AppendMenuW(menu, MF_STRING | (e.Enabled ? 0 : MF_GRAYED), (UIntPtr)(uint)(i + 1), e.Text);
            }
            // The menu closes when it loses focus only if the window it belongs to is in front.
            Native.SetForegroundWindow(_hwnd);
            var chosen = TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY | TPM_BOTTOMALIGN, x, y, _hwnd, IntPtr.Zero);
            PostMessageW(_hwnd, 0, IntPtr.Zero, IntPtr.Zero);
            if (chosen > 0 && chosen <= entries.Count && entries[chosen - 1] is { Separator: false, Enabled: true } pick) pick.Run();
        }
        finally
        {
            DestroyMenu(menu);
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
