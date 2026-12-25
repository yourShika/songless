using Avalonia.Controls;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Pages;

public sealed partial class SearchPage
{
    /// <summary>"In Your Songs' Lyrics": songs found by a line of the lyrics kept on this phone, below the services' results
    /// (LyricsSearch.swift). Nothing is asked of anyone; nothing shows while there is none.</summary>
    private static Stack InLyrics(string query)
    {
        var place = new Stack();
        Find();
        return place;

        async void Find()
        {
            IReadOnlyList<LyricsLibrary.Found> found;
            try { found = await Model.Lyrics.Library.SearchAsync(query); }
            catch (Exception e) { Log.Error("lyrics search", e); return; }
            if (found.Count == 0) return;
            place.Margin = new Avalonia.Thickness(0, 28, 0, 0);
            place.Children.Add(Parts.SectionHeader(L.T("In Your Songs' Lyrics")).Pad(0, 0, 0, 6));
            foreach (var hit in found.Take(5)) place.Children.Add(Parts.SongRow(hit.Track, null, () => Play(hit, query), subtitle: $"“{hit.Text}”", service: hit.Track.Provider));
        }
    }

    /// <summary>Plays the song from that line, with its lyrics open. Lyrics without times start at the beginning.</summary>
    private static void Play(LyricsLibrary.Found found, string query)
    {
        var context = new PlaybackContext(PlaybackContextKind.Search, query);
        // A breath before the line, at the times the listener set.
        double? line = found.Time is { } time ? Math.Max(0, time + Model.Lyrics.Offset(found.Track) / 1000.0 - 0.3) : null;
        if (!Model.Hub.PlayThere([new QueueEntry(found.Track, context: context)], 0, line ?? 0, shuffled: null))
        {
            Model.Play([found.Track], context);
            if (line is { } at) Model.Player.Seek(at);
        }
        Shell.Current.NowPlaying.Open(PlayerViews.PlayerMode.Lyrics);
    }
}
