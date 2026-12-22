using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core;
using Songless.Mobile.Devices;
using H = Songless.Hub.Protocol;

namespace Songless.Mobile.Views;

/// <summary>Another device in the bar (HubPlayerViews.swift, MiniPlayer.swift): its song in the mini player, and above it
/// where it plays with "Play Here", or the offer of a device that was locked.</summary>
public sealed partial class BottomBar
{
    private const double Banner = 44;

    private readonly Panel _banner = new() { IsVisible = false };
    private Motion _bannerIn = null!;
    private Control _remoteNext = null!;
    private Action<RemotePlayback>? _showRemote;
    private Control _localRow = null!, _remoteRow = null!;
    private string? _bannerShows;

    private bool HasPlayer => _model.Player.Current is not null || _model.Hub.Remote is not null;

    private void FollowHub()
    {
        _bannerIn = new Motion(this, v => { _banner.Opacity = Math.Clamp(v, 0, 1); InvalidateMeasure(); });
        _model.Hub.Changed += HubNow;
        HubNow();
    }

    /// <summary>The words in the new language.</summary>
    private void ReloadHub()
    {
        _bannerShows = null;
        HubNow();
    }

    private void HubNow()
    {
        var hub = _model.Hub;
        var remote = hub.Remote;
        _localRow.IsVisible = remote is null;
        _remoteRow.IsVisible = remote is not null;
        if (remote is not null) _showRemote?.Invoke(remote);
        var want = HasPlayer ? 1 : 0;
        if (_song.Goal != want) _song.Spring(want, 0.45, 0.82);

        var offer = remote is null ? hub.Offer : null;
        var busy = hub.BusyDevice is { } moving && moving == hub.DeviceId;
        var shows = remote is not null ? $"on {remote.Device.Id} {remote.Device.Name} {remote.Plays} {busy}" : offer is not null ? $"from {offer.Device.Id} {offer.Device.Name} {HubTracks.Key(offer.Track)} {busy}" : null;
        if (shows == _bannerShows) return;
        _bannerShows = shows;
        if (shows is null)
        {
            _banner.IsHitTestVisible = false;
            _bannerIn.Spring(0, 0.35, 1, done: () => { if (_bannerShows is null) _banner.IsVisible = false; });
            return;
        }
        _banner.Children.Clear();
        _banner.Children.Add(remote is not null ? Playing(remote, busy) : Offered(offer!, busy));
        _banner.IsVisible = _banner.IsHitTestVisible = true;
        if (_bannerIn.Goal != 1) _bannerIn.Spring(1, 0.45, 0.82);
    }

    private Rect BannerBox(Rect player, Rect tabs, double left, double width)
    {
        var top = Math.Min(tabs.Y, _song.Value > 0.5 ? player.Y : tabs.Y);
        return new Rect(left, top - 8 - Banner + (1 - _bannerIn.Value) * 30, width, Banner);
    }

    private static Control Here(bool busy, IBrush ground, IBrush ink, Action tapped) => new Press
    {
        Shrink = 0.94, IsEnabled = !busy, VerticalAlignment = VerticalAlignment.Stretch, OnTap = () => { Haptics.Impact(); tapped(); },
        Child = new Border
        {
            Background = ground, CornerRadius = new CornerRadius(16), Height = 32, MinWidth = 60, VerticalAlignment = VerticalAlignment.Center,
            Child = busy ? new Spinner { Width = 18, Height = 18, Foreground = ink }.Center() : Ui.Text(L.T("Play Here"), Style.Subheadline, ink, FontWeight.SemiBold).Center().PadX(12),
        },
    }.Named(L.T("Play Here"));

