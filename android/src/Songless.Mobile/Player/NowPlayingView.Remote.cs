using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenMusic.Core;
using Songless.Mobile.Devices;
using H = Songless.Hub.Protocol;

namespace Songless.Mobile.PlayerViews;

/// <summary>Now Playing for another device (RemoteNowPlayingView in HubPlayerViews.swift): its song, cover and place from
/// what it publishes, with controls that send it commands. Shuffle, repeat, the heart and the queue's buttons show only for
/// a device that runs them.</summary>
public sealed partial class NowPlayingView
{
    /// <summary>The device the view was built for; null for this phone's own player.</summary>
    private string? _remoteDevice;
    private RemoteClock _clock = null!;

    private HubService Hub => _model.Hub;
    private bool IsRemote => Hub.Remote is not null;
    private Artwork? ShownArtwork => Hub.Remote is { } remote ? HubTracks.ArtworkOf(remote.Track) : _player.Current?.Artwork;

    private void FollowHub()
    {
        _clock = new RemoteClock(Hub);
        string? cover = null;
        Hub.Changed += () =>
        {
            var remote = Hub.Remote;
            if (IsShown && remote is null && _player.Current is null) { Show(false); return; }
            if ((remote?.Track.ArtworkUrl ?? "") != (cover ?? "")) { cover = remote?.Track.ArtworkUrl; _mesh.Show(ShownArtwork); }
            if (!_built || remote?.Device.Id == _remoteDevice) return;
            // The music moved: the player of where it is now, in the same place.
            Build();
            _mesh.Show(ShownArtwork);
            WatchRemote();
            if (IsShown) Platform.Current.AllowLandscape(remote is null);
        };
    }

    /// <summary>While its player is open a device stays, also paused.</summary>
    private void WatchRemote()
    {
        if (IsShown) Hub.Watch(Hub.Remote?.Device.Id);
        else DispatcherTimer.RunOnce(() => { if (!IsShown) Hub.Watch(null); }, TimeSpan.FromSeconds(0.6));
    }

    /// <summary>Follows the device the view shows.</summary>
    private T OnRemote<T>(T view, Action<RemotePlayback> shown) where T : Control
    {
        void Now()
        {
            if (Hub.Remote is { } remote && remote.Device.Id == _remoteDevice) shown(remote);
        }
        return view.While(() => { Hub.Changed += Now; Now(); }, () => Hub.Changed -= Now);
    }

