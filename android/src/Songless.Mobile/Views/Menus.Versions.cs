using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.Views;

public static partial class Menus
{
    /// <summary>The recordings that may play for <paramref name="song"/> (or for the song it stands in for), each with its
    /// version and length, whatever version it is: the listener may pick one Songless never takes by itself.</summary>
    public static async Task<IReadOnlyList<MenuLine>> VersionsAsync(Track song)
    {
        var lines = new List<MenuLine> { new(L.T("Version on YouTube Music"), IsHeader: true) };
        try
        {
            var copies = (await Model.StandInVersionsAsync(song)).Where(c => c.Id != SongKey.Of(song)).ToList();
            if (Model.HasStandInChoice(song)) lines.Add(new(L.T("Automatic"), "wand.and.stars", () => _ = Model.ChooseStandInAsync(null, song)));
            if (copies.Count == 0) lines.Add(new(L.T("No other versions found."), IsHeader: true));
            var own = Model.Player.SongFor(song);
            foreach (var copy in copies)
            {
                var length = copy.Duration is { } d ? TimeSpan.FromSeconds(Math.Round(d)).ToString(d >= 3600 ? @"h\:mm\:ss" : @"m\:ss") : null;
                lines.Add(new(string.Join(" · ", new[] { copy.Title, StandIns.VersionLabel(copy, own), length, copy.ArtistLine }.Where(s => !string.IsNullOrEmpty(s))), null,
                    () => _ = Model.ChooseStandInAsync(copy, song), Checked: copy.Id == song.Id));
            }
        }
        catch (Exception e) when (e is ProviderException or HttpRequestException or TaskCanceledException)
        {
            lines.Add(new(NetworkErrors.Is(e) ? AppModel.Describe(e) : L.F("%@ didn't answer.", ProviderId.YouTubeMusic.DisplayName()), IsHeader: true));
        }
        return lines;
    }

    /// <summary>The same behind a line of a song's menu.</summary>
    public static MenuLine Versions(Track song) => new(L.T("Choose Another Version"), "arrow.triangle.swap", More: () => VersionsAsync(song));
}
