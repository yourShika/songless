using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Pages;

/// <summary>Search › Your Music: the words in what is already the listener's — Songless playlists and their songs,
/// downloads, liked songs, saved playlists, albums and artists on each service, and everything played
/// (YourMusicSearch.swift).</summary>
public sealed partial class SearchPage
{
    private bool _mine;

    /// <summary>For screenshots.</summary>
    public void SubmitMine(string query) { _mine = true; Submit(query); }

    /// <summary>A chip of its own at the end of the scopes; picking a scope leaves it.</summary>
    private Control MineChip()
    {
        var color = _mine ? Look.OnAccent : Look.Label;
        return new Press
        {
            Shrink = 0.95, OnTap = () => { Haptics.Selection(); _mine = true; Showing(); },
            Child = Ui.Rounded(Ui.Row(6, Ui.Icon("person.crop.circle", 17, color), Ui.Text(L.T("Your Music"), Style.Subheadline, color, FontWeight.SemiBold)), _mine ? Look.Accent : Look.Fill, 18, new Thickness(16, 8)),
        }.Named(L.T("Your Music"));
    }

    private Control Mine(string query) => new YourMusicView(query);

    /// <summary>What this phone knows is there at once; the services' lists follow, and liked songs read for the first
    /// time.</summary>
    private sealed class YourMusicView : Panel
    {
        private readonly string _query;
        private readonly Stack _body = new();
        private YourMusicResults? _songs;
        private IReadOnlyList<MediaItem> _items = [];
        private IReadOnlyList<ProviderId> _unanswered = [];
        private bool _asking = true, _reading, _started;
        private int _ticket;

        public YourMusicView(string query)
        {
            _query = query;
            Children.Add(_body);
            _body.Children.Add(Wait(60));
            this.While(() => { Model.Smart.Liked.Changed += Find; if (!_started) Start(); else Find(); }, () => Model.Smart.Liked.Changed -= Find);
        }

        private static Control Wait(double above) => new Spinner { Width = 26, Height = 26 }.Center().Pad(0, above, 0, 20);

        private async void Start()
        {
            _started = _asking = true;
            Find();
            ReadLiked();
            try { (_items, _unanswered) = await Model.YourSavedThingsAsync(_query); }
            catch (Exception e) { Log.Error("your music", e); }
            _asking = false;
            Write();
        }

        private async void ReadLiked()
        {
            await Model.Smart.Liked.LoadedAsync();
            if (!Model.Smart.Liked.IsStale) return;
            _reading = true;
            try { await Model.Smart.Liked.ReadAsync(); }
            catch (Exception e) { Log.Error("your music", e); }
            _reading = false;
            Write();
        }

        /// <summary>Again when more liked songs are known.</summary>
        private async void Find()
        {
            var ticket = ++_ticket;
            var found = await Model.YourSongsAsync(_query);
            if (ticket != _ticket) return;
            _songs = found;
            Write();
        }

        private void Write()
        {
            if (_songs is not { } found || (found.IsEmpty && _items.Count == 0 && _asking)) return;
            _body.Children.Clear();
            var unread = Model.Smart.Liked.Unread;
            List<ProviderId> silent = [.. _unanswered.Union(_reading ? [] : unread).Order()];
            static string Names(IEnumerable<ProviderId> ids) => string.Join(", ", ids.Select(s => s.DisplayName()));
            var missing = silent.Count > 0 ? L.F("No answer from %@: some of your music there may be missing here.", Names(silent))
                : _reading && unread.Count > 0 ? L.F("Your liked songs on %@ are still being read. More may show up in a moment.", Names(unread)) : null;
            if (found.IsEmpty && _items.Count == 0)
            {
                var looked = L.T("Your Music looks through your playlists, downloads, your files, liked songs and everything you played.");
                _body.Children.Add(Parts.Unavailable(L.F("Nothing of Yours Matches “%@”", _query), "magnifyingglass", missing is null ? looked : looked + "\n\n" + missing, null,
                    silent.Count > 0 ? [Parts.Button(L.T("Try Again"), Start)] : []));
                return;
            }
            static Control Heading(string text) => Parts.SectionHeader(L.T(text)).Pad(0, 18, 0, 4);
            if (found.Mixes.Count > 0 || _items.Count > 0 || _asking)
            {
                _body.Children.Add(Heading("Playlists, Albums and Artists"));
                foreach (var mix in found.Mixes)
                    _body.Children.Add(new RowPress
                    {
                        OnTap = () => Model.Open(new MixPage(mix.Id)), OnHold = from => Menus.Show(from, mix),
                        Child = Lists.ListedRow.Content(ListedPlaylist.Of(mix), 52, Ui.Icon("chevron.right", 14, Look.Tertiary)).PadX(Ui.Gutter).Frame(height: 64),
                    }.Named(mix.Title));
                if (_asking) _body.Children.Add(Wait(16));
                else if (_items.Count > 0)
                {
                    var items = _items;
                    _body.Children.Add(Parts.Carousel(items.Count, 150, 150 + Parts.CardText, i => Parts.MediaCard(items[i]), 16).Pad(0, 10, 0, 8));
                }
            }
            if (found.Tracks is { Count: > 0 } tracks)
            {
                _body.Children.Add(Heading("Songs"));
                _body.Children.Add(new Lazy(tracks.Count, i => Parts.SongRow(tracks[i], null, () => Model.Play([.. tracks.Skip(i)], new PlaybackContext(PlaybackContextKind.Search, _query), 0),
                    subtitle: tracks[i].ArtistLine, service: tracks[i].Provider, duration: true)) { Extent = Parts.SongRowHeight });
            }
            if (missing is not null)
                _body.Children.Add(Ui.Column(8, Ui.Text(missing, Style.Footnote, Look.Secondary, lines: 4), silent.Count > 0 ? Parts.TextButton(L.T("Try Again"), Start).Leading() : null).Pad(Ui.Gutter, 18, Ui.Gutter, 0));
        }
    }
}
