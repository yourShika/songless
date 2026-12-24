using OpenMusic.Core;
using OpenMusic.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenMusic.App.Services;

namespace OpenMusic.App.Controls;

public enum SidePaneTab { Lyrics, UpNext }

public sealed partial class SidePane : UserControl
{
    private SidePaneTab _tab = SidePaneTab.Lyrics;
    private bool _isOverlay;

    public PlayerViewModel Player { get; } = App.Services.PlayerViewModel;

    public event Action? CloseRequested;

    /// <summary>The listener switched tabs (not when <see cref="Tab"/> is set from outside).</summary>
    public event Action<SidePaneTab>? TabChanged;

    public SidePane()
    {
        InitializeComponent();
        OpenMusic.App.Services.Strings.Localize(this);
        LyricsTab.Text = Strings.T("Lyrics");
        UpNextTab.Text = Strings.T("Playing Next");
        QueueTitle.Text = Strings.T("Playing Next");
        var close = Strings.T("Close");
        ToolTipService.SetToolTip(CloseButton, Services.Shortcuts.Tip(close, "close"));
        AutomationProperties.SetName(CloseButton, close);
        NowPlayingHeader.Text = Strings.T("Now Playing");
        ClearButton.Content = Strings.T("Clear");
        ShowMoreButton.Content = Strings.T("Show More");
        ToolTipService.SetToolTip(ClearButton, Strings.T("Clear Queue"));
        AutomationProperties.SetName(UpNextList, Strings.T("Playing Next"));
        ShowEmptyText();
        AutoplayTitle.Text = Strings.T("Autoplay");
        AutoplayNote.Text = Strings.T("Keep playing similar songs");
        AutomationProperties.SetName(AutoplaySwitch, Strings.T("Autoplay"));
        HistoryHeader.Text = Strings.T("Played Before");
        AutomationProperties.SetName(BeforeList, Strings.T("Played Before"));
        AutomationProperties.SetName(HistoryList, Strings.T("Played Before"));
        InitEarlierQueues();
        Tabs.SelectedItem = LyricsTab;
        ListHelpers.AttachContextMenu(UpNextList, item => item is QueueRow row ? UpNextMenu(row) : null);
        // The songs played, above the current one in the one list: their menu too (Play goes back to the song).
        ListHelpers.AttachContextMenu(BeforeList, item => item is QueueRow row ? PlayedMenu(row) : null);
        ListHelpers.AttachContextMenu(HistoryList, item => item is QueueRow row ? Services.MediaMenus.ForTrack(row.Entry.Track) : null);
        // Songs dragged from a list go to the end of the queue (the list's own rows reorder as before).
        UpNextPanel.AllowDrop = true;
        UpNextPanel.AddHandler(DragOverEvent, new DragEventHandler((_, e) =>
        {
            if (TrackList.Dragged is null) return;
            e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
            e.DragUIOverride.Caption = Strings.T("Add to Queue");
        }), true);
        UpNextPanel.AddHandler(DropEvent, new DragEventHandler((_, e) =>
        {
            if (TrackList.Dragged is not { Count: > 0 } tracks) return;
            Services.MediaMenus.AddToQueue(tracks, tracks.Count == 1 ? tracks[0].DisplayTitle : Strings.F("{0} songs", tracks.Count));
            e.Handled = true;
        }), true);
        var player = App.Services.Player;
        Loaded += (_, _) =>
        {
            _settingAutoplay = true;
            AutoplaySwitch.IsOn = player.Autoplay;
            _settingAutoplay = false;
            player.PropertyChanged += Player_PropertyChanged;
            Player.PropertyChanged += ViewModel_PropertyChanged;
            PlaceHeading();
            ShowEmptyText();
            ScrollToCurrent();
        };
        Unloaded += (_, _) =>
        {
            player.PropertyChanged -= Player_PropertyChanged;
            Player.PropertyChanged -= ViewModel_PropertyChanged;
        };
    }

    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ViewModels.PlayerViewModel.OneList) or nameof(ViewModels.PlayerViewModel.HasTrack)) PlaceHeading();
        if (e.PropertyName is nameof(ViewModels.PlayerViewModel.CurrentUid)) ScrollToCurrent();
        if (e.PropertyName is nameof(ViewModels.PlayerViewModel.RepeatsPlaylist)) ShowEmptyText();
    }

    private void ShowEmptyText() => EmptyText.Text = Strings.T(Player.RepeatsPlaylist
        ? "The playlist starts over after this song." : "Nothing queued. Autoplay adds similar songs when the queue runs out.");

    /// <summary>One list: the current song near the top, a few before it above in view and the rest in reach by
    /// scrolling back. When the pane opens and when another song plays; a queue that only changed stays where it is.</summary>
    private void ScrollToCurrent()
    {
        if (!Player.OneList || UpNextPanel.Visibility != Visibility.Visible) return;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (NowPlayingRow.TransformToVisual(QueueStack).TransformPoint(default) is var at)
                UpNextPanel.ChangeView(null, Math.Max(0, at.Y - 52 * Math.Min(Player.Before.Count, 3) - 8), null, disableAnimation: true);
        });
    }

    /// <summary>One list: the heading with its buttons goes on top and Now Playing's own heading away, so the played
    /// songs, the current one and the next ones read as one list. Otherwise as before: Now Playing, then Playing Next.</summary>
    private void PlaceHeading()
    {
        var one = Player.OneList;
        NowPlayingHeader.Visibility = one || !Player.HasTrack ? Visibility.Collapsed : Visibility.Visible;
        BeforeList.Visibility = one ? Visibility.Visible : Visibility.Collapsed;
        // One list: above the scrolling songs, so its buttons are there whichever song plays (win-8).
        ShowFixedHeading();
        var at = QueueStack.Children.IndexOf(QueueHeading);
        if (one)
        {
            if (at < 0) return;
            QueueStack.Children.RemoveAt(at);
            FixedHeading.Child = QueueHeading;
            QueueHeading.Margin = new Thickness(12, 8, 4, 4);
            return;
        }
        if (at >= 0 && at == QueueStack.Children.IndexOf(UpNextList) - 1) return;
        if (at >= 0) QueueStack.Children.RemoveAt(at);
        FixedHeading.Child = null;
        QueueStack.Children.Insert(QueueStack.Children.IndexOf(UpNextList), QueueHeading);
        QueueHeading.Margin = new Thickness(12, 16, 4, 4);
    }

    private void ShowFixedHeading() =>
        FixedHeading.Visibility = Player.OneList && _tab == SidePaneTab.UpNext ? Visibility.Visible : Visibility.Collapsed;

    private bool _settingAutoplay;

    private void Player_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(OpenMusic.Core.PlayerController.Autoplay)) return;
        _settingAutoplay = true;
        AutoplaySwitch.IsOn = App.Services.Player.Autoplay;
        _settingAutoplay = false;
    }

    private void AutoplaySwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_settingAutoplay) App.Services.Player.Autoplay = AutoplaySwitch.IsOn;
    }

    /// <summary>The Now Playing row's mark: a speaker while playing, a play mark while paused (as in song lists).</summary>
    public static string Indicator(bool playing) => playing ? "\uE995" : "\uE768";

    private int _dragFrom = -1;

    private void UpNextList_DragItemsStarting(object sender, DragItemsStartingEventArgs e) =>
        _dragFrom = e.Items.FirstOrDefault() is QueueRow row ? Player.UpNext.IndexOf(row) : -1;

    /// <summary>The list moved the row in its collection; move the entry in the queue the same way (SwiftUI onMove
    /// semantics: before the entry that was at the destination).</summary>
    private void UpNextList_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        if (_dragFrom < 0 || args.DropResult != Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move || args.Items.FirstOrDefault() is not QueueRow row) return;
        var to = Player.UpNext.IndexOf(row);
        var from = _dragFrom;
        _dragFrom = -1;
        if (to < 0 || to == from) return;
        Player.Player.MoveUpNext([from], to > from ? to + 1 : to);
    }

    private void UpNextList_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key is not (Windows.System.VirtualKey.Delete or Windows.System.VirtualKey.Back) || UpNextList.SelectedItem is not QueueRow row) return;
        Remove(row);
        e.Handled = true;
    }

    private void Remove(QueueRow row)
    {
        Player.Player.RemoveUpNext([row.Entry.Uid], App.Services.Undo);
        App.MainWindow?.Shell.ShowNotice(Strings.F("Removed “{0}” from the queue", row.Title), InfoBarSeverity.Informational,
            Strings.T("Undo"), () => ShellPage.Current.Undo());
    }

    /// <summary>A song still to come moved to the front of what follows.</summary>
    private void MoveToFront(QueueRow row)
    {
        var upNext = Player.Player.UpNext;
        for (var i = 0; i < upNext.Count; i++)
        {
            if (upNext[i].Uid != row.Entry.Uid) continue;
            if (i > 0) Player.Player.MoveUpNext([i], 0);
            return;
        }
    }

    /// <summary>A played song's usual menu, its Play going back to it in the queue.</summary>
    private MenuFlyout PlayedMenu(QueueRow row)
    {
        var menu = Services.MediaMenus.ForTrack(row.Entry.Track);
        menu.Opening += (_, _) =>
        {
            if (menu.Items.FirstOrDefault() is not MenuFlyoutItem) return;
            menu.Items.RemoveAt(0);
            var jump = new MenuFlyoutItem { Text = Strings.T("Play"), Icon = new FontIcon { Glyph = "\uE768" } };
            jump.Click += (_, _) => Player.Play(row);
            menu.Items.Insert(0, jump);
        };
        return menu;
    }

    /// <summary>The song's usual menu, with Remove from Up Next after its play actions.</summary>
