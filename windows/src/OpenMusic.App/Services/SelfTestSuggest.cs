#if DEBUG
using System.Globalization;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Suggestions;

namespace OpenMusic.App.Services;

/// <summary>Debug self-test commands for what Songless suggests: something in every list, and the lists as they are at first.</summary>
internal static class SelfTestSuggest
{
    private static AppServices S => App.Services;

    /// <summary>Songs of the demo catalog, every seventh, so the covers differ.</summary>
    private static List<Track> Songs(int count, int from = 0) =>
        [.. S.Mock!.Catalog.AllTracks.Where((_, i) => i % 7 == 3).Skip(from).Take(count)];

    private static async Task DayAsync(int times)
    {
        var before = S.Suggestions.RadiosAsked;
        for (var i = 0; i < times; i++)
        {
            S.Suggestions.TestNewDay();
            await Task.Delay(700);
        }
        Log.Info($"selftest: {times} looks for Your Mix asked {S.Suggestions.RadiosAsked - before} radios, held by {OwnAccord.Held?.ToString() ?? "nothing"}, "
            + $"{S.Suggestions.Mix?.Tracks.Count.ToString(CultureInfo.InvariantCulture) ?? "no"} songs in the mix");
    }

    public static bool Run(string command, string arg)
    {
        var count = int.TryParse(arg, out var n) ? n : 0;
        switch (command)
        {
            case "sg-finds":
                var found = S.SharedRecords.Get(SuggestionSpecs.Find);
                found.Set(Songs(count, 4).Select((t, i) => KeyValuePair.Create(SongKey.Of(t), new FindRecord { Track = t, At = DateTimeOffset.UtcNow.AddHours(-i).ToUnixTimeMilliseconds() })));
                return true;
            case "sg-block":
                foreach (var song in Songs(count, 9)) S.Suggestions.Block(song);
                foreach (var artist in Songs(2, 1)) S.Suggestions.BlockArtist(artist.Artists[0].Name);
                return true;
            case "sg-block-playing": S.Suggestions.Block(S.Player.Current!); return true;
            case "sg-releases": S.Suggestions.TestReleases(S.Mock!.Catalog.Albums.Take(count)); return true;
            case "sg-queues":
                // So many queues left unfinished, each from another album.
                foreach (var album in S.Mock!.Catalog.Albums.Skip(3).Take(count))
                {
                    if (S.Mock.Catalog.AlbumTracks.GetValueOrDefault(album.ProviderID) is not { Count: > 0 } songs) continue;
                    S.Player.Play(songs, startAt: Math.Min(3, songs.Count - 1), context: PlaybackContext.ForAlbum(album));
                    S.Player.Pause();
                }
                return true;
            case "sg-clear":
                S.Suggestions.TestFirstDay();
                S.SharedRecords.Get(SuggestionSpecs.Find).Remove([.. S.SharedRecords.Get(SuggestionSpecs.Find).All.Keys]);
                return true;
            case "sg-day":
                // The quarter-hourly look, some times: how many radios it asked, and what holds it back.
                _ = DayAsync(Math.Max(1, count));
                return true;
            case "sg-state":
                Log.Info($"selftest: suggestions {S.Suggestions.Mix?.Tracks.Count.ToString(CultureInfo.InvariantCulture) ?? "no"} in the mix ({string.Join(", ", (S.Suggestions.Mix?.Tracks ?? []).CountBy(t => t.Provider).Select(c => $"{c.Value} {c.Key}"))}), {S.Suggestions.Found.Count} finds, "
                    + $"{S.Suggestions.Releases.Count} releases, {S.Suggestions.BlockedSongs.Count} songs and {S.Suggestions.BlockedArtists.Count} artists blocked; places: "
                    + string.Join("; ", S.Suggestions.Places(withPinned: true).Select(p => $"{p.Title} ({p.Detail})")));
                return true;
            case "sg-continue": S.Suggestions.Places(withPinned: true)[count].Run(); return true;
            default: return false;
        }
    }
}
#endif
