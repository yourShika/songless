using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Pages;

/// <summary>Library › Downloads: the saved songs, which play without a connection, what is still downloading, and what
/// couldn't be (DownloadsPages.swift).</summary>
public sealed class DownloadsPage : Page
{
    private static DownloadCenter Center => Model.Downloads;
    private static Color Green => Look.Tint("green");

    /// <summary>A song with the line under it.</summary>
    private const double RowHeight = Parts.SongRowHeight + 16;

    private IReadOnlyList<DownloadedSong> _songs = [];
    private Panel _head = null!, _waiting = null!, _failed = null!, _empty = null!;
    private Lazy _list = null!;
    private Lazy? _line;
    private IReadOnlyList<Track> _pending = [];
    private string _wrote = "", _waits = "";

    protected override string Title => L.T("Downloads");
    protected override double TitleAfter => 70;
    protected override Control MakeBackdrop() => new ColorWash(Green);

    public DownloadsPage() => this.OnDownloads(Write);

    protected override void Build()
    {
        (_head, _waiting, _failed, _empty) = (new Panel(), new Panel(), new Panel(), new Panel());
        _songs = [];
        _wrote = _waits = "";
        _line = null;
        _list = new Lazy(0, Row) { Extent = RowHeight };
        foreach (var part in new Control[] { _head, new SmartRow(), _waiting, _failed, _empty, _list }) Body.Children.Add(part);
        Write();
    }

    private static void Put(Panel host, Control? content)
    {
        host.Children.Clear();
        if (content is not null) host.Children.Add(content);
    }

    private void Write()
    {
        if (_head is null) return;
        var songs = Center.Store.All;
        // The songs, only when they are others: their rows follow the player by themselves.
        var now = string.Join(' ', songs.Select(s => s.Id + (Center.Smart.IsSmart(s.Track) ? "*" : "") + (Center.IsDownloaded(s.Track) ? "" : "!")));
        if (now != _wrote)
        {
            _wrote = now;
            _songs = [.. songs];
            _list.Refresh(_songs.Count);
        }
        Put(_head, Head());
        WriteWaiting();
        Put(_failed, Failed());
        Put(_empty, _songs.Count > 0 || _pending.Count > 0 || Center.Failures.Count > 0 ? null
            : Parts.Unavailable(L.T("No Downloads"), "arrow.down.circle.fill", L.T("Choose Download in a song's menu to save it on this phone. Downloaded songs play without a connection."), Green).Pad(36, 40, 36, 28));
    }

    internal static PlaybackContext Context => new(PlaybackContextKind.Library, L.T("Downloads")) { Id = "downloads" };

    private void Play(int? at = null, bool? shuffled = null) => Model.Play([.. _songs.Select(s => s.Track)], Context, at, shuffled);

    private Control Head() => Ui.Column(16,
        Ui.Row(16, Parts.ColorTile("arrow.down.circle.fill", Green, 72), Ui.Column(4, Ui.Text(L.T("Downloads"), Style.LargeTitle, weight: FontWeight.Bold),
            _songs.Count == 0 ? null : Ui.Text(Center.Summary, Style.Subheadline, Look.Secondary, FontWeight.SemiBold)).Grow()).PadX(Ui.Gutter),
        _songs.Count == 0 ? null : Parts.PlayButtons(new PageTint(null), () => Model.Player.CurrentContext == Context, () => Play(), () => Play(shuffled: true)),
        !Model.IsOffline ? null : Ui.Row(8, Ui.Icon("wifi.slash", 16, Look.Secondary), DownloadViews.Line(L.T("You're offline. Downloaded songs still play."))).PadX(Ui.Gutter)).Pad(0, 8, 0, 14);

    // MARK: The songs

    private Control Row(int index)
    {
        var song = _songs[index];
        var words = string.Join(" · ", new[]
        {
            DownloadCenter.Size(song.Bytes),
            song.Source is { } source ? L.T(source.Provider == ProviderId.SoundCloud ? "Downloaded from SoundCloud" : "Downloaded from YouTube Music") : null,
            DownloadCenter.FromDevice(song.FromDevice),
            Center.Smart.IsSmart(song.Track) ? L.T("Smart Download") : null,
            Center.IsDownloaded(song.Track) ? null : L.T("Damaged"),
        }.OfType<string>());
        return Ui.Column(0, Parts.SongRow(song.Track, () => Play(index), subtitle: song.Track.ArtistLine, service: song.Track.Provider),
            Ui.Text(words, Style.Caption, Look.Secondary).Pad(Ui.Gutter + 58, -4, Ui.Gutter, 0));
    }

