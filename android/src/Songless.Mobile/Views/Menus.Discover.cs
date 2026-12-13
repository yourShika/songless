using OpenMusic.Core;

namespace Songless.Mobile.Views;

public static partial class Menus
{
    /// <summary>Don't Suggest Again for a song or an artist, with Undo in the toast; Suggest Again takes it back (Settings ›
    /// Suggestions has the whole list). iOS: SuggestionMenus.swift.</summary>
    private static MenuLine? Blocking(MediaItem item)
    {
        var center = Model.Suggestions;
        return item switch
        {
            MediaItem.TrackItem { Track: var track } => Line(track.DisplayTitle, center.IsBlocked(track), () => center.Block(track), () => center.Unblock(track)),
            MediaItem.ArtistItem { Artist.Name: { Length: > 0 } name } => Line(name, center.IsBlocked(name), () => center.BlockArtist(name), () => center.UnblockArtist(name)),
            _ => null,
        };

        MenuLine Line(string name, bool blocked, Func<SuggestionCenter.Blocked?> block, Action unblock) => blocked
            ? new(L.T("Suggest Again"), "checkmark.circle", () => { unblock(); Model.Show(L.F("“%@” can be suggested again", name), "checkmark.circle.fill"); })
            : new(L.T("Don't Suggest Again"), "hand.thumbsdown", () =>
            {
                if (block() is { } done) Model.Show(L.F("“%@” won't be suggested again", name), "hand.thumbsdown.fill", () => center.Unblock(done));
                else Model.Show(L.T("The list of what isn't suggested is full. Take something off it in Settings › Suggestions."), "exclamationmark.triangle.fill");
            });
    }

    /// <summary>What Keep offers for a find: the heart, or a playlist.</summary>
    public static IReadOnlyList<MenuLine> Keep(Track song)
    {
        var item = MediaItem.Of(song);
        return Model.CanLike(song) && !Model.IsKnownLiked(song) ? [new(L.T("Like"), "heart", () => Model.ToggleLike(song)), .. AddTo(item)] : [.. AddTo(item)];
    }
}
