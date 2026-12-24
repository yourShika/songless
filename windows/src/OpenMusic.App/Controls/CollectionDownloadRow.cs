using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Controls;

/// <summary>
/// An album's or playlist's downloads, under its buttons (iOS <c>CollectionDownloadRow</c>): "Download" or "Download the
/// Rest", "Downloading: 3 of 12", "12 of 20 on this PC", "Downloaded", with Remove Downloads and the Keep Downloaded
/// switch beside it, and which of them Smart Downloads saved. Follows the download center by itself while it's on screen.
/// </summary>
public sealed class CollectionDownloadRow : StackPanel
{
    private readonly KeptCollection _collection;
    private readonly Func<IReadOnlyList<Track>> _shown;
    private readonly Func<Task<IReadOnlyList<Track>?>> _all;
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, Style = Ui.Style("OpenMusicSecondaryCaptionStyle") };
    private readonly HyperlinkButton _download = new() { Padding = new Thickness(6, 2, 6, 2) };
    private readonly HyperlinkButton _remove = new() { Padding = new Thickness(6, 2, 6, 2) };
    private readonly TextBlock _keepLabel;
    private readonly ToggleSwitch _keep = new() { OnContent = "", OffContent = "", MinWidth = 0 };
    /// <summary>Songs Smart Downloads saved and may take away again.</summary>
    private readonly StackPanel _smart = new() { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly TextBlock _smartText = new() { VerticalAlignment = VerticalAlignment.Center, Style = Ui.Style("OpenMusicSecondaryCaptionStyle") };
    private bool _updating;

    /// <param name="shown">The songs the page shows now (for the counts).</param>
    /// <param name="all">Every song, loading the rest of a long playlist (for Download and Keep Downloaded).</param>
    public CollectionDownloadRow(KeptCollection collection, Func<IReadOnlyList<Track>> shown, Func<Task<IReadOnlyList<Track>?>> all)
    {
        _collection = collection;
        _shown = shown;
        _all = all;
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        Margin = new Thickness(0, 8, 0, 0);
        AutomationProperties.SetAutomationId(this, "CollectionDownloads");
        var icon = new FontIcon { Glyph = MediaMenus.DownloadGlyph, FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        _download.Content = "";
        AutomationProperties.SetAutomationId(_download, "CollectionDownload");
        AutomationProperties.SetAutomationId(_remove, "CollectionRemoveDownloads");
        AutomationProperties.SetAutomationId(_keep, "CollectionKeepDownloaded");
        _remove.Content = Strings.T("Remove Downloads");
        // An album gets no new songs: there the switch keeps the whole album on this PC.
        var album = collection.Kind == "album";
        var keep = album ? Strings.T("Keep Offline") : Strings.T("Keep Downloaded");
        _keepLabel = new TextBlock { Text = keep, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        AutomationProperties.SetName(_keep, keep);
        ToolTipService.SetToolTip(_keep, album ? Strings.T("The whole album stays on this PC.")
            : DownloadCenter.Shared.IsSmartPlaylist(collection) ? Strings.T("Its songs are saved as smart downloads: one every few minutes, up to their limit.")
            : Strings.T("New songs download by themselves."));
        line.Children.Add(icon);
        line.Children.Add(_status);
        line.Children.Add(_download);
        line.Children.Add(_remove);
        line.Children.Add(_keepLabel);
        line.Children.Add(_keep);
        var keepSmart = new HyperlinkButton { Content = Strings.T("Keep Download"), Padding = new Thickness(6, 2, 6, 2) };
        AutomationProperties.SetAutomationId(keepSmart, "CollectionKeepSmart");
        _smart.Children.Add(_smartText);
        _smart.Children.Add(keepSmart);
        Children.Add(line);
        Children.Add(_smart);
        keepSmart.Click += (_, _) =>
        {
            var center = DownloadCenter.Shared;
            center.Smart.Keep(_shown().Where(center.Smart.IsSmart).ToList());
        };
        _download.Click += async (_, _) =>
        {
            if (await _all() is { Count: > 0 } tracks) DownloadCenter.Shared.Download(tracks, _collection.Title);
        };
        _remove.Click += async (_, _) =>
        {
            var center = DownloadCenter.Shared;
            await center.RemoveCollectionAsync(_collection.Title, _shown(), center.IsKept(_collection) ? _collection : null);
            Update();
        };
        _keep.Toggled += async (_, _) =>
        {
            if (_updating) return;
            var center = DownloadCenter.Shared;
            if (!_keep.IsOn) center.StopKeeping(_collection);
            else if (await _all() is { } tracks) center.Keep(_collection, tracks);
            else _keep.IsOn = false;
            Update();
        };
        void Changed() => DispatcherQueue.TryEnqueue(Update);
        Loaded += (_, _) =>
        {
            DownloadCenter.Shared.Changed += Changed;
            Update();
        };
        Unloaded += (_, _) => DownloadCenter.Shared.Changed -= Changed;
    }

    public void Update()
    {
        var center = DownloadCenter.Shared;
        var tracks = CollectionDownloads.Downloadable(_shown()).Where(t => t.IsPlayable).ToList();
        var state = center.StateOf(tracks);
        Visibility = tracks.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _status.Text = state switch
        {
            { IsDownloading: true } => Strings.F("Downloading: {0} of {1}", state.Done, state.Total),
            { IsComplete: true } => Strings.T("Downloaded"),
            { Done: > 0 } => Strings.F("{0} of {1} on this PC", state.Done, state.Total),
            _ => "",
        };
        _status.Visibility = _status.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _download.Content = state.Done > 0 ? Strings.T("Download the Rest") : Strings.T("Download");
        _download.Visibility = !state.IsComplete && !state.IsDownloading ? Visibility.Visible : Visibility.Collapsed;
        _remove.Visibility = state.Done > 0 ? Visibility.Visible : Visibility.Collapsed;
        var smart = tracks.Count(center.Smart.IsSmart);
        _smartText.Text = smart == 1 ? Strings.T("1 song is a smart download and may be removed again")
            : Strings.F("{0} songs are smart downloads and may be removed again", smart);
        _smart.Visibility = smart > 0 ? Visibility.Visible : Visibility.Collapsed;
        _updating = true;
        _keep.IsOn = center.IsKept(_collection);
        _keep.Visibility = _keepLabel.Visibility = center.IsKept(_collection) || center.CanStayDownloaded(_collection) ? Visibility.Visible : Visibility.Collapsed;
        _updating = false;
    }
}