    // MARK: In line

    private void WriteWaiting()
    {
        _pending = Center.Pending;
        if (_pending.Count == 0)
        {
            Put(_waiting, null);
            (_line, _waits) = (null, "");
            return;
        }
        // The same songs stay as they are: each row shows how far it is.
        var now = string.Join(' ', _pending.Select(t => t.Id)) + Center.IsPaused;
        if (now == _waits) return;
        _waits = now;
        if (_line is null) _line = new Lazy(_pending.Count, i => new WaitingRow(_pending[i])) { Extent = 60 };
        else _line.Refresh(_pending.Count);
        (_line.Parent as Panel)?.Children.Remove(_line);
        var buttons = Ui.Row(18, Parts.TextButton(L.T(Center.IsPaused ? "Resume" : "Pause"), () => Center.IsPaused = !Center.IsPaused).Center(),
            _pending.Count > 1 ? Parts.TextButton(L.T("Cancel All"), AskCancelAll).Center() : null);
        Put(_waiting, Ui.Column(6, Parts.SectionHeader(L.T("Downloading"), trailing: buttons), _line).Pad(0, 16, 0, 18));
    }

    private static void AskCancelAll()
    {
        var (kept, liked) = Center.QueueAgain;
        if (kept.Count == 0 && !liked) { CancelAll(false); return; }
        var names = kept.Select(k => L.T(k.Kind == "album" ? "Keep Offline" : "Keep Downloaded") + (TitleOf(k) is { Length: > 0 } title ? $" ({title})" : ""))
            .Concat(liked ? [L.T("Download Liked Songs")] : []);
        Ask.Show(L.T("Cancel All Downloads?"), L.F("This is on, so the songs would download again later: %@", string.Join(", ", names)),
            (L.T("Cancel and Turn Off"), true, () => CancelAll(true)), (L.T("Cancel Downloads Only"), false, () => CancelAll(false)), (L.T("Keep Downloading"), false, null));
    }

    private static string? TitleOf(KeptCollection kept) =>
        kept.Kind == "mix" && Guid.TryParse(kept.ProviderID, out var id) && Model.Mixes.Get(id) is { } mix ? mix.Title : kept.Title;

    /// <param name="turnOff">Also what would put them in line again.</param>
    private static void CancelAll(bool turnOff)
    {
        var (kept, liked) = turnOff ? Center.QueueAgain : ([], false);
        foreach (var collection in kept) Center.StopKeeping(collection);
        if (liked) Center.DownloadLiked = false;
        var putBack = Center.CancelAll();
        Model.Show(L.T("Downloads cancelled"), "xmark.circle", () =>
        {
            putBack();
            foreach (var collection in kept) Center.Keep(collection, []);
            if (liked) Center.DownloadLiked = true;
        });
    }

    // MARK: Failed

    private static Control? Failed()
    {
        var failures = Center.Failures;
        if (failures.Count == 0) return null;
        var column = Ui.Column(0, Parts.SectionHeader(L.T("Couldn't Download"),
            trailing: Parts.TextButton(L.T("Try All Again"), () => Center.Download(Center.Failures.Select(f => f.Track).ToList())).Center()).Pad(0, 0, 0, 6));
        foreach (var (track, message) in failures)
            column.Children.Add(Ui.Row(12, new ArtworkView(track.Artwork) { CornerRadius = 6, Width = 48, Height = 48 },
                Ui.Column(3, Ui.Text(track.DisplayTitle), Ui.Text(message, Style.Caption, Look.Red, lines: 3)).Grow(),
                Ui.Row(0, End("arrow.clockwise", L.F("Try downloading %@ again", track.DisplayTitle), () => Center.Download([track])),
                    End("xmark", L.T("Remove"), () => Center.DismissFailure(track)))).Pad(Ui.Gutter, 6, 6, 6));
        return column.Pad(0, 16, 0, 18);
    }