    private Control Playing(RemotePlayback remote, bool busy)
    {
        var hub = _model.Hub;
        var where = L.F(remote.Plays ? "Playing on %@" : "Paused on %@", remote.Device.Name);
        return new Press
        {
            Shrink = 0.98, Dim = 1, OnTap = () => _model.ShowSheet(Pages.SettingsSheet.Devices()),
            Child = new Border
            {
                Background = Look.Accent, CornerRadius = new CornerRadius(Banner / 2),
                Child = Shade.Under(Ui.Row(9, Ui.Icon(Pages.SettingsSheet.DeviceSymbol(remote.Device.Kind), 18, Look.OnAccent), Ui.Text(where, Style.Footnote, Look.OnAccent, FontWeight.SemiBold).Grow(),
                    Here(busy, Look.Solid(Look.OnAccent.Color.Fade(0.2)), Look.OnAccent, () => { if (hub.DeviceId is { } me) _ = hub.PlayOnAsync(me); })).Pad(15, 0, 6, 0), Banner / 2, (16, 5, Colors.Black.Fade(0.2))),
            },
        }.Named(where);
    }

    private Control Offered(RemotePlayback offer, bool busy) => new Glass
    {
        From = _edge, CornerRadius = Banner / 2, HasShadow = true,
        Child = Ui.Row(9, Ui.Icon(Pages.SettingsSheet.DeviceSymbol(offer.Device.Kind), 18),
            Ui.Column(0, Ui.Text(L.F("Continue from %@", offer.Device.Name), Style.Subheadline, weight: FontWeight.SemiBold), Ui.Text(HubTracks.DisplayTitle(offer.Track), Style.Caption, Look.Secondary)).Grow(),
            Here(busy, Look.Accent, Look.OnAccent, () => _model.Hub.Take(offer)),
            Ui.IconButton("xmark", 15, () => _model.Hub.Dismiss(offer), Look.Secondary, 40, L.T("Dismiss"))).Pad(15, 0, 2, 0),
    };

    /// <summary>This phone's song, and in its place another device's.</summary>
    private Control MakeBoth()
    {
        _localRow = MakePlayer();
        var hub = _model.Hub;
        var art = new ArtworkView(null) { CornerRadius = 8, Width = 36, Height = 36 };
        var title = Ui.Text("", Style.Subheadline, weight: FontWeight.Medium);
        var artist = Ui.Text("", Style.Caption, Look.Secondary);
        var play = Ui.Icon("play.fill", 21);
        var toggle = new Press { Child = play.Center(), Width = 42, Height = Mini, Shrink = 0.82, OnTap = () => { Haptics.Impact(); hub.Send(hub.Remote?.Plays == true ? H.CommandKinds.Pause : H.CommandKinds.Play); } }.Named(L.T("Play"));
        _remoteNext = new Press { Child = Ui.Icon("forward.fill", 21).Center(), Width = 42, Height = Mini, Shrink = 0.82, OnTap = () => { Haptics.Impact(); hub.Send(H.CommandKinds.Next); } }.Named(L.T("Next"));
        var row = new MiniRow(Ui.Row(10, art.Pad(8, 0, 0, 0), Ui.Column(0, title, artist).Grow()), toggle, _remoteNext, () => Math.Clamp(_fold.Value, 0, 1));
        var local = _fold.Also;
        _fold.Also = () => { local?.Invoke(); row.InvalidateMeasure(); };
        _showRemote = remote =>
        {
            art.Artwork = HubTracks.ArtworkOf(remote.Track);
            title.Text = HubTracks.DisplayTitle(remote.Track);
            artist.Text = HubTracks.ArtistLine(remote.Track);
            play.Icon = remote.Plays ? "pause.fill" : "play.fill";
            toggle.Named(L.T(remote.Plays ? "Pause" : "Play"));
        };
        _remoteRow = new Press
        {
            Child = row, Shrink = 1, Dim = 1, OnTap = () => _model.ShowNowPlaying(), IsVisible = false,
            OnHold = from => { if (hub.Remote is { } now && HubTracks.FromHub(now.Track) is { } song) Menus.Show(from, MediaItem.Of(song)); },
        };
        if (hub.Remote is { } shown)
        {
            _showRemote(shown);
            (_localRow.IsVisible, _remoteRow.IsVisible) = (false, true);
        }
        return new Panel { Children = { _localRow, _remoteRow } };
    }
}
