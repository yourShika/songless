using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core.Library;
using static OpenMusic.App.Pages.PageParts;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Your Files › Folders: where the songs come from, looking things up online, files that weren't taken and why, and songs
/// removed from Songless.</summary>
public sealed partial class OwnFilesPage
{
    private const int MostLines = 100;

    private string _shownFolders = "";

    private async Task DrawFoldersAsync(IReadOnlyList<OwnSong> songs)
    {
        var library = Own.Library;
        var roots = library.Roots.Where(r => r.Kind == OwnRoot.Folder).ToList();
        var counts = await Task.Run(() => songs.SelectMany(s => s.Places.Select(p => p.Root).Distinct()).GroupBy(r => r).ToDictionary(g => g.Key, g => g.Count()));
        var refused = library.Refused.OrderBy(r => r.Why).ThenBy(r => r.Place.Root).ThenBy(r => r.Place.Path, StringComparer.OrdinalIgnoreCase).ToList();
        var hidden = library.Hidden.ToList();
        var lacking = Own.Lacking;
        // Drawn anew only for another content: the keyboard and the place on the page stay otherwise.
        var shown = string.Join('\n', roots.Select(r => $"{r.Id}|{r.Name}|{counts.GetValueOrDefault(r.Id)}|{Own.IsAway(r)}")
            .Concat(refused.Select(r => $"{r.Place.Root}|{r.Place.Path}|{r.Why}")).Concat(hidden.Select(h => h.Id)).Append($"{Own.HasMusicFolder}|{Own.LooksUp}|{lacking}|{songs.Count}|{library.Roots.Count}"));
        if (shown == _shownFolders)
        {
            DrawLookup();
            return;
        }
        _shownFolders = shown;
        FolderList.Children.Clear();

        var check = new HyperlinkButton { Content = T("Check Now") };
        AutomationProperties.SetAutomationId(check, "OwnCheck");
        check.Click += async (_, _) => await CheckAsync();
        if (roots.Count > 0) FolderList.Children.Add(Head(T("Folders"), check, first: true));
        foreach (var root in roots)
        {
            var count = counts.GetValueOrDefault(root.Id);
            var remove = new Button { Content = T("Remove Folder") };
            AutomationProperties.SetAutomationId(remove, "OwnRemoveFolder");
            remove.Click += async (_, _) => await RemoveAsync(root, count);
            var line = Own.IsAway(root) ? T("This folder can't be reached right now.") : count > 0 || Own.Reading is not null ? Songs(count)
                : refused.Count(r => r.Place.Root == root.Id) is > 0 and var not ? F("{0} files not added", Count(not)) : T("No music in this folder.");
            var card = SettingsPage.Card(Own.IsAway(root) ? "\uE7BA" : "\uE8B7", root.Name, line, remove, "OwnFolder");
            AutomationProperties.SetName(remove, $"{T("Remove Folder")}: {root.Name}");
            ToolTipService.SetToolTip(card, root.Key);
            FolderList.Children.Add(card);
        }
        if (!Own.HasMusicFolder && OwnFiles.MusicFolder is { } music)
        {
            var add = new Button { Content = T("Add Folder…") };
            AutomationProperties.SetAutomationId(add, "OwnAddMusicFolder");
            add.Click += async (_, _) => await AddAsync([music]);
            FolderList.Children.Add(SettingsPage.Card("\uE8D6", T("Your Music Folder"), Path.GetFileName(music), add, "OwnMusicSuggestion"));
        }

        if (songs.Count > 0)
        {
            var switched = SettingsPage.Card("\uE774", T("Look Up Online"), T("Covers, lyrics and Canvas for your files. The services get title, artist, album and length, never the file."),
                SettingsPage.Toggle(Own.LooksUp, on => Own.LooksUp = on, "OwnLookupSwitch"), "OwnLookupCard");
            switched.Margin = new Thickness(0, 20, 0, 0);
            FolderList.Children.Add(switched);
            _lookup = SettingsPage.Card("\uE896", T("Get Covers and Lyrics"), " ", _fetch = new Button(), "OwnFetchCard");
            AutomationProperties.SetAutomationId(_fetch, "OwnFetch");
            _fetch.Click += (_, _) =>
            {
                if (Own.Fetching is null) _ = Own.FetchAsync();
                else Own.StopFetching();
            };
            var text = (StackPanel)_lookup.Children[1];
            _lookupText = (TextBlock)text.Children[1];
            text.Children.Add(_lookupBar = new ProgressBar { Margin = new Thickness(0, 8, 0, 2), Visibility = Visibility.Collapsed });
            FolderList.Children.Add(_lookup);
            DrawLookup();
        }

        DrawRefused(refused);
        if (hidden.Count > 0)
        {
            var show = new HyperlinkButton { Content = T("Show Again") };
            AutomationProperties.SetAutomationId(show, "OwnShowAll");
            show.Click += (_, _) => Own.Library.Show([.. Own.Library.Hidden.Select(s => s.Id)]);
            FolderList.Children.Add(Head($"{T("Hidden")} ({hidden.Count:N0})", hidden.Count > 1 ? show : null));
            foreach (var song in hidden.Take(MostLines))
            {
                var back = new Button { Content = T("Show Again") };
                AutomationProperties.SetAutomationId(back, "OwnShowAgain");
                back.Click += (_, _) => Own.Library.Show([song.Id]);
                var card = SettingsPage.Card(BrandMarks.YourFilesGlyph, song.ShownTitle, song.Track.ArtistLine, back);
                AutomationProperties.SetName(back, $"{T("Show Again")}: {song.ShownTitle}");
                FolderList.Children.Add(card);
            }
            More(hidden.Count - MostLines);
        }
    }