    /// <summary>False when this phone's own player is to be built.</summary>
    private bool BuildRemote(Control shade)
    {
        _remoteDevice = Hub.Remote?.Device.Id;
        if (Hub.Remote is null) return false;
        _middle = new Panel();
        var top = RemoteTop();
        var column = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Children = { top, _middle, RemoteBottom() } };
        Grid.SetRow(_middle, 1);
        Grid.SetRow(column.Children[2], 2);
        void Room() => column.Margin = new Thickness(0, Shell.Current.Safe.Top + 6, 0, Math.Max(Shell.Current.Safe.Bottom, 14) + 2);
        (_mesh.Parent as Panel)?.Children.Remove(_mesh);
        (_veil.Parent as Panel)?.Children.Remove(_veil);
        _sheet.Child = new Panel { Background = Brushes.Black, Children = { _mesh, shade, _veil, column } };
        _room = Room;
        Room();
        Pull(top);
        Switch(_mode);
        return true;
    }

    private bool SwitchRemote(PlayerMode mode)
    {
        if (_remoteDevice is null) return false;
        var changed = mode != _mode;
        _mode = mode;
        _middle.Children.Clear();
        _middle.Children.Add(mode switch { PlayerMode.Artwork => RemoteArtwork(), PlayerMode.Lyrics => RemoteCompact(new RemoteLyricsView(_model, _clock)), _ => RemoteCompact(RemoteQueue()) });
        _lyricsOn.IsVisible = mode == PlayerMode.Lyrics;
        _queueOn.IsVisible = mode == PlayerMode.Queue;
        _dim.Ease(mode == PlayerMode.Artwork ? 0 : 0.22, 0.3);
        Platform.Current.KeepScreenOn(mode == PlayerMode.Lyrics && _model.Settings.KeepScreenOnWithLyrics);
        if (!changed) return true;
        _swap.Set(0.1);
        _swap.Ease(1, 0.28);
        return true;
    }

    private Control RemoteTop()
    {
        var kind = Ui.Text("", Style.Caption2, Look.White(0.6), FontWeight.Bold).Centered();
        kind.LetterSpacing = 1.4;
        var name = Ui.Text("", Style.Footnote, Brushes.White, FontWeight.Bold);
        name.MaxWidth = 210;
        var symbol = Ui.Icon("hifispeaker", 14, Brushes.White);
        var busy = new Spinner { Width = 20, Height = 20, Foreground = Brushes.White, IsVisible = false };
        var here = Ui.Icon("iphone", 24, Brushes.White);
        var bar = new Panel
        {
            Height = 44, Margin = new Thickness(14, 0),
            Children =
            {
                Ui.IconButton("chevron.down", 24, () => Show(false), Brushes.White, 48, L.T("Close")).At(HorizontalAlignment.Left),
                Ui.Column(1, kind, Ui.Row(5, symbol, name).Center()).Center(),
                new Press { Shrink = 0.84, Width = 48, Height = 48, Child = Ui.Layers(here.Center(), busy.Center()), OnTap = PlayHere }.Named(L.T("Play Here")).At(HorizontalAlignment.Right),
            },
        };
        return OnRemote(bar, remote =>
        {
            kind.Text = L.T(Hub.IsConnected && Hub.IsOnline(remote.Device) ? "PLAYING ON" : "Connecting…");
            name.Text = remote.Device.Name;
            symbol.Icon = Pages.SettingsSheet.DeviceSymbol(remote.Device.Kind);
            busy.IsVisible = Hub.BusyDevice is { } moving && moving == Hub.DeviceId;
            here.IsVisible = !busy.IsVisible;
        });
    }

    private void PlayHere()
    {
        Haptics.Impact();
        if (Hub.DeviceId is { } me) _ = Hub.PlayOnAsync(me);
    }

    // MARK: The song

    private Control RemoteArtwork()
    {
        var art = new ArtworkView(null) { CornerRadius = 14, HasBorder = true };
        var frame = new Border { Child = art, CornerRadius = new CornerRadius(14), BoxShadow = new BoxShadows(new BoxShadow { Blur = 50, OffsetY = 18, Color = Colors.Black.Fade(0.42) }), RenderTransformOrigin = RelativePoint.Center };
        var size = new Motion(frame, v => frame.RenderTransform = new ScaleTransform(v, v));
        size.Set(1);
        var square = new Square { Child = frame, Background = Brushes.Transparent };
        OnRemote(square, remote =>
        {
            art.Artwork = HubTracks.ArtworkOf(remote.Track);
            var want = remote.State.IsPlaying ? 1 : 0.84;
            if (Math.Abs(size.Goal - want) > 0.001) size.Spring(want, 0.5, 0.72);
        });
        Pull(square);
        var row = RemoteTitle(Style.Title2, Style.Body);
        row.Margin = new Thickness(Side, 0, Side - 10, 0);
        var grid = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Children = { square, row } };
        Grid.SetRow(row, 1);
        return grid;
    }

    /// <summary>As large as a square fits, with the same edges as this phone's own cover.</summary>
    private sealed class Square : Decorator
    {
        public IBrush? Background { get; init; }

        protected override Size MeasureOverride(Size available)
        {
            Child?.Measure(available);
            return new Size(double.IsInfinity(available.Width) ? 300 : available.Width, double.IsInfinity(available.Height) ? 300 : available.Height);
        }

        protected override Size ArrangeOverride(Size final)
        {
            var side = Math.Max(0, Math.Min(final.Width - 48, final.Height - 40));
            Child?.Arrange(new Rect((final.Width - side) / 2, (final.Height - side) / 2, side, side));
            return final;
        }

        public override void Render(DrawingContext context)
        {
            if (Background is { } ground) context.FillRectangle(ground, new Rect(Bounds.Size));
        }
    }

    /// <summary>The title and artist (a tap opens the artist), the heart where the device can like the song, and the menu.</summary>
    private Control RemoteTitle(Style large, Style small)
    {
        var title = Ui.Text("", large, Brushes.White, FontWeight.Bold);
        var artist = Ui.Text("", small, Quiet, FontWeight.Medium);
        var icon = Ui.Icon("heart", 24, Brushes.White);
        var heart = new Press { Shrink = 0.78, Width = 46, Height = 46, Child = icon.Center() }.Named(L.T("Like"));
        var more = Button("ellipsis", 24, from => { if (Hub.Remote is { } now && HubTracks.FromHub(now.Track) is { } song) Menus.Show(from, MediaItem.Of(song), dark: true); }, L.T("More"));
        ((Press)heart).OnTap = () =>
        {
            if (Hub.Remote is not { State.Liked: { } liked } now) return;
            Haptics.Selection();
            Hub.Send(new H.HubCommand { Kind = H.CommandKinds.Like, Track = now.Track, Liked = !liked });
        };
        var row = Ui.Row(0, Ui.Column(2, title, new Press { Child = artist, Shrink = 1, Dim = 0.6, HorizontalAlignment = HorizontalAlignment.Left,
            OnTap = () => { if (Hub.Remote is { } now && HubTracks.FromHub(now.Track) is { } song) _model.GoToArtist(song); } }).Grow(), heart, more);
        return OnRemote(row, remote =>
        {
            title.Text = HubTracks.DisplayTitle(remote.Track);
            artist.Text = HubTracks.ArtistLine(remote.Track);
            var liked = remote.State.Liked == true;
            heart.IsVisible = remote.State.Liked is not null && Hub.Runs(remote.Device, H.CommandKinds.Like);
            icon.Icon = liked ? "heart.fill" : "heart";
            icon.Foreground = liked ? Look.Solid(Color.Parse("#FF375F")) : Brushes.White;
            more.IsVisible = HubTracks.FromHub(remote.Track) is not null;
        });
    }

    private Control RemoteCompact(Control below)
    {
        var art = new ArtworkView(null) { CornerRadius = 8, HasBorder = true, Width = 60, Height = 60 };
        var row = Ui.Row(12, new Press { Child = art, OnTap = () => Switch(PlayerMode.Artwork) }.Named(L.T("Show Artwork")), RemoteTitle(Style.Headline, Style.Subheadline).Grow());
        row.Margin = new Thickness(Side, 14, Side - 10, 10);
        OnRemote(row, remote => art.Artwork = HubTracks.ArtworkOf(remote.Track));
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { row, below } };
        Grid.SetRow(below, 1);
        return grid;
    }

    // MARK: What plays next there

    /// <summary>A tap plays a song there, the button behind it takes it out of the queue there; from an older app the songs
    /// can only be looked at.</summary>
    private Control RemoteQueue()
    {
        var column = new Stack { Margin = new Thickness(0, 12, 0, 28) };
        // Asked to be removed and still there: dimmed, and without a second tap that would take the song's next copy.
        var going = new H.PendingRemovals();
        string? written = null;
        void Write(RemotePlayback remote)
        {
            var songs = remote.Upcoming.Select(u => HubTracks.Key(u.Track)).ToList();
            going.Update(songs);
            var (plays, removes) = (Hub.Runs(remote.Device, H.CommandKinds.PlayIndex), Hub.Runs(remote.Device, H.CommandKinds.QueueRemove));
            var seen = new Dictionary<string, int>();
            var rows = songs.Select(song => $"{song}#{seen[song] = seen.GetValueOrDefault(song) + 1}").ToList();
            var now = $"{plays}{removes}{remote.UpcomingBeyond}|{string.Join('|', remote.Upcoming.Select((u, i) => $"{rows[i]}{u.Index}{going.Contains(rows[i])}"))}";
            if (now == written) return;
            written = now;
            column.Children.Clear();
            column.Children.Add(Ui.Text(L.T("Playing Next"), Style.Headline, Brushes.White).Pad(24, 10, 24, 8));
            if (remote.Upcoming.Count == 0) column.Children.Add(Ui.Text(L.T("Nothing comes after this song."), Style.Subheadline, Look.White(0.6), lines: 2).Pad(24, 2, 24, 8));
            for (var i = 0; i < remote.Upcoming.Count; i++)
            {
                var (index, track) = remote.Upcoming[i];
                var (row, song) = (rows[i], songs[i]);
                void Play() => Hub.Send(new H.HubCommand { Kind = H.CommandKinds.PlayIndex, Index = index, Track = track });
                async void Remove()
                {
                    if (!going.Add(row, song, songs)) return;
                    Haptics.Selection();
                    Again();
                    // The queue without it usually comes first. If it doesn't, the button works again.
                    if (await Hub.AskAsync(remote.Device.Id, new H.HubCommand { Kind = H.CommandKinds.QueueRemove, Index = index, Track = track }) && going.Contains(row)) await Task.Delay(3000);
                    going.Drop(row);
                    Again();
                }
                var (canPlay, canRemove, isGoing) = (plays && index is not null, removes && index is not null, going.Contains(row));
                column.Children.Add(new RowPress
                {
                    Height = 58, Opacity = isGoing ? 0.4 : 1, IsEnabled = !isGoing, OnTap = canPlay ? Play : null,
                    OnHold = from =>
                    {
                        List<MenuLine> lines = [];
                        if (canPlay) lines.Add(new(L.T("Play Now"), "play", Play));
                        if (canRemove) lines.Add(new(L.T("Remove from Queue"), "minus.circle", Remove, Destructive: true));
                        if (HubTracks.FromHub(track) is { } mine) lines.AddRange([.. lines.Count > 0 ? [MenuLine.Gap] : Array.Empty<MenuLine>(), .. Menus.For(MediaItem.Of(mine))]);
                        if (lines.Count > 0) Menus.Show(from, lines, dark: true);
                    },
                    Child = Ui.Row(12, new ArtworkView(HubTracks.ArtworkOf(track)) { CornerRadius = 6, Width = 44, Height = 44 },
                        Ui.Column(1, Ui.Text(HubTracks.DisplayTitle(track), Style.Body, Brushes.White), Ui.Text(HubTracks.ArtistLine(track), Style.Subheadline, Look.White(0.6))).Grow(),
                        canRemove ? Ui.IconButton("minus.circle", 21, Remove, Look.White(0.6), 44, L.F("Remove %@ from the Queue", HubTracks.DisplayTitle(track))) : null).Pad(24, 0, 12, 0),
                }.Named(HubTracks.DisplayTitle(track)));
            }
            if (remote.UpcomingBeyond > 0) column.Children.Add(Ui.Text(L.F("and %lld more", remote.UpcomingBeyond), Style.Subheadline, Look.White(0.6)).Pad(24, 12, 24, 8));
        }
        void Again() { if (Hub.Remote is { } remote && remote.Device.Id == _remoteDevice) Write(remote); }
        return OnRemote(new ScrollViewer
        {
            Content = column, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
        }, Write);
    }

    // MARK: The controls

    private Control RemoteBottom()
    {
        var scrubber = new RemoteScrubber(_model.Hub, _clock) { Margin = new Thickness(Side, 14, Side, 0) };
        OnRemote(scrubber, remote => scrubber.Show(remote));
        var transport = RemoteTransport();
        transport.Margin = new Thickness(Side - 10, 12, Side - 10, 0);
        (_lyricsButton, _lyricsOn) = ModeButton("quote.bubble", L.T("Lyrics"), PlayerMode.Lyrics);
        (_queueButton, _queueOn) = ModeButton("list.bullet", L.T("Queue"), PlayerMode.Queue);
        var row = Ui.Row(0, DevicesButton(), Ui.Spacer(), _lyricsButton, Ui.Spacer(), _queueButton);
        row.Margin = new Thickness(Side - 4, 10, Side - 4, 0);
        return Ui.Column(0, scrubber, transport, RemoteVolume(), row);
    }

    private Control RemoteTransport()
    {
        var play = Ui.Icon("play.fill", 32, Brushes.Black);
        var disc = new Press
        {
            Shrink = 0.9, Dim = 1, Width = 78, Height = 78, OnTap = () => { Haptics.Impact(); Hub.Send(Hub.Remote?.State.IsPlaying == true ? H.CommandKinds.Pause : H.CommandKinds.Play); },
            Child = new Border { Width = 70, Height = 70, CornerRadius = new CornerRadius(35), Background = Brushes.White, Child = play.Center(), BoxShadow = new BoxShadows(new BoxShadow { Blur = 18, OffsetY = 6, Color = Colors.Black.Fade(0.25) }) }.Center(),
        }.Named(L.T("Play"));
        var shuffle = Toggle("shuffle", L.T("Shuffle"), () => Hub.Send(new H.HubCommand { Kind = H.CommandKinds.SetShuffle, Shuffle = Hub.Remote?.State.Shuffle != true }));
        var repeat = Toggle("repeat", L.T("Repeat"), () => Hub.Send(new H.HubCommand { Kind = H.CommandKinds.SetRepeat, Repeat = Hub.Remote?.State.Repeat switch { "all" => "one", "one" => "off", _ => "all" } }));
        // Their places stay when the device can't do it.
        var row = Ui.Row(0, new Panel { Width = 48, Children = { shuffle.View } }, Ui.Spacer(), Button("backward.fill", 34, _ => { Haptics.Impact(); Hub.Send(H.CommandKinds.Previous); }, L.T("Previous")).Frame(64, 64), Ui.Spacer(), disc, Ui.Spacer(),
            Button("forward.fill", 34, _ => { Haptics.Impact(); Hub.Send(H.CommandKinds.Next); }, L.T("Next")).Frame(64, 64), Ui.Spacer(), new Panel { Width = 48, Children = { repeat.View } });
        return OnRemote(row, remote =>
        {
            play.Icon = remote.State.IsPlaying ? "pause.fill" : "play.fill";
            shuffle.View.IsVisible = Hub.Runs(remote.Device, H.CommandKinds.SetShuffle);
            shuffle.Set(remote.State.Shuffle == true, "shuffle");
            repeat.View.IsVisible = Hub.Runs(remote.Device, H.CommandKinds.SetRepeat);
            repeat.Set(remote.State.Repeat is "all" or "one", remote.State.Repeat == "one" ? "repeat.1" : "repeat");
        });
    }

    /// <summary>The other device's own volume (a PC's), sent when the finger lifts. An iPhone doesn't let an app set it.</summary>
    private Control RemoteVolume()
    {
        var kept = DateTime.MinValue;
        var slider = new SpanSlider(0, 1, 0.01, 0) { Ink = Brushes.White, Changed = _ => kept = DateTime.UtcNow.AddSeconds(30) };
        slider.Chosen = () =>
        {
            // The finger's value stays until the device publishes its new volume.
            kept = DateTime.UtcNow.AddSeconds(1.5);
            Hub.Send(new H.HubCommand { Kind = H.CommandKinds.SetVolume, Volume = slider.Value });
        };
        var row = Ui.Row(10, Ui.Icon("speaker.fill", 15, Look.White(0.6)), slider.Grow(), Ui.Icon("speaker.wave.3.fill", 17, Look.White(0.6)));
        row.Margin = new Thickness(Side, 4, Side, 0);
        return OnRemote(row, remote =>
        {
            row.IsVisible = remote.State.Volume is not null && remote.Device.Kind != H.DeviceKinds.IPhone;
            slider.Named(L.F("Volume on %@", remote.Device.Name));
            if (remote.State.Volume is { } volume && DateTime.UtcNow > kept) slider.Value = volume;
        });
    }

    /// <summary>The devices on the hub, and where the music plays. Only once this phone is paired.</summary>
    private Control DevicesButton()
    {
        var icon = Ui.Icon("laptopcomputer.and.iphone", 24, Brushes.White);
        var press = new Press { Shrink = 0.84, Width = 48, Height = 48, Child = icon.Center(), OnTap = () => _model.ShowSheet(Pages.SettingsSheet.Devices()) }.Named(L.T("Devices"));
        void Now()
        {
            press.IsVisible = Hub.IsPaired;
            // Elsewhere, or on several devices at once.
            icon.Foreground = Hub.Remote is not null || Hub.Sync.IsActive ? Look.Accent : Brushes.White;
        }
        return press.While(() => { Hub.Changed += Now; Now(); }, () => Hub.Changed -= Now);
    }
}
