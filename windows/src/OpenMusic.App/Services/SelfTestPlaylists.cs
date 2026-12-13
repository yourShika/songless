#if DEBUG
using System.Globalization;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Services;

/// <summary>Debug self-test commands for folders, pins, smart and linked playlists, Sort for Flow and Clean Up.</summary>
internal static partial class SelfTestPlaylists
{
    public static async Task<bool> Run(string command, string arg)
    {
        var folders = App.Services.Folders;
        switch (command)
        {
            case "demo-folders":
                // Three folders (the last one empty), a pinned playlist of a service and a pinned album.
                var all = await AllAsync();
                var road = folders.Create(arg.Length > 0 ? arg : "Road Trip")!;
                var work = folders.Create("Work")!;
                folders.Create("Someday");
                PlaylistPlaces.Put([.. all.Where((_, i) => i % 3 == 0)], road.Id);
                PlaylistPlaces.Put([.. all.Where((_, i) => i % 3 == 1)], work.Id);
                PlaylistPlaces.SetOpen(work.Id, false);
                PlaylistPlaces.SetPinned(all[^1], true);
                PlaylistPlaces.SetPinned(ListedPlaylist.Of(App.Services.Mock!.Catalog.Albums[0]), true);
                return true;
            case "folder-open":
                // "folder-open <name> on|off"
                PlaylistPlaces.SetOpen(Folder(arg[..arg.LastIndexOf(' ')]).Id, arg.EndsWith(" on", StringComparison.Ordinal));
                return true;
            case "folder-move":
                // "folder-move <title>|<folder>": out of its folder without one.
                var words = arg.Split('|');
                MediaMenus.MoveToFolder(await PlaylistAsync(words[0]), words.Length > 1 ? Folder(words[1]).Id : null);
                return true;
            case "folder-remove": MediaMenus.DeleteFolder(Folder(arg)); return true;
            case "pin": PlaylistPlaces.SetPinned(await PlaylistAsync(arg), true); return true;
            case "unpin": PlaylistPlaces.SetPinned(await PlaylistAsync(arg), false); return true;
            case "pin-move":
                // "pin-move <from> <to>"
                var places = arg.Split(' ').Select(n => int.Parse(n, CultureInfo.InvariantCulture)).ToList();
                PlaylistPlaces.MovePin(PlaylistPlaces.Pins[places[0]].Id, places[1]);
                return true;
            case "places":
                var shelf = PlaylistPlaces.Arrange(await LibraryAsync());
                Log.Info($"selftest: places pinned [{Titles(shelf.Pinned)}] {string.Join(" ", shelf.Folders.Select(f => $"{f.Folder.Name} [{Titles(f.Playlists)}]"))} rest [{Titles(shelf.Rest)}]");
                return true;
            case "smart":
                // "smart <example>": the editor takes that example; "smart save" makes the playlist.
                var page = (Pages.SmartPage)ShellPage.Current.ContentFrameElement.Content;
                if (arg == "save") await page.SaveAsync();
                else if (arg == "all") page.Take(new SmartRules
                {
                    All = false, Order = "random",
                    Rules = [.. Enum.GetValues<SmartKind>().Select(k => SmartRule.Of(k) with { Days = 30, Text = k == SmartKind.Service ? "spotify" : "a", From = 100, To = 400 })],
                });
                else page.Take(SmartText.Examples.First(e => e.Id == arg));
                return true;
            case "smart-elsewhere":
                // "smart-elsewhere <title>": as if another device had filled it, newest songs first.
                var theirs = SharedRecords.MixId(App.Services.Mixes.Sorted.First(m => m.Title == arg).Id);
                var records = App.Services.SharedRecords.Get(SmartRules.Shared);
                records.Set(theirs, records.Get(theirs)! with { Order = "newest", Filled = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1 }, byHand: true);
                return true;
            case "smart-fill": await App.Services.Smart.FillAllAsync(); return true;
            case "smart-normal": MediaMenus.MakeNormal(App.Services.Mixes.Sorted.First(m => m.Title == arg)); return true;
            case "mix-take":
                // "mix-take <title>": its first song.
                var mix = App.Services.Mixes.Sorted.First(m => m.Title == arg);
                MediaMenus.RemoveFromMix([mix.Tracks[0]], mix.Id);
                return true;
            case "link-make":
                // "link-make <service playlist>|ask|keep|remove"
                var (title, choice) = (arg.Split('|')[0], arg.Split('|').ElementAtOrDefault(1) ?? "ask");
                await MediaMenus.LinkAsync((await LibraryAsync()).First(p => p.Title == title).Playlist, null, Enum.Parse<LinkRemoval>(choice, ignoreCase: true), daily: true);
                return true;
            case "link-age":
                // As if the service's playlist had lost the first two songs and got the third one new since the last look.
                var linked = App.Services.Mixes.Sorted.First(m => App.Services.Links.IsLinked(m.Id));
                var link = App.Services.Links.Get(linked.Id)!;
                var other = App.Services.Mock!.Catalog.Albums[0].ProviderID;
                var extra = (await App.Services.Mock.AlbumAsync(other)).Tracks.Take(2).ToList();
                App.Services.SharedRecords.Get(PlaylistLink.Shared).Set(SharedRecords.MixId(linked.Id),
                    link with { Checked = 1, Version = null, Songs = [.. link.Songs!.Skip(1), .. extra.Select(t => t.Id)] }, byHand: true);
                App.Services.Mixes.SetTracks(linked.Id, [.. linked.Tracks.Skip(1), .. extra]);
                return true;
            case "link-options":
                // "link-options ask|keep|remove"
                MediaMenus.SetLinkOptions(App.Services.Mixes.Sorted.First(m => App.Services.Links.IsLinked(m.Id)), Enum.Parse<LinkRemoval>(arg, ignoreCase: true), daily: true);
                return true;
            case "library-kept":
                // What a pinned playlist shows before its service answered, and after that. Own playlists offer no library item.
                var pinned = await PlaylistAsync(arg);
                LibraryPlaylists.Forget();
                Say("kept", PlaylistPlaces.Arrange([]).Pinned.First(p => p.Ref == pinned.Ref));
                Say("loaded", PlaylistPlaces.Arrange(await LibraryAsync()).Pinned.First(p => p.Ref == pinned.Ref));
                return true;
                static void Say(string when, ListedPlaylist listed)
                {
                    var p = ((MediaItem.PlaylistItem)listed.Item!).Playlist;
                    Log.Info($"selftest: {when}: {listed.Title}, owner {p.Owner ?? "-"}, editable {p.IsEditable}, library {listed.InLibrary?.ToString() ?? "unknown"}, can save {MediaMenus.CanSave(listed.Item!)}");
                }
            case "library-cards":
                // The cards as they are on the page, with the menu each opens.
                foreach (var card in SelfTest.FindAll<Button>(ShellPage.Current.ContentFrameElement).Where(b => b.ContextFlyout is MenuFlyout && Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(b).Contains(arg, StringComparison.Ordinal)))
                {
                    var menu = (MenuFlyout)card.ContextFlyout;
                    menu.ShowAt(card);
                    await Task.Delay(300);
                    Log.Info($"selftest: card {Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(card)}: {string.Join(", ", menu.Items.Select(i => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(i)).Where(i => i.Length > 0))}");
                    menu.Hide();
                }
                return true;
            case "link-check": await MediaMenus.CheckLinkAsync(App.Services.Mixes.Sorted.First(m => App.Services.Links.IsLinked(m.Id))); return true;
            case "link-due": await App.Services.Links.CheckDueAsync(); return true;
            case "link-settle":
                var settled = App.Services.Mixes.Sorted.First(m => App.Services.Links.IsLinked(m.Id));
                MediaMenus.SettleGone(settled, [.. App.Services.Links.Get(settled.Id)!.Gone!.Take(int.Parse(arg, CultureInfo.InvariantCulture))]);
                return true;
            case "beats":
                // "beats <title>": as if Flow had measured all but the last two songs.
                var beats = (Dictionary<string, FlowInfo>)typeof(FlowAnalyzer).GetField("_results", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .GetValue(App.Services.FlowAnalyzer)!;
                foreach (var (t, n) in App.Services.Mixes.Sorted.First(m => m.Title == arg).Tracks.SkipLast(2).Select((t, n) => (t, n)))
                {
                    BeatGrid Grid(double bpm) => new() { Bpm = bpm, Confidence = 1, Energy = [0.3f + n % 5 * 0.1f] };
                    beats[t.Id] = new FlowInfo { Intro = Grid(90 + n * 37 % 60), Tail = Grid(90 + n * 37 % 60 + n % 3) };
                }
                return true;
            case "floworder": MediaMenus.SortForFlow(App.Services.Mixes.Sorted.First(m => m.Title == arg)); return true;
            case "floworder-apply": ((Pages.FlowOrderPage)ShellPage.Current.ContentFrameElement.Content).Apply(); return true;
            case "tidy-demo":
                // The first songs of the playlist once more from the other services, one live, two that can't be played.
                var messy = App.Services.Mixes.Sorted.First(m => m.Title == arg);
                Track Copy(Track t, ProviderId on, string after = "", bool plays = true) => t with { Provider = on, ProviderID = t.ProviderID + "x" + on, Title = t.Title + after, IsPlayable = plays };
                App.Services.Mixes.SetTracks(messy.Id,
                [
                    .. messy.Tracks, .. messy.Tracks.Take(2).Select(t => Copy(t, ProviderId.SoundCloud)), Copy(messy.Tracks[3], ProviderId.YouTubeMusic, " (Live)"),
                    .. App.Services.Mock!.Catalog.Albums[1].ProviderID is { } album ? (await App.Services.Mock.AlbumAsync(album)).Tracks.Take(2).Select(t => Copy(t, ProviderId.Spotify, plays: false)) : [],
                ]);
                return true;
            case "tidy": ShellPage.Current.Navigate("tidy", App.Services.Mixes.Sorted.First(m => m.Title == arg).Id.ToString()); return true;
            case "tidy-search": await ((Pages.TidyPage)ShellPage.Current.ContentFrameElement.Content).SearchAsync(); return true;
            case "tidy-apply": ((Pages.TidyPage)ShellPage.Current.ContentFrameElement.Content).Apply(); return true;
            case "lists-undo": ShellPage.Current.Undo(); return true;
            case "mixes":
                foreach (var m in App.Services.Mixes.Sorted)
                    Log.Info($"selftest: mix {m.Title}: {m.Tracks.Count} songs [{string.Join(", ", m.Tracks.Take(6).Select(t => t.Title))}] {(App.Services.Smart.Get(m.Id) is { } r ? SmartText.Describe(r) + $" without {r.Without?.Count ?? 0}" : "")}{(App.Services.Links.Get(m.Id) is { } l ? $" link {l.Removed} {l.Songs?.Count} gone {l.Gone?.Count ?? 0}" : "")}");
                return true;
            default:
                return false;
        }
        static string Titles(IEnumerable<ListedPlaylist> some) => string.Join(", ", some.Select(p => p.Title));
    }

    private static PlaylistFolder Folder(string name) => App.Services.Folders.All.First(f => f.Name == name);

    private static async Task<List<MediaItem.PlaylistItem>> LibraryAsync()
    {
        var all = new List<MediaItem.PlaylistItem>();
        foreach (var service in LibraryPlaylists.Services) all.AddRange(await LibraryPlaylists.LoadAsync(service));
        return all;
    }

    private static async Task<List<ListedPlaylist>> AllAsync() =>
        [.. App.Services.Mixes.Sorted.Select(ListedPlaylist.Of), .. (await LibraryAsync()).Select(p => ListedPlaylist.Of(p.Playlist))];

    private static async Task<ListedPlaylist> PlaylistAsync(string title) => (await AllAsync()).First(p => p.Title == title);
}
#endif
