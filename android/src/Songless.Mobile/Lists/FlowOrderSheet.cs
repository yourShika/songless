using Avalonia;
using Avalonia.Controls;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.Lists;

/// <summary>Sort for Flow (PlaylistTools.swift's FlowOrderView): the playlist in an order in which one song goes over into
/// the next well, to look at before it is used. Nothing is fetched for it; what isn't measured is said, and downloaded songs
/// are measured when the listener asks.</summary>
/// <param name="mix">The Songless playlist to put in order; null: a service's playlist or a smart one, whose order can only go
/// into a new playlist.</param>
public sealed class FlowOrderSheet(string title, IReadOnlyList<Track> tracks, Guid? mix) : FormSheet
{
    private readonly CancellationTokenSource _gone = new();
    private FlowOrder.Result? _result;
    private IReadOnlyList<FlowInfo?> _infos = [];
    private bool _keepsStart = true;
    private int _asked;
    private ProgressLine? _progress;

    protected override string Title => L.F("Sort “%@” for Flow", title);
    protected override string DoneText => "";

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_result is null) _ = ArrangeAsync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _gone.Cancel();
    }

    private async Task ArrangeAsync()
    {
        var (asked, keep, beat) = (++_asked, _keepsStart, SongFacts.Beat);
        try
        {
            var (plays, downloads) = (await SongFacts.Plays(), SongFacts.Downloads());
            var (infos, result) = await Task.Run(() =>
            {
                var copies = SongFacts.Copies(plays, downloads);
                var found = tracks.Select(t => SongFacts.BeatOf(t.Id, beat, copies)).ToList();
                return (found, FlowOrder.Arrange([.. tracks.Select((t, i) => FlowOrder.Song.Of(t.Artists.FirstOrDefault()?.Name ?? "", found[i]))], keep));
            });
            if (asked != _asked || _gone.IsCancellationRequested) return;
            (_infos, _result) = (infos, result);
        }
        catch (Exception e) { Model.Report(e); return; }
        Write();
    }

    protected override void Fill(Stack into)
    {
        Forms.Section(into, null, L.T("Songs whose tempo and energy go together stand next to each other, as far as Songless knows them."),
            Forms.Switch(L.T("Keep the First Song"), _keepsStart, on => { _keepsStart = on; _ = ArrangeAsync(); }));
        if (_result is not { } result)
        {
            into.Children.Add(new Spinner { Width = 30, Height = 30 }.Center().Pad(0, 60, 0, 0));
            return;
        }
        var waiting = Waiting(result);
        Forms.Section(into, null, Note(result, waiting.Count), Ui.Text(Sentence(result), Style.Headline, lines: 4).Pad(16, 14, 16, 14),
            mix is null ? null : Forms.Button(L.T("Use This Order"), Apply, "checkmark", enabled: !result.IsSame),
            Forms.Button(L.T("Save as New Playlist"), Save, "plus"),
            _progress is not null ? Ui.Column(8, Ui.Text(L.T("Measure Downloaded Songs")), Loose(_progress)).Pad(16, 12, 16, 14)
                : waiting.Count > 0 ? Forms.Button(L.T("Measure Downloaded Songs"), () => Measure(waiting), "metronome") : null);
        into.Children.Add(Ui.Text(L.T("New Order"), Style.Headline, Design.Look.Secondary).Pad(16, 0, 16, 8));
        Forms.Card(into, new Views.Lazy(result.Order.Count, i =>
        {
            var place = result.Order[i];
            return Forms.Song(tracks[place], Ui.Text(Tempo(_infos[place]), Style.Caption, Design.Look.Secondary, lines: 2).Do(t => t.MaxWidth = 100));
        }) { Extent = Forms.SongHeight });
    }

    /// <summary>The page is written anew around the bar.</summary>
    private static Control Loose(Control view)
    {
        if (view.Parent is Panel old) old.Children.Remove(view);
        return view;
    }

    private string Sentence(FlowOrder.Result result) =>
        tracks.Count - result.Unmeasured.Count < 2 ? L.T("Songless hasn't measured enough of these songs yet.")
        : result.IsSame ? L.F("%lld of %lld transitions on the beat. There is no better order.", result.Before, result.Transitions)
        : L.F("%lld of %lld transitions on the beat, instead of %lld.", result.After, result.Transitions, result.Before);

    private static string? Note(FlowOrder.Result result, int waiting) => result.Unmeasured.Count == 0 ? null
        : L.F("%lld songs aren't measured yet and stand at the end.", result.Unmeasured.Count) + " "
            + (waiting == 0 ? L.T("That happens when they play with Flow or are downloaded.") : L.F("%lld of them are downloaded and can be measured now, without the internet.", waiting));

    private static string Tempo(FlowInfo? info)
    {
        if (info is null) return L.T("not measured");
        if (info.Tempo is not { } tempo) return L.T("no steady beat");
        static string Whole(double bpm) => Math.Round(bpm).ToString(L.Culture);
        return L.F("%@ BPM", tempo.End is { } end && Whole(end) != Whole(tempo.Start) ? $"{Whole(tempo.Start)} → {Whole(end)}" : Whole(tempo.Start));
    }

    private IReadOnlyList<Track> Waiting(FlowOrder.Result result) =>
        Model.Beats is null ? [] : [.. result.Unmeasured.Select(i => tracks[i]).Where(Model.Downloads.IsDownloaded)];

    /// <summary>Measures the downloaded ones from their files, one after the other, while the sheet is open.</summary>
    private async void Measure(IReadOnlyList<Track> songs)
    {
        if (_progress is not null || Model.Beats is not { } beats) return;
        _progress = new ProgressLine(Design.Look.Accent.Color);
        Write();
        for (var i = 0; i < songs.Count && !_gone.IsCancellationRequested; i++)
        {
            _progress.Value = (double)i / songs.Count;
            if (Model.Downloads.Store.Get(DownloadStore.SongId(songs[i])) is not { } saved) continue;
            try { await beats.InfoAsync(saved.PlayableTrack); }
            catch (Exception e) { Log.Info($"flow: a downloaded song couldn't be measured ({e.GetType().Name})"); }
        }
        _progress = null;
        if (!_gone.IsCancellationRequested) await ArrangeAsync();
    }

    private IReadOnlyList<Track> Ordered => [.. _result!.Order.Select(i => tracks[i])];

    private void Apply()
    {
        if (mix is not { } id || Model.Mixes.Get(id) is not { } now) return;
        var order = Ordered;
        Close();
        Model.Rearrange(id, order, L.F("“%@” is sorted for Flow now", now.Title), "waveform.path");
    }

    private void Save()
    {
        var made = Model.Mixes.Create(L.F("%@ (Flow)", title), Ordered);
        Close();
        Model.Open(new Pages.MixPage(made.Id));
    }
}