#if DEBUG
    /// <summary>Self-test: the menu of the queue's row <paramref name="index"/>, as a right click opens it.</summary>
    internal void TestMenu(int index)
    {
        if (UpNextList.ContainerFromIndex(index) is FrameworkElement at && UpNextList.Items[index] is QueueRow row) ListHelpers.ShowMenu(UpNextMenu(row), at, null);
    }
#endif

    private MenuFlyout UpNextMenu(QueueRow row)
    {
        var menu = Services.MediaMenus.ForTrack(row.Entry.Track);
        menu.Opening += (_, _) =>
        {
            // Runs after the menu filled itself: Play jumps to this entry instead of starting a new queue.
            if (menu.Items.FirstOrDefault() is MenuFlyoutItem play)
            {
                menu.Items.RemoveAt(0);
                var jump = new MenuFlyoutItem { Text = Strings.T("Play"), Icon = new FontIcon { Glyph = "\uE768" } };
                jump.Click += (_, _) => Player.Play(row);
                menu.Items.Insert(0, jump);
            }
            // Already in the queue: Play Next moves it up front instead of adding it once more, Add to Queue goes.
            foreach (var item in menu.Items.OfType<MenuFlyoutItem>().ToList())
            {
                switch (Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(item))
                {
                    case "MenuPlayNext":
                        var next = new MenuFlyoutItem { Text = item.Text, Icon = item.Icon is FontIcon icon ? new FontIcon { Glyph = icon.Glyph } : null };
                        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(next, "MenuPlayNext");
                        next.Click += (_, _) => MoveToFront(row);
                        menu.Items[menu.Items.IndexOf(item)] = next;
                        break;
                    case "MenuAddToQueue":
                        menu.Items.Remove(item);
                        break;
                }
            }
            var remove = new MenuFlyoutItem { Text = Strings.T("Remove from Queue"), Icon = new FontIcon { Glyph = MediaMenus.RemoveGlyph } };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(remove, "MenuRemoveFromQueue");
            remove.Click += (_, _) => Remove(row);
            menu.Items.Insert(Math.Min(3, menu.Items.Count), remove);
            // It can't play and has no copy: another recording, if the listener wants one.
            // (A file of the listener's has Change Match in its menu.)
            if (!row.IsSkipped || (row.Entry.PlaysFor ?? row.Entry.Track).IsOwn) return;
            var version = new MenuFlyoutItem { Text = Strings.T("Choose Another Version"), Icon = new FontIcon { Glyph = MediaMenus.VersionsGlyph } };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(version, "MenuChooseVersion");
            version.Click += (_, _) => ShellPage.Current.ChooseVersion(row.Entry.PlaysFor ?? row.Entry.Track, UpNextList.ContainerFromItem(row) as FrameworkElement);
            menu.Items.Insert(1, version);
        };
        return menu;
    }

    /// <summary>Save Queue as Playlist (iOS): the whole list as it shows (the songs played, the current one and what
    /// follows; Autoplay's songs only when there is nothing else) becomes a Songless playlist, named
    /// after what's playing ("Chill Mix Queue") or the day ("Queue of 11 Dec").</summary>
    private void SaveQueue_Click(object sender, RoutedEventArgs e)
    {
        var player = App.Services.Player;
        var tracks = player.Queue.Where(entry => !entry.IsAutoplay).Select(entry => entry.Track).ToList();
        if (tracks.Count == 0)
        {
            if (player.Current is { } current) tracks.Add(current);
            tracks.AddRange(player.UpNext.Select(entry => entry.Track));
        }
        if (tracks.Count == 0)
        {
            ShellPage.Current.ShowNotice(Strings.T("Nothing is playing."), InfoBarSeverity.Informational);
            return;
        }
        var title = OpenMusic.Core.Library.MixSharing.QueueTitle(player.CurrentContext, DateTimeOffset.Now,
            name => Strings.F("{0} Queue", name),
            date => Strings.F("Queue of {0}", OpenMusic.Core.Support.RegionFormats.ShortDay(date.DateTime)));
        var mix = App.Services.Mixes.Create(title, tracks);
        ShellPage.Current.ShowNotice(Strings.F("Saved as {0}", mix.Title), InfoBarSeverity.Success, Strings.T("Show"),
            () => ShellPage.Current.Navigate("mix", mix.Id.ToString()));
    }

    private void ShowMore_Click(object sender, RoutedEventArgs e) => Player.ShowMoreUpNext();

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        // The list is one group, as on the iPhone: Autoplay's songs go too.
        Player.Player.ClearUpNext(App.Services.Undo, includingAutoplay: true);
        App.MainWindow?.Shell.ShowNotice(Strings.T("Queue cleared"), InfoBarSeverity.Informational, Strings.T("Undo"), () => ShellPage.Current.Undo());
    }

    public SidePaneTab Tab
    {
        get => _tab;
        set
        {
            _tab = value;
            Tabs.SelectedItem = value == SidePaneTab.Lyrics ? LyricsTab : UpNextTab;
            Apply();
        }
    }

    /// <summary>Beside Now Playing, which shows the lyrics itself: the queue alone, without tabs.</summary>
    public bool QueueOnly
    {
        get => Tabs.Visibility == Visibility.Collapsed;
        set
        {
            if (value == QueueOnly) return;
            Tabs.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            QueueTitle.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            if (value && _tab == SidePaneTab.Lyrics) Tab = SidePaneTab.UpNext;
        }
    }

    /// <summary>In full screen: straight on the song's colors, without a background, an edge or
    /// a title of its own (full screen has the button that shows and hides it).</summary>
    public bool IsFlat
    {
        set
        {
            if (!value) return;
            PaneRoot.Background = null;
            PaneRoot.BorderThickness = default;
            QueueTitle.Visibility = CloseButton.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Over the content (narrow windows): opaque, with a shadow.</summary>
    public bool IsOverlay
    {
        get => _isOverlay;
        set
        {
            _isOverlay = value;
            OverlayBackground.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            PaneRoot.Translation = value ? new System.Numerics.Vector3(0, 0, 32) : default;
            PaneRoot.Shadow = value ? new ThemeShadow() : null;
        }
    }

    /// <summary>The edge that changes the pane's width, over its left side.</summary>
    internal void AddGrip(PaneGrip grip)
    {
        Grid.SetRowSpan(grip, 3);
        PaneRoot.Children.Add(grip);
    }

    public static Visibility EmptyVisibility(int count) => count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility CountVisibility(int count) => count > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Played Before (the listening history) only beside a split queue; one list shows the queue's songs itself.</summary>
    public static Visibility HistoryVisibility(int count, bool oneList) => count > 0 && !oneList ? Visibility.Visible : Visibility.Collapsed;

    private void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var tab = sender.SelectedItem == UpNextTab ? SidePaneTab.UpNext : SidePaneTab.Lyrics;
        var changed = tab != _tab;
        _tab = tab;
        Apply();
        if (changed) TabChanged?.Invoke(tab);
    }

    private void Apply()
    {
        Lyrics.Visibility = _tab == SidePaneTab.Lyrics ? Visibility.Visible : Visibility.Collapsed;
        UpNextPanel.Visibility = _tab == SidePaneTab.UpNext ? Visibility.Visible : Visibility.Collapsed;
        ShowFixedHeading();
        if (_tab == SidePaneTab.UpNext) ScrollToCurrent();
        if (_tab == SidePaneTab.Lyrics) DispatcherQueue.TryEnqueue(() => Lyrics.ScrollTo(Player.CurrentLyricIndex, animate: false));
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private void UpNextList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is QueueRow row) Player.Play(row);
    }

    private void Flow_Click(object sender, RoutedEventArgs e) => FlowMarker.Edit();

    private void History_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is QueueRow row) Player.PlayFromHistory(row);
    }
}
