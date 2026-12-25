using OpenMusic.App.Pages;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Songless.Devices;

namespace OpenMusic.App.Services;

/// <summary>Whole playlists: playing one while its later pages load (the same from its page, a card and the menus),
/// loading all of it for a file or a download, and the Add to Playlist window.</summary>
public static partial class MediaMenus
{
    // MARK: Playing a service's playlist

    /// <summary>A playlist as its page has it (and keeps it): its details and the pages loaded so far. Kept too long, it's
    /// asked for again first: a card plays what's in the playlist now. When that fails, what's kept does.</summary>
    public static async Task<(Playlist, PlaylistPager)> PagerAsync(ProviderId id, string providerId)
    {
        var key = $"playlist:{AppServices.PageId(id, providerId)}";
        if (Refresh.IsDue(key))
        {
            try
            {
                return await S.Cache.LoadAsync(key, () => Load(fresh: true));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Log.Info($"playlist: couldn't ask again, the kept one is used: {Log.Redact(e.Message)}");
            }
        }
        return await S.Cache.GetAsync(key, () => Load(fresh: false));

        async Task<(Playlist, PlaylistPager)> Load(bool fresh)
        {
            var detail = await P(id).KeptPlaylistAsync(providerId, fresh);
            return (detail.Playlist, new PlaylistPager(detail));
        }
    }

    /// <summary>Plays a service's playlist from a card or a menu.</summary>
    public static Task PlayPlaylistAsync(Playlist playlist, bool shuffled) => Reported(playlist.Title, async () =>
    {
        var start = S.Player.BeginStart();
        var hint = LoadingHint(start);
        Playlist info;
        PlaylistPager pager;
        try
        {
            (info, pager) = await PagerAsync(playlist.Provider, playlist.ProviderID);
        }
        catch (Exception) when (!S.Player.IsLatestStart(start))
        {
            return; // something else was started meanwhile: its error is no news
        }
        finally
        {
            hint.Cancel();
        }
        if (!S.Player.IsLatestStart(start)) return;
        await PlayPagesAsync(info, pager, shuffled: shuffled);
    });

    /// <summary>Plays the playlist whose pages <paramref name="pager"/> loads: at once with what's there, the rest goes to
    /// the end of the list as it arrives, before the songs from its front; Shuffle and a sorted list load all of it first
    /// (<see cref="PlaylistPlayback"/>).</summary>
    /// <param name="shown">The songs as its page lists them.</param>
    /// <param name="startAt">The song to start with.</param>
    /// <param name="shuffled">Null: as shuffle is set.</param>
    /// <param name="sorted">Its page shows it in another order: the songs in that order and the one to start with.</param>
    public static async Task PlayPagesAsync(Playlist playlist, PlaylistPager pager, IReadOnlyList<Track>? shown = null, int? startAt = null, bool? shuffled = null,
        Func<(IReadOnlyList<Track> Tracks, int? StartAt)>? sorted = null)
    {
        var service = P(playlist.Provider);
        Task<Page<Track>> Fetch(string token, CancellationToken ct) => service.KeptTracksAsync(token, ct);
        if (pager.Continuation is not null && (sorted is not null || (shuffled == true && startAt is null)))
            Shell.ShowNotice(Strings.F(sorted is not null ? "Loading all of “{0}” to sort it…" : "Loading all of “{0}” to shuffle it…", playlist.Title), InfoBarSeverity.Informational);
        var result = await PlaylistPlayback.PlayAsync(S.Player, pager, Fetch, PlaybackContext.ForPlaylist(playlist), shown, startAt, shuffled, sorted);
        while (result.Result == PlaylistPlayback.Result.Partial)
        {
            Log.Info($"playlist: {pager.Tracks.Count} of {pager.EntryTotal} songs loaded: {Log.Redact(pager.Error ?? "")}");
            // What's there plays; Try Again adds the rest to it.
            var again = new TaskCompletionSource();
            Shell.ShowPageError(OnlySome(pager), LoadFailure(pager), T("Try Again"), () =>
            {
                again.TrySetResult();
                return Task.CompletedTask;
            });
            await again.Task;
            result = await PlaylistPlayback.ContinueAsync(S.Player, pager, Fetch, PlaybackContext.ForPlaylist(playlist), result);
        }
    }

    /// <summary>"Only 300 of 900 songs loaded".</summary>
    private static string OnlySome(PlaylistPager pager) =>
        pager.KnownTotal is { } total && total > pager.Tracks.Count
            ? Strings.F("Only {0} of {1} songs loaded", pager.Tracks.Count, total)
            : Strings.F("Only the first {0} songs loaded", pager.Tracks.Count);

    private static string LoadFailure(PlaylistPager pager) =>
        !DownloadCenter.Shared.IsOnline ? T("Check your internet connection.") : pager.Error ?? T("The playlist is longer than this.");

