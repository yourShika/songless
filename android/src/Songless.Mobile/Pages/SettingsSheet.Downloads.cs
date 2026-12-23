using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Pages;

/// <summary>Settings › Downloads and Settings › Downloads › Smart Downloads.</summary>
public sealed partial class SettingsSheet
{
    private static DownloadCenter Center => Model.Downloads;

    /// <summary>Straight to Smart Downloads, from the Downloads page.</summary>
    public SettingsSheet ToSmart() { Open(L.T("Smart Downloads"), Smart); return this; }

    public SettingsSheet ToDownloads() { Open(L.T("Downloads"), DownloadSettings); return this; }

    /// <summary>A line with its value at the end.</summary>
    private static Control Fact(string title, TextBlock value) => Ui.Row(12, Ui.Text(title).Grow(), value).PadX(16).Frame(height: 52);

    private Control Opens(string title, string? value, Action tapped) => new RowPress
    {
        OnTap = tapped, Height = 52,
        Child = Ui.Row(12, Ui.Text(title).Grow(), value is null ? null : Ui.Text(value, Style.Body, Look.Secondary), Ui.Icon("chevron.right", 14, Look.Tertiary)).PadX(16),
    }.Named(title);

    private void DownloadSettings(Stack into)
    {
        Section(into, null, L.T("Only downloaded songs play, as when you're offline, and nothing downloads. For a flight, abroad or when data runs short."),
            Switch(L.T("Saved Only"), Center.SavedOnly, on => Center.SavedOnly = on));
        Section(into, null, L.T("Download Liked Songs saves every song you like, and the ones you liked before, from all signed-in services, a few at a time. Without Download over Cellular they wait for Wi-Fi; songs you download yourself always start. Spotify songs are saved from YouTube Music, as Spotify's own audio can't be saved."),
            Switch(L.T("Download Liked Songs"), Center.DownloadLiked, on => Center.DownloadLiked = on),
            Switch(L.T("Download over Cellular"), Center.OverCellular, on => Center.OverCellular = on));
        Section(into, null, L.T("Keep what you'll probably hear next offline, up to a limit"),
            Opens(L.T("Smart Downloads"), L.T(Center.Smart.IsOn ? "On" : "Off"), () => ToSmart()));
        var (used, count) = (Ui.Text("", Style.Body, Look.Secondary), Ui.Text("", Style.Body, Look.Secondary));
        Section(into, null, null, Fact(L.T("Storage Used"), used), Fact(L.T("Songs"), count), Opens(L.T("Show Downloads"), null, () => Model.Open(new DownloadsPage())));
        var remove = Link(L.T("Remove All Downloads"), () => Ask.Show(L.T("Remove All Downloads?"), L.T("The saved songs are deleted from this phone. Your liked songs and playlists stay."),
            (L.T("Remove All Downloads"), true, Center.RemoveAll), (L.T("Cancel"), false, null)), Look.Red);
        Section(into, null, null, remove);
        used.OnDownloads(() =>
        {
            (used.Text, count.Text) = (DownloadCenter.Size(Center.TotalBytes), Center.SavedSongs.Count.ToString(L.Culture));
            remove.IsEnabled = Center.SavedSongs.Count > 0 || Center.PendingCount > 0;
            remove.Opacity = remove.IsEnabled ? 1 : 0.4;
        });
    }

    // MARK: Smart Downloads

    private static string NameOf(string source) => L.T(source switch
    {
        SmartDownloads.Next => "What Plays Next", SmartDownloads.Played => "Most Played Songs", SmartDownloads.DailyMix => "Your Mix",
        SmartDownloads.Liked => "Newest Liked Songs", _ => "Chosen Playlists",
    });

    private void Smart(Stack into)
    {
        var smart = Center.Smart;
        Section(into, null, L.T("Saves songs you'll probably want to hear, one every few minutes: only on Wi-Fi, and only while the phone is charging or has at least 30% battery. When the limit is reached, songs saved this way make room for others. Songs you download yourself always stay."),
            Switch(L.T("Smart Downloads"), smart.IsOn, on => { smart.IsOn = on; Write(); }));
        if (smart.IsOn)
        {
            Section(into, null, null, Meter().Pad(16, 14, 16, 14), Opens(L.T("Limit"), smart.Limit + " GB", () => Open(L.T("Limit"), page =>
                Section(page, null, null, [.. SmartDownloads.Limits.Select(gb => Choice(gb + " GB", smart.Limit == gb, () => smart.Limit = gb))]))));
            Section(into, L.T("Songs to Keep"), null, [.. SmartDownloads.AllSources.Where(s => s != SmartDownloads.DailyMix || smart.DailyMix is not null)
                .Select(source => Switch(NameOf(source), smart.Sources.Contains(source), on =>
                {
                    smart.SetSource(source, on);
                    if (source == SmartDownloads.Playlists) Write();
                }))]);
            if (smart.Sources.Contains(SmartDownloads.Playlists))
                Section(into, L.T("Chosen Playlists"), L.T("Their most played, liked and newest songs."), [.. smart.Playlists.Select(p => (Control)Ui.Row(8,
                    Ui.Column(2, Ui.Text(TitleOf(p)), Ui.Text(p.Service?.DisplayName() ?? L.T("Songless Playlist"), Style.Caption, Look.Secondary)).Grow(),
                    DownloadsPage.End("xmark", L.T("Remove"), () => { smart.SetPlaylists(smart.Playlists.Where(o => o.Id != p.Id).ToList()); Write(); })).Pad(16, 6, 4, 6)),
                    Opens(L.T("Choose Playlists"), null, () => Open(L.T("Choose Playlists"), ChoosePlaylists))]);
        }
        if (smart.Count == 0) return;
        Section(into, null, smart.IsOn ? null : DownloadCenter.Songs(smart.Count) + " · " + DownloadCenter.Size(smart.Bytes),
            Link(L.T("Remove Smart Downloads"), () => Ask.Show(L.T("Remove Smart Downloads?"), L.T("The songs saved this way are deleted, and Smart Downloads is turned off. Songs you downloaded yourself stay."),
                (L.T("Remove Smart Downloads"), true, () => { smart.RemoveAll(); Write(); }), (L.T("Cancel"), false, null)), Look.Red));
    }

