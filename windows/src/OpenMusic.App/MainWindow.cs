using OpenMusic.App.Interop;
using OpenMusic.App.Services;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using WinRT.Interop;

namespace OpenMusic.App;

/// <summary>
/// The main window: Mica Alt backdrop, content extended into the title bar (the shell draws its own, with back and
/// search), the media controls (SMTC) and the taskbar thumbnail buttons. The UI itself is <see cref="ShellPage"/>.
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly WindowHook _hook;
    private MiniPlayerWindow? _mini;

    public ShellPage Shell { get; }
    public IntPtr Hwnd { get; }

    public MainWindow()
    {
        var services = App.Services;
        Title = OpenMusic.Core.ProductInfo.Name;
        Hwnd = WindowNative.GetWindowHandle(this);
        _hook = new WindowHook(Hwnd) { AllowOversize = services.Options.IsSnapshot, MinimumSize = (640, 560) };

        SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Songless.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);

        Shell = new ShellPage(this);
        Content = Shell;
        SetTitleBar(Shell.TitleBarElement);

        var (w, h) = services.Options.IsSnapshot ? (1440, 900) : services.Options.Size ?? (1320, 860);
        ResizeClient(w, h);
        // Where it was last time (not for snapshots or a --size run, which want a known size).
        if (services.Options.IsSnapshot || services.Options.Size is not null || !RestorePlacement()) CenterOnScreen();
        if (!services.Options.IsSnapshot) TrackPlacement();

        _ = new TaskbarButtons(Hwnd, _hook, services.Player);
        // An isolated test run stays out of the Windows media flyout and the media keys.
        if (!AppPaths.Isolated) _ = new SystemMediaControls(services.Engine.Player, services.Player, services.Dispatcher, services.LiveLyrics);

        var theme = services.Options.Theme ?? services.Settings.Values.Theme;
        if (theme is "dark" or "light") SetTheme(theme == "dark" ? ElementTheme.Dark : ElementTheme.Light);
        Shell.Loaded += (_, _) => Appearance.Apply();
        Closed += (_, _) =>
        {
            services.Persistence?.FlushSynchronously();
            DownloadCenter.Flush();
            _mini?.Close();
            SongOverlayHost.Current?.Close();
            SongNotifier.Current?.Clear();
            services.Engine.Dispose();
        };
        Activated += (_, e) =>
        {
            UpdateCaptionColors();
            if (e.WindowActivationState != WindowActivationState.Deactivated) 
            {
                services.Updater.WindowActivated();
                services.Own.WindowActivated();
                services.Hub.WindowActivated();
            }
        };
        if (services.Options.Mini) services.Dispatcher.TryEnqueue(ShowMiniPlayer);
        StartShellFeatures();
    }

    /// <summary>Brings the window to the front (a second launch, a link handed over from another launch).</summary>
    public void BringToFront()
    {
        ShowFromTray();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        Activate();
        Native.SetForegroundWindow(Hwnd);
    }

    /// <summary>Sizes the client area in effective pixels (scaled by the monitor's DPI).</summary>
    public void ResizeClient(int width, int height)
    {
        var scale = Native.GetDpiForWindow(Hwnd) / 96.0;
        AppWindow.ResizeClient(new SizeInt32((int)Math.Round(width * scale), (int)Math.Round(height * scale)));
    }

    private AppSettings.WindowPlacement? _placement;

    /// <summary>Puts the window back where the last session left it, if that's still on a screen.</summary>
    private bool RestorePlacement()
    {
        if (App.Services.Settings.Values.Window is not { Width: > 200, Height: > 200 } saved) return false;
        var rect = new RectInt32(saved.X, saved.Y, saved.Width, saved.Height);
        var area = DisplayArea.GetFromRect(rect, DisplayAreaFallback.None);
        if (area is null) return false; // the monitor it was on is gone
        var work = area.WorkArea;
        // At least the title bar's middle must be on that screen to grab.
        var visible = saved.X + saved.Width / 2 >= work.X && saved.X + saved.Width / 2 <= work.X + work.Width
            && saved.Y >= work.Y - 8 && saved.Y < work.Y + work.Height - 40;
        if (!visible) return false;
        AppWindow.MoveAndResize(rect);
        // The bounds to come back to from maximized, until the window is moved.
        _placement = new AppSettings.WindowPlacement { X = saved.X, Y = saved.Y, Width = saved.Width, Height = saved.Height, Maximized = saved.Maximized };
        if (saved.Maximized && App.Services.Options.Autostart) _maximizeOnShow = true;
        else if (saved.Maximized && AppWindow.Presenter is OverlappedPresenter presenter) presenter.Maximize();
        return true;
    }

    /// <summary>Keeps the restored bounds as the window moves (a maximized window's are the ones before it), and saves
    /// them when it closes.</summary>
    private void TrackPlacement()
    {
        void Remember()
        {
            var state = (AppWindow.Presenter as OverlappedPresenter)?.State;
            // Minimized, or full screen (full-screen lyrics): not a place to come back to.
            if (state is null or OverlappedPresenterState.Minimized) return;
            _placement ??= new AppSettings.WindowPlacement();
            _placement.Maximized = state == OverlappedPresenterState.Maximized;
            if (_placement.Maximized) return;
            (_placement.X, _placement.Y) = (AppWindow.Position.X, AppWindow.Position.Y);
            (_placement.Width, _placement.Height) = (AppWindow.Size.Width, AppWindow.Size.Height);
        }
        Remember();
        AppWindow.Changed += (_, e) =>
        {
            if (e.DidPositionChange || e.DidSizeChange || e.DidPresenterChange) Remember();
        };
        Closed += (_, _) =>
        {
            App.Services.Settings.FlushQuiet();
            if (_placement is not { Width: > 0 }) return;
            _placement.Maximized |= _maximizeOnShow; // started with Windows and never shown
            App.Services.Settings.Values.Window = _placement;
            App.Services.Settings.SaveNow();
        };
    }

    /// <summary>Makes <paramref name="child"/> (a sign-in window) owned by this window and centered on it, so it opens
    /// over the app and stays with it rather than wherever Windows puts new windows.</summary>
    public void Own(Window child)
    {
        var hwnd = WindowNative.GetWindowHandle(child);
        Native.SetWindowLongPtr(hwnd, Native.GWLP_HWNDPARENT, Hwnd);
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        // Never bigger than the screen it opens on (a margin left around it).
        var size = child.AppWindow.Size;
        var margin = (int)(24 * Native.GetDpiForWindow(Hwnd) / 96.0);
        var fitted = new SizeInt32(Math.Min(size.Width, work.Width - 2 * margin), Math.Min(size.Height, work.Height - 2 * margin));
        if (fitted.Width != size.Width || fitted.Height != size.Height)
        {
            child.AppWindow.Resize(fitted);
            size = fitted;
        }
        // Centered over Songless, kept on its screen.
        var (x, y) = (AppWindow.Position.X + (AppWindow.Size.Width - size.Width) / 2, AppWindow.Position.Y + (AppWindow.Size.Height - size.Height) / 2);
        x = Math.Clamp(x, work.X, Math.Max(work.X, work.X + work.Width - size.Width));
        y = Math.Clamp(y, work.Y, Math.Max(work.Y, work.Y + work.Height - size.Height));
        child.AppWindow.Move(new PointInt32(x, y));
    }

    private void CenterOnScreen()
    {
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var size = AppWindow.Size;
        AppWindow.Move(new PointInt32(area.X + Math.Max(0, (area.Width - size.Width) / 2), area.Y + Math.Max(0, (area.Height - size.Height) / 2)));
    }

    public void SetTheme(ElementTheme theme)
    {
        Shell.RequestedTheme = theme;
        // Not the mini player: it is dark in both themes, everything there lies on the dimmed cover.
        UpdateCaptionColors();
    }

    /// <summary>The caption buttons (minimize, maximize, close) follow the app's theme, not the system's.</summary>
    public void UpdateCaptionColors() => CaptionColors(AppWindow.TitleBar, Shell.ActualTheme == ElementTheme.Dark);

    /// <summary>A window's caption buttons in the light or dark theme (the main window, the mini player).</summary>
    internal static void CaptionColors(Microsoft.UI.Windowing.AppWindowTitleBar bar, bool dark)
    {
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = dark ? Colors.White : Colors.Black;
        bar.ButtonInactiveForegroundColor = dark ? ColorHelper.FromArgb(0x80, 0xFF, 0xFF, 0xFF) : ColorHelper.FromArgb(0x80, 0, 0, 0);
        bar.ButtonHoverBackgroundColor = dark ? ColorHelper.FromArgb(0x18, 0xFF, 0xFF, 0xFF) : ColorHelper.FromArgb(0x10, 0, 0, 0);
        bar.ButtonHoverForegroundColor = bar.ButtonForegroundColor;
        bar.ButtonPressedBackgroundColor = dark ? ColorHelper.FromArgb(0x10, 0xFF, 0xFF, 0xFF) : ColorHelper.FromArgb(0x0A, 0, 0, 0);
        bar.ButtonPressedForegroundColor = bar.ButtonForegroundColor;
    }

    public void ShowMiniPlayer() => ShowMiniPlayer(activate: true);

    private void ShowMiniPlayer(bool activate)
    {
        if (_mini is null)
        {
            _mini = new MiniPlayerWindow();
            _mini.Closed += (_, _) => _mini = null;
        }
        if (activate) _mini.Activate();
        else _mini.AppWindow.Show(activateWindow: false);
    }

    public MiniPlayerWindow? MiniPlayer => _mini;

    /// <summary>The global hotkey: opens the mini player, or closes it again. The app in front keeps the focus.</summary>
    public void ToggleMiniPlayer()
    {
        if (_mini is { } mini) mini.Close();
        else ShowMiniPlayer(activate: false);
    }
}