    private static Grid Head(string text, FrameworkElement? action = null, bool first = false)
    {
        var grid = new Grid { Margin = new Thickness(0, first ? 0 : 20, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock { Text = text, Style = Style("SubtitleTextBlockStyle"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        grid.Children.Add(title);
        if (action is null) return grid;
        Grid.SetColumn(action, 1);
        grid.Children.Add(action);
        return grid;
    }

    private void More(int count)
    {
        if (count > 0) FolderList.Children.Add(Secondary($"+ {count.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)}"));
    }

    private void DrawRefused(IReadOnlyList<OwnRefused> refused)
    {
        if (refused.Count == 0) return;
        var again = new HyperlinkButton { Content = T("Try Again") };
        AutomationProperties.SetAutomationId(again, "OwnTryAgain");
        again.Click += async (_, _) => await CheckAsync();
        FolderList.Children.Add(Head($"{T("Not Added")} ({refused.Count:N0})", again));
        var lines = 0;
        // OneDrive may keep thousands in the cloud: one line for each folder that has several.
        var cloud = refused.Where(r => r.Why == OwnRefusal.Cloud).GroupBy(r => (r.Place.Root, Folder: FolderOf(r.Place))).Where(g => g.Count() > 1).ToList();
        foreach (var folder in cloud)
        {
            if (lines++ >= MostLines) break;
            FolderList.Children.Add(SettingsPage.Card("\uE753", folder.Key.Folder, F("{0} files are only in the cloud", Count(folder.Count())), null));
        }
        var grouped = cloud.SelectMany(g => g).ToHashSet();
        var single = refused.Where(r => !grouped.Contains(r)).ToList();
        foreach (var file in single.Take(Math.Max(0, MostLines - lines)))
            FolderList.Children.Add(SettingsPage.Card(file.Why == OwnRefusal.Cloud ? "\uE753" : "\uE7BA", NameOf(file.Place), OwnFiles.Why(file.Why), null));
        More(single.Count - Math.Max(0, MostLines - lines));
    }

    private static string RootName(string root) => Own.Library.Roots.FirstOrDefault(r => r.Id == root)?.Name ?? "";
    private static string NameOf(OwnPlace place) => place.Path.Length == 0 ? RootName(place.Root) : place.Path[(place.Path.LastIndexOf('/') + 1)..];
    private static string FolderOf(OwnPlace place) => place.Path.LastIndexOf('/') is > 0 and var slash ? place.Path[(place.Path.LastIndexOf('/', slash - 1) + 1)..slash] : RootName(place.Root);

    // MARK: Covers and lyrics

    private Grid? _lookup;
    private Button? _fetch;
    private TextBlock? _lookupText;
    private ProgressBar? _lookupBar;

    private void DrawLookup()
    {
        if (_lookup is null || _fetch is null || _lookupText is null || _lookupBar is null) return;
        var fetching = Own.Fetching;
        var (covers, lyrics) = Own.Lacking;
        _fetch.Content = fetching is null ? T("Get Covers and Lyrics") : T("Cancel");
        _fetch.IsEnabled = fetching is not null || Own.LooksUp && covers + lyrics > 0;
        _lookupBar.Visibility = Shown(fetching is not null);
        if (fetching is { } f)
        {
            _lookupBar.Maximum = Math.Max(1, f.Of);
            _lookupBar.Value = f.Done;
        }
        _lookupText.Text = fetching is { } now
            ? S.IsPrivateNow ? T("Paused in a Private Session.")
                : now.Until is { } until ? F("A service asked for a break. Songless goes on at {0}.", until.ToLocalTime().ToString("t", System.Globalization.CultureInfo.CurrentCulture))
                : $"{F("{0} of {1}", Count(now.Done), Count(now.Of))} · {Found(now.Covers, now.Lyrics)}"
            : !Own.LooksUp ? T("Look Up Online is off, so Songless doesn't search by itself.")
            : S.IsPrivateNow ? T("Paused in a Private Session.")
            : Own.Fetched is { } done ? done is (0, 0) ? T("No new covers or lyrics found.") : Found(done.Covers, done.Lyrics)
            : T("Canvas comes the first time you play a song.");

        static string Found(int covers, int lyrics) => F("{0} covers and {1} lyrics found", Count(covers), Count(lyrics));
    }

    private async Task RemoveAsync(OwnRoot root, int songs)
    {
        if (songs > 0)
        {
            var dialog = new ContentDialog
            {
                Title = $"{T("Remove Folder")}: {root.Name}", Content = new TextBlock { Text = T("The songs leave Your Files. The files stay where they are."), TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = T("Remove Folder"), CloseButtonText = T("Cancel"), DefaultButton = ContentDialogButton.Close,
            };
            if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        }
        Own.RemoveRoot(root.Id);
    }
}
