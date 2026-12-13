using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.Pages;

public sealed partial class SettingsSheet
{
    private const double EntryHeight = 60;

    /// <summary>All songs of the set that plays: a tap plays from there, the field finds one, the arrow finds it as a song of
    /// its own (TracklistSheet in TracklistViews.swift).</summary>
    public static SettingsSheet ForTracklist()
    {
        var sheet = new SettingsSheet { _alone = true };
        var query = new Field(L.T("Search the Tracklist"));
        Action<string>? search = null;
        query.TextChanged += (_, _) => search?.Invoke(query.Text ?? "");
        sheet._pages[0] = (L.T("Tracklist"), Fill);
        sheet.Write();
        if (Model.Player.Current is { } now && TracklistStore.Shared.For(now.Id)?.Index(Model.Player.ExactTime) is > 3 and var at)
            Dispatcher.UIThread.Post(() => sheet._scroll.Offset = new Vector(0, (at - 3) * EntryHeight), DispatcherPriority.Loaded);
        return sheet;

        void Fill(Stack into)
        {
            if (Model.Player.Current is not { } set || TracklistStore.Shared.For(set.Id) is not { } list)
            {
                into.Children.Add(Parts.Unavailable(L.T("No Tracklist"), "list.number", L.T("The song playing now has none.")).Pad(16, 60, 16, 0));
                return;
            }
            (query.Parent as Panel)?.Children.Remove(query);
            into.Children.Add(query);
            into.Children.Add(new Border { Height = 16 });
            var host = new Stack();
            into.Children.Add(host);
            search = words => Show(host, list, words);
            Show(host, list, query.Text ?? "");
        }

        void Show(Stack host, Tracklist list, string typed)
        {
            host.Children.Clear();
            var words = YourMusicResults.Words(typed);
            var shown = Enumerable.Range(0, list.Entries.Count).Where(i => words.Count == 0 || YourMusicResults.Matches(words, list.Entries[i].Text)).ToList();
            if (shown.Count == 0) host.Children.Add(Ui.Text(L.F("No Results for “%@”", typed.Trim()), Style.Body, Look.Secondary, lines: 3).Centered().Pad(16, 40, 16, 0));
            else Section(host, null, null, new Lazy(shown.Count, i => sheet.Entry(list, shown[i])) { Extent = EntryHeight });
        }
    }

    private Control Entry(Tracklist list, int index)
    {
        var entry = list.Entries[index];
        var number = Ui.Text((index + 1).ToString(), Style.Callout, Look.Secondary, Avalonia.Media.FontWeight.SemiBold).Centered().Center();
        var plays = Ui.Icon("speaker.wave.2.fill", 18, Look.Accent).Center();
        var title = Ui.Text(entry.Title);
        var words = Ui.Column(1, title, entry.Artist is { } artist ? Ui.Text(artist, Style.Subheadline, Look.Secondary) : null);
        words.VerticalAlignment = VerticalAlignment.Center;
        bool? on = null;
        var row = new RowPress
        {
            OnTap = () =>
            {
                Model.Player.Seek(entry.Start);
                if (!Model.Player.IsPlaying) Model.Player.Resume();
            },
            Child = Ui.Row(12, Ui.Layers(number, plays).Frame(30), words.Grow(), Ui.Text(Ui.Clock(entry.Start), Style.Footnote, Look.Secondary).Center()).Pad(12, 0, entry.SearchText is null ? 16 : 4, 0),
        }.Named(entry.Text);
        row.OnPlayer(() =>
        {
            var now = list.Index(Model.Player.ExactTime) == index;
            if (now == on) return;
            on = now;
            (plays.IsVisible, number.IsVisible, title.Foreground) = (now, !now, now ? Look.Accent : Look.Label);
        }, nameof(PlayerController.CurrentTime), nameof(PlayerController.Current));
        var find = entry.SearchText is not { } search ? null
            : new Press { Shrink = 0.86, Width = 44, Height = EntryHeight, Child = Ui.Icon("chevron.right", 14, Look.Tertiary).Center(), OnTap = () => Open(entry.Title, page => Matches(page, search)) }.Named(L.F("Find “%@” as a song", entry.Title));
        return Ui.Layers(Ui.Row(0, row.Grow(), find), index + 1 < list.Entries.Count ? Ui.Divider(54, 0).At(HorizontalAlignment.Stretch, VerticalAlignment.Bottom) : null!).Frame(height: EntryHeight);
    }

    /// <summary>One song of the set on the services: to add to a playlist, to like, or to play after the set. Searched only
    /// when opened.</summary>
    private static void Matches(Stack into, string search)
    {
        into.Children.Add(Ui.Text(L.T("Songs That Match"), Style.Headline, Look.Secondary).Pad(16, 0, 16, 8));
        into.Children.Add(Parts.Loading(() => Model.SearchAsync(search, SearchScope.Songs), found =>
        {
            var rows = new Stack();
            Section(rows, null, L.T("The tracklist only has names. Pick the right song to add it to a playlist."),
                found.Tracks.Count == 0 ? [Words(L.T("This song wasn't found."))] : [.. found.Tracks.Take(12).Select(Match)]);
            return rows;
        }));
    }

    private static Control Match(Track track)
    {
        var words = Ui.Column(1, Ui.Text(track.DisplayTitle), Ui.Text(track.ArtistLine, Style.Subheadline, Look.Secondary));
        words.VerticalAlignment = VerticalAlignment.Center;
        Press? add = null;
        add = new Press { Shrink = 0.86, Width = 44, Height = 44, Child = Ui.Icon("plus.circle", 22, Look.Accent).Center(), OnTap = () => Menus.Show(add!, Menus.ForMatch(track)) }.Named(L.F("Add “%@”", track.DisplayTitle));
        return Ui.Row(12, new ArtworkView(track.Artwork) { CornerRadius = 5, HasBorder = true, Width = 46, Height = 46 }, words.Grow(),
            track.Duration is { } length ? Ui.Text(Ui.Clock(length), Style.Footnote, Look.Secondary).Center() : null, add).Pad(16, 8, 8, 8);
    }
}
