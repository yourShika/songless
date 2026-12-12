using System.Collections.ObjectModel;
using System.ComponentModel;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Controls;

/// <summary>A song another device plays next.</summary>
public sealed partial class RemoteQueueRow : INotifyPropertyChanged
{
    internal RemoteQueueRow(H.Track track, string key, int? index, bool canRemove)
    {
        Track = track;
        Key = key;
        Index = index;
        CanRemove = canRemove && index is not null;
        Title = TitleNoise.Display(track.Title);
        Artist = string.Join(", ", track.Artists.Select(a => a.Name));
        Artwork = Uri.TryCreate(track.ArtworkUrl, UriKind.Absolute, out var art) ? art : null;
        DurationText = track.DurationMs is { } ms ? Format.Time(ms / 1000.0) : "";
    }

    internal H.Track Track { get; }
    /// <summary>The song and which one of its kind in the list: stays the same while the queue moves on.</summary>
    internal string Key { get; }
    /// <summary>The entry's place in the device's whole queue; null from an older app. Follows the queue.</summary>
    internal int? Index { get; set; }
    internal bool CanRemove { get; }

    /// <summary>The other device was asked to remove it; dimmed until its queue comes without it.</summary>
    internal bool IsGoing
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RowOpacity)));
        }
    }

    public double RowOpacity => IsGoing ? 0.4 : 1;
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Title { get; }
    public string Artist { get; }
    public Uri? Artwork { get; }
    public string DurationText { get; }
    public Visibility RemoveVisibility => CanRemove ? Visibility.Visible : Visibility.Collapsed;
    public string RemoveTip => Strings.T("Remove from Queue");
    public string RemoveName => $"{Strings.T("Remove from Queue")}: {Title}";
    public override string ToString() => Artist.Length > 0 ? $"{Title}, {Artist}" : Title;
}

/// <summary>Playing Next and Lyrics of the song another device plays (in <see cref="RemoteNowPlaying"/>).</summary>
public sealed partial class RemotePane : UserControl
{
    private readonly ObservableCollection<RemoteQueueRow> _rows = [];
    private readonly LyricsView _lyricsView;
    private (H.DeviceView Device, H.PlaybackState State)? _remote;
    private readonly H.PendingRemovals _going = new();
    private bool _shown;
    /// <summary>The tab last chosen, for the rest of this run. Playing Next first: lyrics are asked for only once wanted.</summary>
    private static bool _lyricsTab;

    internal RemoteLyrics Lyrics { get; } = new();

    public RemotePane()
    {
        InitializeComponent();
        QueueTab.Text = Strings.T("Playing Next");
        LyricsTab.Text = Strings.T("Lyrics");
        AutomationProperties.SetName(QueueList, Strings.T("Playing Next"));
        EmptyText.Text = Strings.T("Nothing comes after this song.");
        QueueList.ItemsSource = _rows;
        ListHelpers.AttachContextMenu(QueueList, item => item is RemoteQueueRow row ? Menu(row) : null);
        _lyricsView = new LyricsView(Lyrics) { Anchor = 0.35, FadesEdges = true, IdPrefix = "Remote" };
        LyricsHost.Children.Add(_lyricsView);
        Tabs.SelectedItem = _lyricsTab ? LyricsTab : QueueTab;
        Apply();
    }

    /// <summary>On screen: only then lyrics are looked up and followed.</summary>
    internal bool IsShown
    {
        get => _shown;
        set
        {
            _shown = value;
            Apply();
        }
    }

    /// <summary>The lines' size: "pane" or "large".</summary>
    internal void SetLyricsSize(string type) => _lyricsView.SetType(type);

    internal void ShowLyricsTab(bool lyrics) => Tabs.SelectedItem = lyrics ? LyricsTab : QueueTab;

