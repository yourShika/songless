using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using static OpenMusic.App.Pages.PageParts;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Sort for Flow (iOS: FlowOrderView.swift): the playlist in an order in which one song goes over into the next
/// well, to look at before it is used. Nothing is fetched for it; what isn't measured is said, and downloaded songs are
/// measured when the listener asks.</summary>
public sealed partial class FlowOrderPage : Page
{
    /// <param name="Mix">The Songless playlist to put in order; null: a service's playlist or a smart one, whose order can only
    /// go into a new playlist.</param>
    public sealed record Input(string Title, IReadOnlyList<Track> Tracks, Guid? Mix);

    private sealed record Line(int Number, Track Track, FlowInfo? Info, int From);

    private Input _input = new("", [], null);
    private FlowOrder.Result? _result;
    private IReadOnlyList<FlowInfo?> _infos = [];
    private int _asked;
    private CancellationTokenSource? _measuring;

    private readonly TextBlock _title = Title("");
    private readonly ToggleSwitch _keep = new() { Header = T("Keep the First Song"), OnContent = T("On"), OffContent = T("Off"), IsOn = true };
    private readonly TextBlock _summary = new() { Style = Style("BodyStrongTextBlockStyle"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 0) };
    private readonly TextBlock _note = Secondary("");
    private readonly Button _measure;
    private readonly ProgressBar _progress = new() { Width = 160, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly Button _apply = new() { Style = Style("AccentButtonStyle"), MinWidth = 140, Content = T("Use This Order") };
    private readonly Button _save = new() { Content = T("Save as New Playlist") };
    private readonly ListView _list;

    public FlowOrderPage()
    {
        InitializeComponent();
        _measure = SongRows.Button("\uE9D9", T("Measure Downloaded Songs"), "FlowOrderMeasure", Measure);
        var header = new StackPanel();
        header.Children.Add(_title);
        var intro = Secondary(T("Songs whose tempo and energy go together stand next to each other, as far as Songless knows them."));
        intro.Margin = new Thickness(0, 4, 0, 16);
        header.Children.Add(intro);
        AutomationProperties.SetAutomationId(_keep, "FlowOrderKeepStart");
        _keep.Toggled += (_, _) => _ = ArrangeAsync();
        header.Children.Add(_keep);
        AutomationProperties.SetLiveSetting(_summary, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_summary, "FlowOrderSummary");
        header.Children.Add(_summary);
        _note.Margin = new Thickness(0, 4, 0, 8);
        header.Children.Add(_note);
        header.Children.Add(new FlowPanel { Spacing = 12, LineSpacing = 8, Children = { _measure, _progress } });
        header.Children.Add(Section(T("New Order")));
        _list = SongRows.Make(T("New Order"), "FlowOrderSongs", Array.Empty<Line>(), header, item => item is Line line ? Row(line) : null);
        AutomationProperties.SetAutomationId(_apply, "FlowOrderApply");
        AutomationProperties.SetAutomationId(_save, "FlowOrderSave");
        _apply.Click += (_, _) => Apply();
        _save.Click += (_, _) => Save();
        var cancel = new Button { Content = T("Cancel") };
        cancel.Click += (_, _) => Leave();
        Content = SongRows.WithBar(_list, _apply, _save, cancel);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is not Input input) return;
        _input = input;
        _title.Text = F("Sort “{0}” for Flow", input.Title);
        _apply.Visibility = input.Mix is null ? Visibility.Collapsed : Visibility.Visible;
        if (input.Mix is null) _save.Style = Style("AccentButtonStyle");
        _ = ArrangeAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => _measuring?.Cancel();

    private async Task ArrangeAsync()
    {
        var asked = ++_asked;
        var (tracks, keep, analyzer) = (_input.Tracks, _keep.IsOn, App.Services.FlowAnalyzer);
        var (plays, downloads) = (App.Services.PlayLog.Plays.ToList(), DownloadCenter.Shared.Store.All);
        var (infos, result) = await Task.Run(() =>
        {
            var copies = SongBeats.Copies(plays, downloads);
            var found = tracks.Select(t => SongBeats.Of(t.Id, analyzer, copies)).ToList();
            return (found, FlowOrder.Arrange([.. tracks.Select((t, i) => FlowOrder.Song.Of(t.Artists.FirstOrDefault()?.Name ?? "", found[i]))], keep));
        });
        if (asked != _asked) return;
        (_infos, _result) = (infos, result);
        _list.ItemsSource = result.Order.Select((place, i) => new Line(i + 1, tracks[place], infos[place], place + 1)).ToList();
        Describe();
    }

    private IReadOnlyList<Track> Measurable => [.. (_result?.Unmeasured ?? []).Select(i => _input.Tracks[i]).Where(DownloadCenter.Shared.IsDownloaded)];

    private void Describe()
    {
        if (_result is not { } result) return;
        var measured = _input.Tracks.Count - result.Unmeasured.Count;
        _summary.Text = measured < 2 ? T("Songless hasn't measured enough of these songs yet.")
            : result.IsSame ? F("{0} of {1} transitions on the beat. There is no better order.", result.Before, result.Transitions)
            : F("{0} of {1} transitions on the beat, instead of {2}.", result.After, result.Transitions, result.Before);
        var downloaded = Measurable.Count;
        var notes = new List<string>();
        if (result.Unmeasured.Count > 0)
        {
            notes.Add(result.Unmeasured.Count == 1 ? T("1 song isn't measured yet and stands at the end.") : F("{0} songs aren't measured yet and stand at the end.", result.Unmeasured.Count));
            notes.Add(downloaded == 0 ? T("That happens when they play with Flow or are downloaded.")
                : downloaded == 1 ? T("1 of them is downloaded and can be measured now, without the internet.") : F("{0} of them are downloaded and can be measured now, without the internet.", downloaded));
        }
        _note.Text = string.Join(" ", notes);
        _note.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _measure.Visibility = downloaded > 0 && _measuring is null ? Visibility.Visible : Visibility.Collapsed;
        _apply.IsEnabled = !result.IsSame;
        _save.IsEnabled = _input.Tracks.Count > 0;
    }

    /// <summary>Measures the downloaded ones from their files, one after the other.</summary>
    private async void Measure()
    {
        var songs = Measurable;
        if (songs.Count == 0 || _measuring is not null) return;
        using var stop = _measuring = new CancellationTokenSource();
        _measure.Visibility = Visibility.Collapsed;
        _progress.Visibility = Visibility.Visible;
        _progress.Maximum = songs.Count;
        AutomationProperties.SetName(_progress, T("Measure Downloaded Songs"));
        for (var i = 0; i < songs.Count && !stop.IsCancellationRequested; i++)
        {
            _progress.Value = i;
            if (DownloadCenter.Shared.Store.Get(DownloadStore.SongId(songs[i])) is { } saved) await App.Services.FlowAnalyzer.InfoAsync(saved.PlayableTrack);
        }
        _measuring = null;
        if (stop.IsCancellationRequested) return;
        _progress.Visibility = Visibility.Collapsed;
        await ArrangeAsync();
    }

    private static Grid Row(Line line)
    {
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(ConvertParts.SongLine(line.Track, null, null));
        var tempo = new TextBlock
        {
            Text = line.Info is null ? T("not measured") : line.Info.Tempo is { } t
                ? F("{0} BPM", t.End is { } end ? $"{Whole(t.Start)} → {Whole(end)}" : Whole(t.Start)) : T("no steady beat"),
            Style = Style("OpenMusicSecondaryCaptionStyle"), VerticalAlignment = VerticalAlignment.Center,
        };
        var number = new TextBlock { Text = line.Number.ToString(CultureInfo.CurrentCulture), Style = Style("OpenMusicSecondaryCaptionStyle"), Width = 36, VerticalAlignment = VerticalAlignment.Center };
        var front = new StackPanel { Orientation = Orientation.Horizontal, Children = { number, ConvertParts.Cover(line.Track, 40) } };
        return ConvertParts.Row(front, texts, tempo);
    }

    private static string Whole(double bpm) => Math.Round(bpm).ToString(CultureInfo.CurrentCulture);

    private IReadOnlyList<Track> Ordered => [.. _result!.Order.Select(i => _input.Tracks[i])];

    internal void Apply()
    {
        if (_result is null || _input.Mix is not { } id || App.Services.Mixes.Get(id) is not { } mix) return;
        MediaMenus.Rearrange(mix, Ordered, T("Sort for Flow"), F("“{0}” is sorted for Flow now", mix.Title));
        Leave();
    }

    internal void Save()
    {
        if (_result is null) return;
        var mix = App.Services.Mixes.Create(F("{0} (Flow)", _input.Title), Ordered);
        ShellPage.Current.Navigate("mix", mix.Id.ToString());
    }

    private void Leave()
    {
        if (Frame.CanGoBack) Frame.GoBack();
        else ShellPage.Current.Navigate("library");
    }
}
