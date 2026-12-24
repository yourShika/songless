#if DEBUG
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using OpenMusic.App.Controls;
using OpenMusic.Core;
using Windows.Graphics.Imaging;

namespace OpenMusic.App.Services;

/// <summary>
/// win-par-lyrics: the self-test's lyrics and Canvas commands. <c>lyrics-style &lt;id&gt;</c>, <c>karaoke on|off</c>,
/// <c>vocals &lt;0…1&gt;</c>, <c>lyrics-state</c> (logs the karaoke switch and amount), <c>wait &lt;ms&gt;</c>, <c>fullscreen-lyrics on|off</c>, <c>menu-items</c> (logs an open menu, which <c>grab</c> can't see: it's its own window), <c>toggle &lt;AutomationId&gt;</c>, <c>lyrics-long</c>, <c>lyrics-jump</c>, <c>lyrics-hand</c>, <c>lyrics-click</c>, <c>lyrics-size &lt;id&gt;</c> and <c>lyrics-trace</c> (what a seek does to the lines, frame by frame), and <c>grab &lt;png&gt;</c>: the window
/// as Windows draws it (PrintWindow with the full content), so composition effects, shadows, video and open dialogs show,
/// which <c>snap</c>'s RenderTargetBitmap leaves out.
/// </summary>
internal static class SelfTestLyrics
{
    public static async Task<bool> Run(string command, string arg)
    {
        switch (command)
        {
            case "lyrics-style":
                App.Services.Settings.Values.LyricsStyle = arg;
                App.Services.Settings.Save();
                LyricsView.NotifyLookChanged();
                return true;
            case "karaoke":
                Karaoke.IsOn = arg != "off";
                return true;
            case "vocals":
                VocalReduction.Amount = float.Parse(arg, System.Globalization.CultureInfo.InvariantCulture);
                return true;
            case "no-lyrics":
                // As for a song without any; the demo's all have some.
                var view = App.Services.PlayerViewModel;
                view.LyricLines.Clear();
                view.HasLyrics = false;
                view.LyricsStatus = Strings.T("No lyrics for this song");
                view.NoLyrics = true;
                return true;
            case "lyrics-failed":
                // As when the lyrics couldn't be asked for: the demo never fails.
                var failed = App.Services.PlayerViewModel;
                failed.LyricLines.Clear();
                failed.HasLyrics = failed.NoLyrics = false;
                failed.LyricsStatus = Strings.T("Lyrics couldn't be loaded");
                failed.LyricsFailed = true;
                return true;
            case "lyrics-offset":
                App.Services.Lyrics.SetOffset(App.Services.Player.Current!, int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture));
                return true;
            case "lyrics-timing":
                LyricsView.SetTiming(arg == "off" ? null : App.Services.Player.Current?.Id);
                return true;
            case "lyrics-versions":
                _ = LyricsVersionsDialog.ShowAsync(ShellPage.Current.XamlRoot, App.Services.Player.Current!);
                return true;
            case "lyrics-menu":
                MediaMenus.ForTrack(App.Services.Player.Current!).ShowAt((Microsoft.UI.Xaml.FrameworkElement)ShellPage.Current.Content);
                return true;
            case "lyrics-tap":
                // "lyrics-tap <line>": as a click on that line while the lyrics are being moved.
                var tapped = App.Services.PlayerViewModel.LyricLines[int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)];
                var song0 = App.Services.Player.Current!;
                App.Services.Lyrics.Sync(song0, tapped.Line.Time ?? 0, App.Services.Player.ExactTime);
                Log.Info($"selftest: tapped line {tapped.Index}, lyrics moved {App.Services.Lyrics.Offset(song0)} ms, ticked {App.Services.Player.CurrentTime:0.00}, exact {App.Services.Player.ExactTime:0.00}");
                return true;
            case "lyrics-none":
                App.Services.Lyrics.Choose(App.Services.Player.Current!, arg == "off" ? null : OpenMusic.Core.LyricsChoice.Off);
                return true;
            case "translate":
                // "note": wanted and not there; "on": as if an iPhone had made it.
                App.Services.Lyrics.SetTranslates(arg != "off");
                if (arg == "on" && App.Services.PlayerViewModel.FoundLyrics is { } found) App.Services.Lyrics.FakeTranslation(App.Services.Player.Current!, found);
                return true;
            case "sound-picture":
                App.Services.Settings.Values.SoundPicture = arg != "off";
                App.Services.Settings.Save();
                return true;
            case "lights-state":
                foreach (var lights in All<SoundPictureView>(ShellPage.Current.XamlRoot.Content)) Log.Info($"selftest: lights {lights.DebugState}");
                return true;
            case "tracklist":
                // As if the song playing were a set whose uploader listed its songs.
                var length = App.Services.Player.Duration ?? App.Services.Player.Current!.Duration ?? 240;
                var names = new (string Title, string? Artist)[] { ("Intro", null), ("First Test Song", "Sample Artist"), ("Second Test Song (Sample Remix)", "Another Artist"), ("ID", "ID"), ("Golden", null), ("A Test Song With a Rather Long Name to See Where It Ends", "Sample Artist"), ("Last Test Song", "Third Artist") };
                OpenMusic.Core.Support.TracklistStore.Shared.Put(new([.. names.Select((s, i) => new OpenMusic.Core.Support.TracklistEntry(Math.Round(i * length / names.Length), s.Title, s.Artist))]), App.Services.Player.Current!.Id);
                return true;
            case "looped":
                // "looped <s>": as if the song playing were an upload that holds it several times, one pass this long.
                OpenMusic.Core.Support.LoopedUploads.Shared.Put(App.Services.Player.Current!.Id, double.Parse(arg, System.Globalization.CultureInfo.InvariantCulture));
                return true;
            case "lyrics-search":
                // "lyrics-search <words>": keeps neutral lines for two songs, then searches for the words.
                foreach (var song in App.Services.Player.Queue.Select(q => q.Track).DistinctBy(t => t.Id).Take(2))
                    await App.Services.Lyrics.Library.KeepAsync(song, new OpenMusic.Core.Lyrics { Lines = [new() { Time = 4, Text = "First test line" }, new() { Time = 9, Text = "The blue train leaves at nine" }, new() { Time = 15, Text = "Third test line" }], Source = "LRCLIB" }, null);
                ShellPage.Current.Navigate("search", arg);
                return true;
            case "lyrics-state":
                Log.Info($"selftest: karaoke {(Karaoke.IsOn ? "on" : "off")}, vocals {VocalReduction.Amount:0.00}, style {Karaoke.Style}");
                return true;
            case "wait":
                await Task.Delay(int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture));
                return true;
            case "fullscreen-lyrics":
                ShellPage.Current.ShowFullscreenLyrics(arg != "off");
                return true;
            case "lyrics-long":
                // "lyrics-long [lines] [plain]": made-up lines of very different heights, with breaks, spread over the song (plain: without times).
                var made = LongLyrics(int.TryParse(arg.Split(' ')[0], out var many) ? many : 96, App.Services.Player.Duration ?? App.Services.Player.Current!.Duration ?? 200);
                if (arg.EndsWith(" plain", StringComparison.Ordinal)) made = made with { Lines = [.. made.Lines.Select(l => l with { Time = null })] };
                App.Services.Lyrics.Fake(App.Services.Player.Current!, made);
                App.Services.PlayerViewModel.LyricsFailed = true;
                App.Services.PlayerViewModel.RetryLyrics();
                return true;
            case "lyrics-trace":
                // "lyrics-trace <file>", then "lyrics-trace off": every frame's lines between the two.
                if (arg == "off") LyricsView.TraceStop();
                else LyricsView.TraceStart(Path.GetFullPath(arg));
                return true;
            case "lyrics-hand":
                // "lyrics-hand <px>": the traced lines scrolled by hand.
                LyricsView.ScrollByHand(double.Parse(arg, System.Globalization.CultureInfo.InvariantCulture));
                return true;
            case "lyrics-jump":
                // "lyrics-jump <line>[,<line>…] [ms]": seeks to where the line starts, one after another so many ms apart.
                var jumps = arg.Split(' ');
                foreach (var to in jumps[0].Split(',').Select(int.Parse))
                {
                    LyricsView.TraceNote($"to {to}");
                    App.Services.PlayerViewModel.Seek(App.Services.PlayerViewModel.LyricLines[to].Line.Time ?? 0);
                    if (jumps.Length > 1) await Task.Delay(int.Parse(jumps[1], System.Globalization.CultureInfo.InvariantCulture));
                }
                return true;
            case "lyrics-click":
                // "lyrics-click <line>": as a click on that line in the traced view (another device's too).
                LyricsView.ClickLine(int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture));
                return true;
            case "lyrics-size":
                App.Services.Settings.Values.LyricsSize = arg;
                App.Services.Settings.Save();
                LyricsView.NotifyLookChanged();
                return true;
            case "lyrics-debug":
                foreach (var line in All<LyricLineView>(ShellPage.Current.XamlRoot.Content).Take(int.TryParse(arg, out var n) ? n : 12))
                    Log.Info($"selftest: line {line.DebugState}");
                return true;
            case "menu-items":
                foreach (var popup in Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(ShellPage.Current.XamlRoot))
                    foreach (var item in All<Microsoft.UI.Xaml.Controls.MenuFlyoutItem>(popup.Child))
                        Log.Info($"selftest: menu item {Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(item)} \"{item.Text}\" {(item.IsEnabled ? "" : "(disabled)")}");
                return true;
            case "toggle":
                var target = All<Microsoft.UI.Xaml.FrameworkElement>(ShellPage.Current.XamlRoot.Content)
                    .Concat(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(ShellPage.Current.XamlRoot).SelectMany(p => All<Microsoft.UI.Xaml.FrameworkElement>(p.Child)))
                    .First(e => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(e) == arg);
                switch (target)
                {
                    case Microsoft.UI.Xaml.Controls.RadioButton radio: radio.IsChecked = true; break;
                    case Microsoft.UI.Xaml.Controls.ToggleSwitch flip: flip.IsOn = !flip.IsOn; break;
                    case Microsoft.UI.Xaml.Controls.Primitives.ToggleButton toggle:
                        var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(toggle);
                        ((Microsoft.UI.Xaml.Automation.Provider.IToggleProvider)peer.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Toggle)).Toggle();
                        break;
                }
                return true;
            case "grab":
                await GrabAsync(App.MainWindow!.Hwnd, Path.GetFullPath(arg));
                return true;
            default:
                return await SelfTestCanvas.Run(command, arg);
        }
    }

    private static Lyrics LongLyrics(int count, double length)
    {
        string[] texts =
        [
            "Sample line", "A second made-up line of middling length", "Oh", "This is a rather long made-up line that surely needs two rows, even in a wide window, before it ends",
            "", "Short again", "A test line that goes on and on, past one row and past the next one, only to see how high a line can get in these lyrics when nobody stops it in time",
            "Plain words", "Nothing here is from a song", "One more test line",
        ];
        var step = (length - 12) / count;
        return new() { Lines = [.. Enumerable.Range(0, count).Select(i => new LyricLine(4 + i * step, texts[(i * 7 + i / 10) % texts.Length] is { Length: > 0 } text ? $"{i} {text}" : ""))], Source = "LRCLIB" };
    }

    private static IEnumerable<T> All<T>(Microsoft.UI.Xaml.DependencyObject root) where T : Microsoft.UI.Xaml.DependencyObject
    {
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var deeper in All<T>(child)) yield return deeper;
        }
    }

    internal static async Task GrabAsync(IntPtr hwnd, string path)
    {
        var (w, h, pixels) = Capture(hwnd);
        await SaveAsync(path, w, h, pixels);
        Log.Info($"selftest: grabbed {w}×{h} to {path}");
    }

    /// <summary>The window as Windows draws it (BGRA).</summary>
    internal static (int Width, int Height, byte[] Pixels) Capture(IntPtr hwnd)
    {
        GetClientRect(hwnd, out var rect);
        int w = rect.Right - rect.Left, h = rect.Bottom - rect.Top;
        var screen = GetDC(hwnd);
        var dc = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, w, h);
        var old = SelectObject(dc, bitmap);
        var pixels = new byte[w * h * 4];
        try
        {
            if (!PrintWindow(hwnd, dc, 3)) Log.Info("selftest: PrintWindow failed");
            var info = new BitmapInfoHeader { Size = 40, Width = w, Height = -h, Planes = 1, BitCount = 32 };
            SelectObject(dc, old);
            GetDIBits(dc, bitmap, 0, (uint)h, pixels, ref info, 0);
        }
        finally
        {
            DeleteObject(bitmap);
            DeleteDC(dc);
            ReleaseDC(hwnd, screen);
        }
        return (w, h, pixels);
    }

    internal static async Task SaveAsync(string path, int w, int h, byte[] pixels)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)w, (uint)h, 96, 96, pixels);
        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, Windows.Storage.Streams.InputStreamOptions.None);
        await File.WriteAllBytesAsync(path, bytes);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ClrUsed, ClrImportant;
    }

    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BitmapInfoHeader info, uint usage);
}
#endif