    /// <summary>Every song of a playlist, for Play Next, Add to Queue, a file or a download. When loading stops halfway it
    /// asks: try again (it goes on where it stopped), go on with the songs there are, or leave it. Null: left.</summary>
    private static async Task<IReadOnlyList<Track>?> WholeAsync(Playlist playlist, PlaylistPager pager, Func<string, CancellationToken, Task<Page<Track>>> fetch,
        int maxPages = PlaylistPager.MaxPages)
    {
        pager.ClearError();
        while (!await pager.LoadRestAsync(fetch, maxPages))
        {
            // The most that is ever queued at once: enough for that.
            if (pager.Error is null && maxPages < PlaylistPager.MaxPages) break;
            Log.Info($"playlist: {pager.Tracks.Count} of {pager.EntryTotal} songs loaded: {Log.Redact(pager.Error ?? "limit")}");
            var dialog = new ContentDialog
            {
                Title = OnlySome(pager),
                Content = new TextBlock
                {
                    Text = LoadFailure(pager) + "\n\n" + Strings.F("Songs of “{0}” are missing. Go on with the songs loaded so far?", playlist.Title),
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = pager.Error is null ? "" : T("Try Again"),
                SecondaryButtonText = Strings.F("Use {0} Songs", pager.Tracks.Count),
                CloseButtonText = T("Cancel"),
                DefaultButton = pager.Error is null ? ContentDialogButton.Close : ContentDialogButton.Primary,
            };
            AutomationProperties.SetAutomationId(dialog, "PartialPlaylist");
            switch (await Dialogs.ShowAsync(dialog))
            {
                case ContentDialogResult.Primary:
                    pager.ClearError();
                    continue;
                case ContentDialogResult.Secondary:
                    return pager.Tracks;
                default:
                    return null;
            }
        }
        return pager.Tracks;
    }

    /// <summary>Runs a menu's action that loads something first; a failure is said instead of lost.</summary>
    private static async Task Reported(string what, Func<Task> run)
    {
        try
        {
            await run();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            Log.Info($"menu: couldn't load what it needs: {Log.Redact(e.Message)}");
            Shell.ShowNotice(Strings.F("Couldn't load {0}. {1}", what, e.Message), InfoBarSeverity.Error);
        }
    }

    // MARK: Add to Playlist

    /// <summary>One place songs can go: a Songless playlist, or one of the listener's on the songs' service.</summary>
    private sealed record Target(string Key, string Title, Mix? Mix, Playlist? Playlist);

    /// <summary>So many playlists fit the menu; with more it shows these (the last used first) and All Playlists…</summary>
    private const int MenuPlaylists = 10;

    private static List<Target> Targets(IMusicProvider? service) =>
    [
        .. S.Mixes.Sorted.Where(m => TakesSongs(m.Id)).Select(m => new Target("mix:" + m.Id, m.Title, m, null)),
        .. service is null ? [] : LibraryPlaylists.Known(service.Id).Where(p => p.IsEditable)
            .Select(p => new Target(AppServices.PageId(p.Provider, p.ProviderID), p.Title, null, p)),
    ];

    /// <summary>The playlists the menu lists: all of them when they fit, else the last used ones, then the first in
    /// Library's order.</summary>
    private static List<Target> MenuTargets(List<Target> all)
    {
        if (all.Count <= MenuPlaylists) return all;
        // After the last used ones, some of Songless's and some of the service's.
        var mixes = all.Where(t => t.Mix is not null).ToList();
        var others = all.Where(t => t.Mix is null).ToList();
        var rest = mixes.Select((t, i) => (t, i)).Concat(others.Select((t, i) => (t, i))).OrderBy(x => x.i).Select(x => x.t);
        var picked = S.Settings.Values.RecentPlaylists.Select(key => all.FirstOrDefault(t => t.Key == key)).OfType<Target>().Concat(rest).Distinct().Take(MenuPlaylists);
        // Songless's first, then the service's, as the menu's two groups show them.
        return [.. picked.OrderBy(t => t.Mix is null)];
    }

    private static void Used(Target target) => Used(target.Key);

    /// <summary>Songs went into this Songless playlist another way (Add Songs on its page).</summary>
    internal static void UsedMix(Guid mix) => Used("mix:" + mix);

    private static void Used(string key)
    {
        var recent = S.Settings.Values.RecentPlaylists;
        if (recent.FirstOrDefault() == key) return;
        recent.Remove(key);
        recent.Insert(0, key);
        if (recent.Count > MenuPlaylists) recent.RemoveRange(MenuPlaylists, recent.Count - MenuPlaylists);
        S.Settings.Save();
    }

    private static async Task AddToAsync(Target target, Func<Task<IReadOnlyList<Track>>> songs, string what, PlaylistWriteAccount? account)
    {
        if (target.Playlist is { } playlist)
        {
            Used(target);
            if (account is not null) await AddAsync(songs, playlist, account);
            return;
        }
        await Reported(what, async () =>
        {
            var list = await songs();
            if (target.Mix is not { } mix || list.Count == 0) return;
            Used(target);
            var added = S.Mixes.Add(list, mix.Id);
            S.Suggestions.Added(list);
            Shell.ShowNotice(added == 0 ? Strings.F("Already in {0}", mix.Title) : Strings.F("Added to {0}", mix.Title), InfoBarSeverity.Success);
        });
    }

    /// <summary>All Playlists…: every playlist the songs can go into, with a search box; Enter takes the first match.</summary>
    private static async Task PickPlaylistAsync(IMusicProvider? service, Func<Task<IReadOnlyList<Track>>> songs, string what, PlaylistWriteAccount? account, bool offerNew = false)
    {
        var all = Targets(service);
        var find = new TextBox { PlaceholderText = T("Find a Playlist") };
        AutomationProperties.SetName(find, T("Find a Playlist"));
        AutomationProperties.SetAutomationId(find, "PickPlaylistFind");
        var list = new ListView { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true, Height = 360 };
        AutomationProperties.SetName(list, T("Playlists"));
        AutomationProperties.SetAutomationId(list, "PickPlaylistList");
        var none = new TextBlock { Text = T("No results"), Style = Ui.Style("OpenMusicSecondaryTextStyle"), Margin = new Thickness(12, 12, 0, 0), Visibility = Visibility.Collapsed };
        Target? picked = null;
        var body = new Grid { RowSpacing = 12, Width = 420 };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition());
        body.Children.Add(find);
        Grid.SetRow(list, 1);
        body.Children.Add(list);
        Grid.SetRow(none, 1);
        body.Children.Add(none);
        var dialog = new ContentDialog { Title = T("Add to Playlist"), Content = body, CloseButtonText = T("Cancel") };
        AutomationProperties.SetAutomationId(dialog, "PickPlaylist");
        if (offerNew) dialog.PrimaryButtonText = T("New Playlist…");

        var recent = S.Settings.Values.RecentPlaylists;
        var order = recent.Select(key => all.FirstOrDefault(t => t.Key == key)).OfType<Target>().Concat(all).Distinct().ToList();
        void Fill()
        {
            var words = find.Text.Trim();
            list.Items.Clear();
            foreach (var target in order.Where(t => words.Length == 0 || Contains(t.Title, words))) list.Items.Add(Row(target));
            none.Visibility = list.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        void Pick(object? item)
        {
            if (item is not FrameworkElement { Tag: Target target }) return;
            picked = target;
            dialog.Hide();
        }
        find.TextChanged += (_, _) => Fill();
        find.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter && find.Text.Trim().Length > 0)
            {
                e.Handled = true;
                Pick(list.Items.FirstOrDefault());
            }
            else if (e.Key == Windows.System.VirtualKey.Down && list.Items.Count > 0)
            {
                e.Handled = true;
                (list.ContainerFromIndex(0) as ListViewItem)?.Focus(FocusState.Keyboard);
            }
        };
        list.ItemClick += (_, e) => Pick(e.ClickedItem);
        find.Loaded += (_, _) => find.Focus(FocusState.Programmatic);
        Fill();
        var button = await Dialogs.ShowAsync(dialog);
        if (picked is { } choice) await AddToAsync(choice, songs, what, account);
        else if (button == ContentDialogResult.Primary) await Reported(what, async () => await Shell.NewMixAsync(await songs()));

