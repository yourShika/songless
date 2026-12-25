using Avalonia;
using Avalonia.Controls;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Pages;

public sealed partial class SearchPage
{
    /// <summary>Search › Your Files: at most three of the listener's songs, above what the services find. They are looked up in
    /// memory, so they stand there at once and also without a connection.</summary>
    private sealed class OwnFound : Panel
    {
        private readonly string _query;
        private readonly Action<Track> _play;
        private readonly Stack _rows = new();
        private IReadOnlyList<OwnHit> _hits = [];
        private IReadOnlyList<Track> _theirs = [];

        public OwnFound(string query, Action<Track> play)
        {
            (_query, _play) = (query, play);
            Children.Add(_rows);
            Find();
            this.While(() => Model.Own.Changed += Again, () => Model.Own.Changed -= Again);
        }

        /// <summary>The services' results without the songs that are here as a file of the same recording.</summary>
        public SearchResults With(SearchResults results)
        {
            _theirs = results.Tracks;
            var joined = OwnSearch.Join(_hits, _theirs);
            Write(joined);
            return results with { Tracks = joined.Services };
        }

        private void Again()
        {
            var before = _hits;
            Look();
            if (!before.SequenceEqual(_hits)) Write(OwnSearch.Join(_hits, _theirs));
        }

        private void Look() => _hits = [.. Model.Own.Library.Search(_query).Select(s => new OwnHit(s, Model.Own.IsHere(s)))];

        private void Find()
        {
            Look();
            Write(OwnSearch.Join(_hits, _theirs));
        }

        private void Write(OwnSearch found)
        {
            _rows.Children.Clear();
            IsVisible = found.Own.Count > 0;
            if (!IsVisible) return;
            _rows.Children.Add(Parts.SectionHeader(L.T("Your Files"), trailing: found.HasMore ? Parts.TextButton(L.T("See All"), () => Model.Open(new OwnFilesPage(_query))).Center() : null).Pad(0, 18, 0, 6));
            foreach (var track in found.Own)
                _rows.Children.Add(Parts.SongRow(track, null, () => _play(track), subtitle: track.ArtistLine, service: SameSongs.AlsoOn(track).Count > 0 ? ProviderId.Local : null));
        }
    }
}
