using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;

namespace OpenMusic.App.Controls;

/// <summary>
/// win-flow: a playlist with Flow on. Every row shows its song's tempo and opens the transition into the next song in
/// the list. Tempos are measured lazily: only rows in view (the panel's visible range, after scrolling settles), at
/// most two at a time, each once (the analyzer keeps them); a row scrolled away before its turn isn't measured.
/// </summary>
public sealed partial class TrackList
{
    private bool _flow;
    private readonly List<TrackRow> _waiting = [];
    private int _measuring;
    private const int MaxMeasuring = 2;

    public static string EditTransitionName => Strings.T("Edit Transition");

    /// <summary>The rows show tempos and transitions (a playlist's Flow switch).</summary>
    public bool Flow
    {
        get => _flow;
        set
        {
            if (_flow == value) return;
            _flow = value;
            if (!value) _waiting.Clear();
            List.ItemTemplate = (DataTemplate)Resources[value ? "FlowTemplate" : _numbered ? "NumberedTemplate" : "CoverTemplate"];
            UpdateFlowRows();
            ScheduleVisible();
        }
    }

    /// <summary>Saved transitions show in the rows (from the editor, a song's menu, another device's settings).</summary>
    private void WatchFlowSettings()
    {
        void Changed() => DispatcherQueue.TryEnqueue(UpdateFlowRows);
        Loaded += (_, _) =>
        {
            App.Services.Settings.Changed += Changed;
            ScheduleVisible(); // a page shown again asks for its rows anew
        };
        Unloaded += (_, _) =>
        {
            App.Services.Settings.Changed -= Changed;
            // Nobody looks at these rows any more: none of them is measured, now or after a game.
            if (IsLoaded) return;
            _waiting.Clear();
            GameMode.Forget(Pump);
        };
    }

    /// <summary>Each row knows whether a song follows it (as shown, filtered or not) and the transition picked into it.</summary>
    internal void UpdateFlowRows()
    {
        if (!_flow) return;
        var flow = App.Services.Flow;
        var analyzer = App.Services.FlowAnalyzer;
        for (var i = 0; i < _shown.Count; i++)
        {
            var row = _shown[i];
            row.HasNext = i + 1 < _shown.Count;
            // As the editor keeps it and playback asks for it: a stand-in counts as the song it stands for.
            var lines = row.HasNext && flow.TransitionBetween(MediaPlaybackEngine.FlowId(row.Track), MediaPlaybackEngine.FlowId(_shown[i + 1].Track)) is { } pair
                ? FlowText.Lines(pair, isOwn: true) : [""];
            (row.PairLine, row.PairBrief, row.PairLeast) = (lines[0], lines[Math.Min(1, lines.Length - 1)], lines[^1]);
            if (row.FlowLine.Length == 0 && analyzer.Shown(row.Track) is { } info) row.FlowLine = Describe(info);
        }
    }

    private ScrollViewer? _flowScroller;
    private DispatcherQueueTimer? _visibleTimer;

