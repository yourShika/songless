#if DEBUG
using System.Diagnostics;
using System.Globalization;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace OpenMusic.App.Controls;

/// <summary>For the self-test (<c>lyrics-trace</c>): where the lines lie in every frame, to measure what a seek does to
/// them. One row per frame: the ms, the song's time as the player and as the engine have it, the current line, the
/// scroller's place, how far the current line is from its place (px; nothing while it has no row), which lines are lit,
/// how many lines can be seen, how strongly the list shows, and whether it is still being moved. Looking makes garbage of its
/// own: frames 50 ms apart are mostly the trace's, and what the compositor draws in them (<see cref="Draw"/>) goes on.</summary>
public sealed partial class LyricsView
{
    private static StreamWriter? _trace;
    private static Stopwatch _traceClock = new();
    private static LyricsView? _traced;

    internal static void TraceNote(string what) => _trace?.WriteLine(string.Create(CultureInfo.InvariantCulture, $"# {_traceClock.Elapsed.TotalMilliseconds:0} {what}"));

    internal static void TraceStart(string file)
    {
        lock (Instances) _traced = Instances.Select(w => w.TryGetTarget(out var v) ? v : null).OfType<LyricsView>().LastOrDefault(v => v.IsShown);
        if (_traced is null) throw new InvalidOperationException("no lyrics show");
        TraceStop();
        _trace = new StreamWriter(file) { AutoFlush = true };
        _trace.WriteLine("ms;player;engine;index;offset;extent;off;lit;seen;shown;moves");
        _traceClock = Stopwatch.StartNew();
        CompositionTarget.Rendering += TraceFrame;
    }

    internal static void TraceStop()
    {
        CompositionTarget.Rendering -= TraceFrame;
        _trace?.Dispose();
        _trace = null;
    }

    /// <summary>As the wheel does it: whatever moves the lines stops, and they lie elsewhere.</summary>
    internal static void ScrollByHand(double by)
    {
        _traced?.StopGlide();
        _traced?._scroller?.ChangeView(null, _traced._scroller.VerticalOffset + by, null, true);
    }

    /// <summary>As a click does it: the press stops whatever moves the lines, then the song goes there.</summary>
    internal static void ClickLine(int line)
    {
        if (_traced is not { } view) return;
        view.StopGlide();
        view.LineClicked(view.ViewModel.LyricLines[line]);
    }

    private static void TraceFrame(object? sender, object e) => _traced?.TraceRow();

    private void TraceRow()
    {
        FindLines();
        if (_trace is not { } trace || _scroller is not { } scroller || Lines.ItemsPanelRoot is not { } panel) return;
        var index = ViewModel.CurrentLyricIndex;
        var off = "";
        var lit = new List<int>();
        var seen = 0;
        foreach (var child in panel.Children)
        {
            var at = Lines.IndexFromContainer(child);
            if (at < 0) continue;
            var top = child.TransformToVisual(scroller).TransformPoint(default).Y;
            if (top < scroller.ViewportHeight - 20 && top + child.ActualSize.Y > 20 && child.Opacity > 0.05) seen++;
            if (child is Microsoft.UI.Xaml.Controls.ListViewItem { ContentTemplateRoot: LyricLineView { IsLit: true } }) lit.Add(at);
            if (at == index) off = (top - Math.Min(scroller.ViewportHeight * Anchor, top + scroller.VerticalOffset)).ToString("0", CultureInfo.InvariantCulture);
        }
        trace.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{_traceClock.Elapsed.TotalMilliseconds:0};{App.Services.Player.CurrentTime:0.00};{App.Services.Engine.ActivePlayer.PlaybackSession.Position.TotalSeconds:0.00};{index};{scroller.VerticalOffset:0.00};{scroller.ExtentHeight:0};{off};{string.Join(',', lit)};{seen};{Lines.Opacity:0.00};{(_steps ? 1 : 0)}"));
    }
}
#endif