    private void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        _lyricsTab = sender.SelectedItem == LyricsTab;
        Apply();
    }

    private void Apply()
    {
        QueueHost.Visibility = _lyricsTab ? Visibility.Collapsed : Visibility.Visible;
        LyricsHost.Visibility = _lyricsTab ? Visibility.Visible : Visibility.Collapsed;
        Lyrics.IsShown = _shown && _lyricsTab;
    }

    internal void Show((H.DeviceView Device, H.PlaybackState State)? remote)
    {
        if (_remote?.Device.Id != remote?.Device.Id) _going.Clear();
        _remote = remote;
        Lyrics.Show(remote);
        if (remote is not { } r)
        {
            _rows.Clear();
            return;
        }
        var canPlay = App.Services.Hub.Runs(r.Device, H.CommandKinds.PlayIndex);
        var canRemove = App.Services.Hub.Runs(r.Device, H.CommandKinds.QueueRemove);
        QueueList.IsItemClickEnabled = canPlay;
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var wanted = new List<(H.Track Track, string Key, int? Index)>();
        var queue = r.State.Queue;
        for (var i = (queue?.Index ?? 0) + 1; i < (queue?.Tracks.Count ?? 0); i++)
        {
            var song = HubTracks.Key(queue!.Tracks[i]);
            var nth = seen[song] = seen.GetValueOrDefault(song) + 1;
            wanted.Add((queue.Tracks[i], $"{song}#{nth}", queue.Start + i));
        }
        ListSync.Apply(_rows, wanted, row => row.Key, item => item.Key,
            (row, item) => row.CanRemove == (canRemove && item.Index is not null) && row.Track.Title == item.Track.Title,
            (item, _) => new RemoteQueueRow(item.Track, item.Key, item.Index, canRemove));
        _going.Update([.. wanted.Select(item => HubTracks.Key(item.Track))]);
        for (var i = 0; i < _rows.Count; i++)
        {
            _rows[i].Index = wanted[i].Index;
            _rows[i].IsGoing = _going.Contains(_rows[i].Key);
        }
        var more = queue is { Start: { } start, Total: { } total } ? total - start - queue.Tracks.Count : 0;
        MoreText.Text = more > 0 ? Strings.F("and {0} more", more) : "";
        MoreText.Visibility = more > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Queue_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is RemoteQueueRow row) Play(row);
    }

    private void Play(RemoteQueueRow row) => _ = SendAsync(row, H.CommandKinds.PlayIndex);

    /// <summary>Once per entry: a second click would take the next copy of the song.</summary>
    private async void Remove(RemoteQueueRow row)
    {
        if (!_going.Add(row.Key, HubTracks.Key(row.Track), _rows.Select(r => HubTracks.Key(r.Track)))) return;
        row.IsGoing = true;
        if (await SendAsync(row, H.CommandKinds.QueueRemove))
        {
            // The queue without it usually comes first. If it doesn't, the button works again.
            if (!_going.Contains(row.Key)) return;
            await Task.Delay(TimeSpan.FromSeconds(3));
        }
        _going.Drop(row.Key);
        row.IsGoing = false;
    }

    private async Task<bool> SendAsync(RemoteQueueRow row, string kind)
    {
        if (row.IsGoing && kind == H.CommandKinds.PlayIndex) return false;
        if (_remote is not { } r || row.Index is not { } index || !App.Services.Hub.Runs(r.Device, kind)) return false;
        return await App.Services.Hub.AskAsync(r.Device, new H.HubCommand { Kind = kind, Index = index, Track = row.Track });
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is RemoteQueueRow row) Remove(row);
    }

    private void Queue_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key is not (Windows.System.VirtualKey.Delete or Windows.System.VirtualKey.Back)) return;
        // The row the arrows went to; a row isn't selected by moving to it here.
        var row = QueueList.SelectedItem as RemoteQueueRow
            ?? (e.OriginalSource as ListViewItem)?.Content as RemoteQueueRow;
        if (row is not { CanRemove: true }) return;
        Remove(row);
        e.Handled = true;
    }

    /// <summary>The song's usual menu; Play plays this entry there, and it can leave the queue there.</summary>
    private MenuFlyout? Menu(RemoteQueueRow row)
    {
        if (HubTracks.FromHub(row.Track) is not { } track) return null;
        var canPlay = _remote is { } r && row.Index is not null && App.Services.Hub.Runs(r.Device, H.CommandKinds.PlayIndex);
        var menu = MediaMenus.ForTrack(track);
        menu.Opening += (_, _) =>
        {
            if (_remote is not { } remote) return;
            if (row.CanRemove)
            {
                var remove = new MenuFlyoutItem { Text = Strings.F("Remove from the queue on {0}", remote.Device.Name), Icon = new FontIcon { Glyph = MediaMenus.RemoveGlyph } };
                AutomationProperties.SetAutomationId(remove, "MenuRemoveFromRemoteQueue");
                remove.Click += (_, _) => Remove(row);
                menu.Items.Insert(0, remove);
            }
            if (canPlay)
            {
                var play = new MenuFlyoutItem { Text = Strings.F("Play on {0}", remote.Device.Name), Icon = new FontIcon { Glyph = MediaMenus.PlayGlyph } };
                AutomationProperties.SetAutomationId(play, "MenuPlayRemote");
                play.Click += (_, _) => Play(row);
                menu.Items.Insert(0, play);
            }
            if (canPlay || row.CanRemove) menu.Items.Insert(canPlay && row.CanRemove ? 2 : 1, new MenuFlyoutSeparator());
        };
        return menu;
    }
}
