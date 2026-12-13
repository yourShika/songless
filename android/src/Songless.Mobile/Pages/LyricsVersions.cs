using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace Songless.Mobile.Pages;

public sealed partial class SettingsSheet
{
    /// <summary>Choose Lyrics…, from the menu over the lyrics.</summary>
    public static SettingsSheet ForLyricsVersions(Track track)
    {
        var sheet = new SettingsSheet { _alone = true };
        var versions = new LyricsVersions(sheet, track);
        sheet._pages[0] = (L.T("Choose Lyrics"), versions.Fill);
        versions.Load();
        return sheet;
    }

    /// <summary>Another version of a song's lyrics: every one LRCLIB has, the ones as long as the song first
    /// (LyricsVersions.swift). The choice is remembered for the song.</summary>
    private sealed class LyricsVersions
    {
        private readonly SettingsSheet _sheet;
        private readonly Track _track;
        private readonly Field _query = new(L.T("Title and artist"));
        private IReadOnlyList<LrcLibClient.Record> _found = [];
        private string? _problem;
        private int _asked;
        private bool _busy;

        public LyricsVersions(SettingsSheet sheet, Track track)
        {
            (_sheet, _track) = (sheet, track);
            _query.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Load(); } };
        }

        /// <summary>The song's name without "(Official Video)" and the artist in front of it.</summary>
        private static (string Title, string Artist) Names(Track track)
        {
            var artist = track.Artists.FirstOrDefault()?.Name ?? "";
            var title = TitleNoise.Clean(track.Title);
            if (artist.Length > 0 && title.IndexOf(" - ", StringComparison.Ordinal) is > 0 and var dash && title[..dash].Contains(artist, StringComparison.OrdinalIgnoreCase)) title = title[(dash + 3)..];
            return (title, artist);
        }

        public async void Load()
        {
            var mine = ++_asked;
            (_busy, _problem, _found) = (true, null, []);
            _sheet.Write();
            try
            {
                var client = Model.Lyrics.Client();
                var typed = _query.Text?.Trim() ?? "";
                IReadOnlyList<LrcLibClient.Record> found;
                if (typed.Length > 0) found = await client.SearchAsync(typed);
                else
                {
                    var (title, artist) = Names(_track);
                    found = await client.SearchAsync(title, artist);
                    // Not under that artist: under any.
                    if (found.Count == 0) found = await client.SearchAsync($"{artist} {title}");
                }
                if (mine != _asked) return;
                _found = LrcLibClient.Choices(found, Model.Player.Current?.Id == _track.Id ? Model.Player.Duration ?? _track.Duration : _track.Duration);
            }
            catch (Exception e)
            {
                if (mine != _asked) return;
                _problem = AppModel.Describe(e);
            }
            _busy = false;
            _sheet.Write();
        }

        public void Fill(Stack into)
        {
            (_query.Parent as Panel)?.Children.Remove(_query);
            into.Children.Add(_query);
            into.Children.Add(new Border { Height = 20 });
            var choice = Model.Lyrics.Choice(_track);
            Section(into, null, null, Row(L.T("Automatic"), L.T("What Songless finds by itself"), choice is null, () => Pick(null)),
                Row(L.T("No Lyrics for This Song"), null, choice == LyricsChoice.Off, () => Pick(LyricsChoice.Off)));
            Control?[] rows = _busy ? [new Spinner { Width = 24, Height = 24, Foreground = Look.Secondary }.Center().Pad(0, 18, 0, 18)]
                : _problem is not null ? [Words(_problem), Link(L.T("Try Again"), Load)]
                : _found.Count == 0 ? [Words(L.T("No lyrics found. Try other words."))]
                : [.. _found.Select(r => Version(r, choice))];
            Section(into, L.T("Found on LRCLIB"), L.T("Your choice and the timing are remembered for this song, also on your other devices when they are connected through Songless Hub."), rows);
        }

        private void Pick(LyricsChoice? choice, LrcLibClient.Record? record = null)
        {
            Haptics.Selection();
            Model.Lyrics.Choose(_track, choice, record);
            Sheet.CloseFrom(_sheet);
        }

        private Control Version(LrcLibClient.Record record, LyricsChoice? chosen)
        {
            var synced = !string.IsNullOrEmpty(record.SyncedLyrics);
            var lines = (synced ? LrcLibClient.ParseLrc(record.SyncedLyrics!).Select(l => l.Text) : (record.PlainLyrics ?? "").Split('\n')).Where(l => !string.IsNullOrWhiteSpace(l)).Take(2);
            var choice = new LyricsChoice(record.Id);
            return Row(record.TrackName ?? "", string.Join(" · ", new[] { record.ArtistName, record.AlbumName }.Where(n => !string.IsNullOrEmpty(n))), chosen == choice, () => Pick(choice, record),
                L.T(synced ? "Synced" : "Text Only"), record.Duration, string.Join('\n', lines));
        }

        private static Control Row(string title, string? detail, bool chosen, Action tapped, string? badge = null, double? length = null, string preview = "")
        {
            var words = Ui.Column(3, Ui.Text(title), string.IsNullOrEmpty(detail) ? null : Ui.Text(detail, Style.Footnote, Look.Secondary),
                preview.Length == 0 ? null : Ui.Text(preview, Style.Footnote, Look.Secondary, lines: 2).Do(t => t.FontStyle = FontStyle.Italic));
            var side = Ui.Column(3, length is > 0 and var seconds ? Ui.Text(Ui.Clock(seconds), Style.Footnote, Look.Secondary).At(HorizontalAlignment.Right) : null,
                badge is null ? null : Ui.Text(badge, Style.Caption2, Look.Secondary, FontWeight.SemiBold).At(HorizontalAlignment.Right),
                chosen ? Ui.Icon("checkmark", 18, Look.Accent).At(HorizontalAlignment.Right) : null);
            side.VerticalAlignment = VerticalAlignment.Center;
            return new RowPress { OnTap = tapped, MinHeight = 52, Child = Ui.Row(12, words.Do(w => w.VerticalAlignment = VerticalAlignment.Center).Grow(), side).Pad(16, 11, 16, 11) }.Named(title);
        }
    }
}