    /// <summary>A row being drawn shows its tempo when it's known; which rows get measured is decided by what's in view
    /// (<see cref="QueueVisible"/>), since the list draws rows ahead of the scroll too.</summary>
    private void List_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!_flow || args.InRecycleQueue || args.Item is not TrackRow row || row.FlowLine.Length > 0) return;
        if (App.Services.FlowAnalyzer.Shown(row.Track) is { } info) row.FlowLine = Describe(info);
        ScheduleVisible();
    }

    /// <summary>After the list settles (scrolled, filled, switched on): the rows in view are the ones measured next.</summary>
    private void ScheduleVisible()
    {
        if (!_flow) return;
        if (_flowScroller is null && ListHelpers.Descendant<ScrollViewer>(List) is { } scroller)
        {
            _flowScroller = scroller;
            scroller.ViewChanged += (_, _) => ScheduleVisible();
        }
        _visibleTimer ??= MakeVisibleTimer();
        _visibleTimer.Stop();
        _visibleTimer.Start();
    }

    private DispatcherQueueTimer MakeVisibleTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(200);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => QueueVisible();
        return timer;
    }

    /// <summary>The rows on screen now wait their turn; rows scrolled away before it aren't measured.</summary>
    private void QueueVisible()
    {
        if (!_flow || !IsLoaded || List.ItemsPanelRoot is not ItemsStackPanel panel || panel.FirstVisibleIndex < 0) return;
        var visible = new List<TrackRow>();
        for (var i = panel.FirstVisibleIndex; i <= panel.LastVisibleIndex && i < _shown.Count; i++) visible.Add(_shown[i]);
        _waiting.RemoveAll(r => !visible.Contains(r));
        var analyzer = App.Services.FlowAnalyzer;
        foreach (var row in visible)
        {
            if (row.FlowLine.Length > 0 || analyzer.IsMeasuring(row.Track) || _waiting.Contains(row)) continue;
            if (analyzer.Shown(row.Track) is { } info) row.FlowLine = Describe(info);
            else _waiting.Add(row);
        }
        Pump();
    }

    private void Pump()
    {
        if (!IsLoaded) return;
        if (_flow && _waiting.Count > 0 && GameMode.HoldsBack(Pump)) return;
        // YouTube refused this network for a while: measuring waits (the rows ask again when they show up), as on the
        // iPhone.
        while (_flow && _measuring < MaxMeasuring && _waiting.Count > 0 && !YouTubeBotCheck.IsPaused)
        {
            var row = _waiting[0];
            _waiting.RemoveAt(0);
            // A tempo in a list is no reason to ask YouTube for a whole page of songs: a few at a time, the others when the
            // list is looked at again (YouTubeRequests). Songs kept on this PC are measured from their file.
            if (row.Track.Provider == ProviderId.YouTubeMusic && !DownloadCenter.Shared.IsDownloaded(row.Track) && !App.Services.Played.Has(row.Track) && !YouTubeRequests.TryExtra(YouTubeExtra.ListBeats)) continue;
            _ = MeasureAsync(row);
        }
    }

    private async Task MeasureAsync(TrackRow row)
    {
        _measuring++;
        row.FlowLine = Strings.T("Measuring…");
        try
        {
            var info = await App.Services.FlowAnalyzer.InfoAsync(row.Track);
            // Not measured because of YouTube's bot-check pause: no verdict, the row asks again when it shows up later.
            row.FlowLine = info is not null ? Describe(info) : YouTubeBotCheck.IsPaused ? "" : Strings.T("Couldn't measure");
        }
        catch (Exception e)
        {
            Log.Error("flow: couldn't measure a playlist row", e);
            row.FlowLine = Strings.T("Couldn't measure");
        }
        finally
        {
            _measuring--;
            Pump();
        }
    }

    /// <summary>"124 BPM", "120 → 124 BPM" when the end's tempo differs, or that no steady beat was found.</summary>
    internal static string Describe(FlowInfo info) => info.Tempo switch
    {
        ({ } start, { } end) => Strings.F("{0} → {1} BPM", Math.Round(start), Math.Round(end)),
        ({ } start, null) => FlowText.Bpm(start),
        _ => Strings.T("No steady beat"),
    };

    /// <summary>What a row may say once its song is measured, one below the other; nothing once it is.</summary>
    public static string WidestTempo(string flowLine) => flowLine.Length > 0 && flowLine != Strings.T("Measuring…") ? ""
        : $"{Strings.T("Measuring…")}\n{Strings.T("No steady beat")}\n{Strings.F("{0} → {1} BPM", 188, 188)}";

    private void EditTransition_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TrackRow row }) return;
        var i = _shown.ToList().IndexOf(row);
        if (i < 0 || i + 1 >= _shown.Count) return;
        _ = TransitionEditor.ShowAsync(row.Track, _shown[i + 1].Track, Context, UpdateFlowRows);
    }
}