        static FrameworkElement Row(Target target)
        {
            var row = new Grid { ColumnSpacing = 12, Tag = target };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new FontIcon { Glyph = target.Mix is null ? PlaylistGlyph : MixGlyph, FontSize = 16 });
            var title = new TextBlock { Text = target.Title, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(title, 1);
            row.Children.Add(title);
            var where = target.Playlist is { } p ? p.Provider.DisplayName() : T("Songless Playlist");
            var kind = new TextBlock { Text = where, Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(kind, 2);
            row.Children.Add(kind);
            AutomationProperties.SetName(row, $"{target.Title}, {where}");
            return row;
        }

        static bool Contains(string text, string words) => System.Globalization.CultureInfo.CurrentUICulture.CompareInfo.IndexOf(text, words,
            System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0;
    }

#if DEBUG
    /// <summary>Debug self-test: All Playlists… for <paramref name="track"/>.</summary>
    public static void ShowPickPlaylist(Track track)
    {
        var service = P(track.Provider);
        _ = PickPlaylistAsync(service, () => Task.FromResult<IReadOnlyList<Track>>([track]), track.DisplayTitle, WriteAccount(service));
    }

    public static void LogPlaylistMenu(Track track) =>
        Log.Info($"selftest: playlist menu [{string.Join(", ", AddToPlaylistMenu([track], P(track.Provider), null, null, out _).Items.OfType<MenuFlyoutItem>().Select(i => i.Text))}]");
#endif
}