    internal static Control End(string symbol, string name, Action act) =>
        new Press { Child = Ui.Icon(symbol, 18, Look.Secondary).Center(), Width = 44, Height = 44, Shrink = 0.86, OnTap = act }.Named(name);

    /// <summary>A song that waits or downloads.</summary>
    private sealed class WaitingRow : Panel
    {
        public WaitingRow(Track track)
        {
            var id = DownloadCenter.SongId(track);
            var bar = new ProgressLine(Green);
            var words = Ui.Text("", Style.Caption, Look.Secondary);
            void Show()
            {
                var loads = Center.StatusOf(track, out var progress) == DownloadCenter.Status.Downloading;
                var from = loads ? Center.ComesFrom(track) : null;
                (bar.IsVisible, words.IsVisible, bar.Value) = (loads, !loads || from is not null, progress);
                words.Text = from is not null ? from : Center.IsPaused ? L.T("Paused") : Model.IsOffline ? L.T("Waiting for the internet connection")
                    : Center.PausedUntil is { } until ? L.F("YouTube asked for a break: downloads go on at %@", until.ToLocalTime().ToString("t", L.Culture))
                    : L.T(Center.WaitsForWifi(track) ? "Waiting for Wi-Fi" : "Waiting");
            }
            void Further(string song) { if (song == id) Show(); }
            this.OnDownloads(Show);
            this.While(() => Center.Progressed += Further, () => Center.Progressed -= Further);
            Children.Add(Ui.Row(12, new ArtworkView(track.Artwork) { CornerRadius = 6, Width = 48, Height = 48 },
                Ui.Column(5, Ui.Text(track.DisplayTitle), bar.Pad(0, 4, 0, 5), words).Grow(),
                End("xmark", L.F("Cancel download of %@", track.DisplayTitle), () => Center.Cancel(track))).Pad(Ui.Gutter, 0, 6, 0));
        }
    }

    /// <summary>Smart Downloads: what they use and do, or what they are while they're off.</summary>
    private sealed class SmartRow : Panel
    {
        public SmartRow() => this.OnDownloads(() =>
        {
            var smart = Center.Smart;
            Children.Clear();
            Children.Add(new RowPress
            {
                OnTap = () => Model.ShowSheet(new SettingsSheet().ToSmart()),
                Child = Ui.Row(12, Ui.Column(4, Ui.Row(8, Ui.Icon("sparkles", 18, Look.Accent), Ui.Text(L.T("Smart Downloads"), weight: FontWeight.Medium)),
                    smart.IsOn || smart.Count > 0 ? SettingsSheet.Meter() : Ui.Text(L.T("Keep what you'll probably hear next offline, up to a limit"), Style.Subheadline, Look.Secondary, lines: 2)).Grow(),
                    Ui.Icon("chevron.right", 14, Look.Tertiary)).Pad(Ui.Gutter, 10, Ui.Gutter, 10),
            }.Named(L.T("Smart Downloads")));
        });
    }
}

public sealed partial class LibraryPage
{
    /// <summary>Downloads: how many and how big, or how many are still loading.</summary>
    private sealed class DownloadsRow : Panel
    {
        public DownloadsRow()
        {
            var below = DownloadViews.Line("");
            var offline = Ui.Icon("wifi.slash", 16, Look.Secondary);
            Children.Add(new RowPress
            {
                OnTap = () => Model.Open(new DownloadsPage()),
                Child = Ui.Row(14, Parts.ColorTile("arrow.down.circle.fill", Look.Tint("green")), Ui.Column(1, Ui.Text(L.T("Downloads"), Style.Title3, weight: FontWeight.Medium), below).Grow(),
                    offline, Ui.Icon("chevron.right", 14, Look.Tertiary)).PadX(Ui.Gutter).Frame(height: 57),
            }.Named(L.T("Downloads")));
            this.OnDownloads(() =>
            {
                var waiting = Model.Downloads.PendingCount;
                below.IsVisible = waiting > 0 || Model.Downloads.Store.Count > 0;
                below.Text = waiting > 0 ? L.F("%lld downloading", waiting) : Model.Downloads.Summary;
                offline.IsVisible = Model.IsOffline;
            });
        }
    }
}
