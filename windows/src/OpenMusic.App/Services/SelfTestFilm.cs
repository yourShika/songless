#if DEBUG
using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml;
using Windows.Foundation;

namespace OpenMusic.App.Services;

/// <summary>
/// The self-test's camera for things that move: <c>film &lt;file.png&gt; &lt;AutomationId&gt; &lt;frames&gt; &lt;ms&gt;
/// [&lt;above&gt; &lt;below&gt;]</c> takes that many pictures of a control, one every so many ms, while the next commands
/// already run, and writes them below each other into one file, the time of each into <c>&lt;file&gt;.txt</c>.
/// <c>film mini …</c> is the mini player's window, and <c>cpu &lt;s&gt;</c> logs how much of a processor the app takes.
/// </summary>
internal static class SelfTestFilm
{
    public static async Task<bool> Run(string command, string arg, Func<string, FrameworkElement?> find)
    {
        switch (command)
        {
            case "film":
            {
                var mini = arg.StartsWith("mini ", StringComparison.Ordinal);
                var words = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(mini ? 1 : 0).ToArray();
                var window = App.MainWindow!;
                var (hwnd, root) = mini
                    ? (WinRT.Interop.WindowNative.GetWindowHandle(window.MiniPlayer!), (FrameworkElement)window.MiniPlayer!.Content)
                    : (window.Hwnd, (FrameworkElement)window.Content);
                var element = (mini ? Controls.FlowCapsule.Find(root, words[1]) : find(words[1])) ?? throw new InvalidOperationException($"no {words[1]}");
                int Number(int i, int without) => words.Length > i ? int.Parse(words[i], CultureInfo.InvariantCulture) : without;
                var scale = root.XamlRoot.RasterizationScale;
                var at = element.TransformToVisual(root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                var (left, top) = ((int)(at.X * scale), (int)((at.Y - Number(4, 0)) * scale));
                var (width, height) = ((int)(at.Width * scale), (int)((at.Height + Number(4, 0) + Number(5, 0)) * scale));
                var (frames, every) = (Number(2, 10), Number(3, 50));
                _ = Task.Run(async () =>
                {
                    var strip = new byte[width * height * frames * 4];
                    var times = new List<string>();
                    var clock = Stopwatch.StartNew();
                    for (var f = 0; f < frames; f++)
                    {
                        while (clock.ElapsedMilliseconds < f * every) Thread.Sleep(1);
                        times.Add(clock.Elapsed.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture));
                        var (w, h, pixels) = SelfTestLyrics.Capture(hwnd);
                        for (var y = 0; y < height; y++)
                            if (top + y >= 0 && top + y < h)
                                Buffer.BlockCopy(pixels, ((top + y) * w + Math.Max(0, left)) * 4, strip, (f * height + y) * width * 4, Math.Min(width, w - Math.Max(0, left)) * 4);
                    }
                    var path = Path.GetFullPath(words[0]);
                    await SelfTestLyrics.SaveAsync(path, width, height * frames, strip);
                    await File.WriteAllTextAsync(path + ".txt", $"{height}\n{string.Join('\n', times)}\n");
                    Log.Info($"selftest: filmed {frames} pictures in {clock.ElapsedMilliseconds} ms to {path}");
                });
                return true;
            }
            case "cpu":
            {
                using var own = Process.GetCurrentProcess();
                var (used, clock) = (own.TotalProcessorTime, Stopwatch.StartNew());
                await Task.Delay(TimeSpan.FromSeconds(double.Parse(arg, CultureInfo.InvariantCulture)));
                own.Refresh();
                Log.Info(FormattableString.Invariant($"selftest: cpu {(own.TotalProcessorTime - used).TotalMilliseconds / clock.Elapsed.TotalMilliseconds * 100:0.00} % of one processor"));
                return true;
            }
        }
        return false;
    }
}
#endif