    private static string TitleOf(KeptCollection kept) =>
        kept.Kind == "mix" && Guid.TryParse(kept.ProviderID, out var id) && Model.Mixes.Get(id) is { } mix ? mix.Title : kept.Title;

    /// <summary>What Smart Downloads use of their limit, as a bar, and what they're doing.</summary>
    internal static Control Meter()
    {
        var smart = Center.Smart;
        var bar = new ProgressLine(Look.Accent.Color);
        var (used, doing) = (Ui.Text("", Style.Subheadline), Ui.Text("", Style.Caption, Look.Secondary, lines: 2));
        return Ui.Column(6, bar, used, doing).OnDownloads(() =>
        {
            bar.Value = smart.Bytes / (double)smart.LimitBytes;
            used.Text = L.F("%@ of %@ used", DownloadCenter.Size(smart.Bytes), smart.Limit + " GB") + (smart.Count == 0 ? "" : " · " + DownloadCenter.Songs(smart.Count));
            doing.Text = Words(smart.Status);
            doing.IsVisible = doing.Text.Length > 0;
        });
    }

    private static string Words((SmartDownloader.State State, string Detail) now) => now.State switch
    {
        SmartDownloader.State.Off => "",
        SmartDownloader.State.Offline => L.T("Waiting for the internet connection"),
        SmartDownloader.State.Metered => L.T("Waiting for Wi-Fi"),
        SmartDownloader.State.Battery => L.T("Waits until the battery is charging or above 30%"),
        SmartDownloader.State.Paused => L.T("Paused"),
        SmartDownloader.State.BotCheck => L.F("YouTube asked for a break. It goes on at %@ or later.", now.Detail),
        SmartDownloader.State.Resting => L.F("Paused until %@", now.Detail),
        SmartDownloader.State.Busy => L.T("Your own downloads go first"),
        SmartDownloader.State.Loading => L.F("Saving “%@”", now.Detail),
        SmartDownloader.State.UpToDate => L.T("Everything is up to date"),
        SmartDownloader.State.Nothing => L.T("Nothing to save yet. Play or like songs, or choose playlists."),
        SmartDownloader.State.NoSpace => L.T("Not enough free storage. 2 GB always stay free."),
        _ => now.Detail.Length == 0 ? L.T("Getting ready") : L.F("Next song at %@", now.Detail),
    };

    /// <summary>The listener's own playlists and those on the services, with a check mark each.</summary>
    private void ChoosePlaylists(Stack into)
    {
        var smart = Center.Smart;
        var listed = new HashSet<string>();
        Control Row(KeptCollection playlist)
        {
            listed.Add(playlist.Id);
            return Choice(TitleOf(playlist), smart.Playlists.Any(p => p.Id == playlist.Id), () =>
                smart.SetPlaylists(smart.Playlists.Any(p => p.Id == playlist.Id) ? smart.Playlists.Where(p => p.Id != playlist.Id).ToList() : [.. smart.Playlists, playlist]));
        }
        void Add(string title, IEnumerable<KeptCollection> playlists)
        {
            var rows = playlists.Select(Row).ToArray();
            if (rows.Length > 0) Section(into, title, null, rows);
        }
        Add(L.T("Songless Playlists"), Model.Mixes.Sorted.Select(KeptCollection.Of));
        if (_theirs is null) _ = FindAsync();
        else foreach (var group in _theirs.GroupBy(p => p.Service)) Add(group.Key?.DisplayName() ?? "", group);
        if (_theirs is null) into.Children.Add(new Spinner { Width = 26, Height = 26, Margin = new Thickness(0, 12) }.At(HorizontalAlignment.Center));
        // Chosen ones that aren't listed (a service couldn't be asked) can still be taken out.
        else Add(L.T("Chosen Playlists"), smart.Playlists.Where(p => !listed.Contains(p.Id)).ToList());
        if (_theirs is not null && into.Children.Count == 0) Section(into, null, null, Words(L.T("No Playlists")));
    }

    private List<KeptCollection>? _theirs;

    private async Task FindAsync()
    {
        var found = new List<KeptCollection>();
        foreach (var provider in Model.LibraryProviders.ToList())
        {
            string? next = null;
            for (var page = 0; page == 0 || next is not null && page < 10; page++)
            {
                try
                {
                    var loaded = await provider.LibraryAsync(LibraryKind.Playlists, next);
                    found.AddRange(loaded.Items.OfType<MediaItem.PlaylistItem>().Where(p => !p.Playlist.IsLikedSongs).Select(p => KeptCollection.Of(p.Playlist)));
                    next = loaded.Continuation == next ? null : loaded.Continuation;
                }
                catch (Exception e)
                {
                    Log.Error("playlists for smart downloads", e);
                    break;
                }
            }
        }
        _theirs = [.. found.DistinctBy(p => p.Id)];
        if (_pages[^1].Title == L.T("Choose Playlists")) Write();
    }
}
