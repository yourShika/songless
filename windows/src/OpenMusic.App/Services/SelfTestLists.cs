#if DEBUG
using OpenMusic.App.Controls;
using OpenMusic.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Services;

/// <summary>Debug self-test commands for lists: sorting, finding, refreshing, the state of a list.</summary>
internal static class SelfTestLists
{
    public static async Task<bool> Run(string command, string arg)
    {
        var shell = ShellPage.Current;
        var services = App.Services;
        switch (command)
        {
            case "age-cache": services.Cache.AgeAll(); return true;
            case "refresh": shell.RefreshPage(); return true;
            case "find": shell.Find(); return true;
            case "back": shell.GoBack(); return true;
            case "sort":
                // "sort title|artist|album|time|none [desc]"
                var words = arg.Split(' ');
                List().SortBy(Enum.Parse<TrackSort>(words[0], ignoreCase: true), words.Length > 1);
                return true;
            case "hover-row":
                // "hover-row <n>": the row as with the pointer on it.
                List().Rows[int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)].IsHovered = true;
                return true;
            case "play-row":
                List().PlayRowAt(int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture));
                return true;
            case "play-elsewhere":
                // "play-elsewhere <n>": the n-th row's song, as a search would start it.
                services.Player.Play([List().ShownRows[int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)].Track], context: new OpenMusic.Core.PlaybackContext(OpenMusic.Core.PlaybackContextKind.Search, "test"));
                return true;
            case "play-heard":
                // "play-heard <n>": the n-th song of the side pane's History.
                services.PlayerViewModel.PlayFromHistory(services.PlayerViewModel.History[int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)]);
                return true;
            case "press-header": HeaderOf(shell)!.Press(); return true;
            case "marks":
                // What the rows and the Play button of the page say of the song that plays.
                Log.Info($"selftest: marks {arg}: rows [{string.Join(", ", All<TrackList>(shell.ContentFrameElement).SelectMany(l => l.Rows).Where(r => r.IsCurrent).Select(r => $"{r.Index}{(r.IsPlaying ? " plays" : "")}"))}] "
                    + $"shelves [{string.Join(", ", All<ShelfView>(shell.ContentFrameElement).SelectMany(v => v.Shelf?.Tracks ?? []).Where(r => r.IsCurrent).Select(r => r.Index))}] header {HeaderOf(shell)?.Label ?? "-"}; "
                    + $"here {services.Player.State} \"{services.Player.Current?.Title}\" from {services.Player.CurrentContext?.Kind.ToString() ?? "nowhere"}, at {services.Player.CurrentIndex} of {services.Player.Queue.Count}; "
                    + $"phone {(services.Hub.TestRemote?.State is { } there ? $"{(there.IsPlaying ? "plays" : "paused")} \"{there.Track?.Title}\", at {there.Queue?.Index} of {there.Queue?.Tracks.Count}" : "-")}");
                return true;
            case "press-play":
                // "press-play <n>": the Play button on the n-th row's cover or number.
                All<RowPlay>(shell.ContentFrameElement).ElementAt(int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)).Press();
                return true;
            case "expire":
                // "expire spotify [rate|off]": its library answers as if the sign-in ended (or as if it were asked too much).
                var which = arg.Split(' ');
                var expired = (OpenMusic.Core.Mock.MockProvider)services.ProviderFor(OpenMusic.Core.ProviderIdExtensions.Parse(which[0])!.Value);
                expired.LibraryFailure = which.ElementAtOrDefault(1) switch { "off" => null, "rate" => OpenMusic.Core.ProviderException.RateLimited(), _ => OpenMusic.Core.ProviderException.NotSignedIn() };
                return true;
            case "sign-out-main": await services.Mock!.SignOutAsync(); return true;
            case "close-window":
                // As Quit in the tray: what still has to be saved is.
                App.MainWindow!.Quit();
                return true;
            case "fail-details":
                // "fail-details on|off": albums and playlists can't be loaded.
                services.Mock!.DetailFailure = arg == "off" ? null : OpenMusic.Core.ProviderException.Network("The connection was lost.");
                return true;
            case "bot-check": OpenMusic.Core.YouTubeBotCheck.Note("Sign in to confirm you're not a bot"); return true;
            case "latency":
                services.Mock!.Latency = TimeSpan.FromMilliseconds(int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture));
                return true;
            case "fail-page":
                // "fail-page [times]": the second page of the playlist songs can be taken out of fails so often.
                var long1 = services.Mock!.Catalog.Playlists.First(p => p.IsEditable);
                services.Mock.PlaylistPageFailures[$"{long1.ProviderID}|25"] = (OpenMusic.Core.ProviderException.Network("The connection was lost."), arg.Length == 0 ? 1 : int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture));
                return true;
            case "play-playlist":
                // "play-playlist [shuffle]": from its card.
                _ = MediaMenus.PlayPlaylistAsync(services.Mock!.Catalog.Playlists.First(p => p.IsEditable), arg == "shuffle");
                return true;
            case "all-tracks":
                _ = LogAllAsync(services.Mock!.Catalog.Playlists.First(p => p.IsEditable));
                return true;
            case "press-link":
                // "press-link <text>": the artist or album with this name in a row, as clicked.
                (All<RowLink>(shell.ContentFrameElement).FirstOrDefault(l => l.IsLink && l.Text == arg) ?? throw new InvalidOperationException("no such link")).Press();
                return true;
            case "delete-selected": List().DeleteSelected(); return true;
            case "pick-playlist": MediaMenus.ShowPickPlaylist(services.Player.Current!); return true;
            case "menu-playlists": MediaMenus.LogPlaylistMenu(services.Player.Current!); return true;
            case "make-mixes":
                for (var i = 1; i <= int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture); i++) services.Mixes.Create($"Playlist {i}", []);
                return true;
            case "mix-add":
                // "mix-add": the song playing goes into the first Songless playlist; "mix-add other": into the last.
                var mixes = services.Mixes.Sorted;
                services.Mixes.Add([services.Player.Current!], (arg == "other" ? mixes[^1] : mixes[0]).Id);
                return true;
            case "mix-remove":
                // "mix-remove <n>": the n-th song of the first Songless playlist.
                var first = services.Mixes.Sorted[0];
                services.Mixes.Remove(first.Tracks[int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)], first.Id);
                return true;
            case "like": await MediaMenus.SetLikedAsync(services.Player.Current!, arg != "off"); return true;
            case "list-state":
            {
                var page = shell.ContentFrameElement.Content as FrameworkElement;
                var scroller = All<ScrollViewer>(shell.ContentFrameElement).OrderByDescending(s => s.ScrollableHeight).FirstOrDefault();
                var list = All<TrackList>(shell.ContentFrameElement).FirstOrDefault();
                var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(shell.XamlRoot) as DependencyObject;
                Log.Info($"selftest: list {page?.GetType().Name} rows {list?.Rows.Count} first [{string.Join(", ", (list?.ShownRows ?? []).Take(3).Select(r => r.Title))}] "
                    + $"selected {list?.SelectedRows} scroll {scroller?.VerticalOffset:F0} queue {services.Player.Queue.Count} playing {services.Player.Current?.DisplayTitle} "
                    + $"focus {(focused is null ? "" : Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(focused))}/{focused?.GetType().Name}");
                return true;
            }
            case "select-row": List().SelectRow(int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)); return true;
            default: return false;
        }
    }

    private static ListPlayState? HeaderOf(ShellPage shell) => shell.ContentFrameElement.Content switch
    {
        Pages.AlbumPage album => album.ViewModel.PlayState,
        Pages.PlaylistPage playlist => playlist.ViewModel.PlayState,
        _ => null,
    };

    private static async Task LogAllAsync(OpenMusic.Core.Playlist playlist) =>
        Log.Info($"selftest: all tracks: {(await MediaMenus.AllTracksAsync(playlist))?.Count.ToString() ?? "left"}");

    private static TrackList List() => All<TrackList>(ShellPage.Current.ContentFrameElement).FirstOrDefault() ?? throw new InvalidOperationException("no song list");

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var deeper in All<T>(child)) yield return deeper;
        }
    }
}
#endif
