using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Settings › Downloads › Smart Downloads (iOS <c>SmartDownloadsPage</c>): the switch, and once it's on what it's
/// doing, the limit with what is used of it, which songs, and the playlists.</summary>
public sealed partial class SettingsPage
{
    private static SmartDownloader Smart => DownloadCenter.Shared.Smart;

    /// <param name="alongside">Drawn again with it, when a download came or went.</param>
    private static FrameworkElement SmartDownloadsSection(Action alongside)
    {
        var panel = new StackPanel { Spacing = 4 };
        var options = new StackPanel { Spacing = 4 };
        var toggle = Toggle(Smart.IsOn, on => Smart.IsOn = on, "SmartDownloadsSwitch");
        AutomationProperties.SetName(toggle, T("Smart Downloads"));
        panel.Children.Add(Card("\uE945", T("Smart Downloads"),
            T("Saves songs you'll probably want to hear, one every few minutes, and only on a connection that isn't metered. When the limit is reached, songs saved this way make room for others. Songs you download yourself always stay."),
            toggle, "SmartDownloadsCard"));
        panel.Children.Add(options);

        // The limit, what is used of it and what it's doing.
        var used = new SmartMeter();
        var limit = Combo([.. SmartDownloads.Limits.Select(gb => (gb.ToString(System.Globalization.CultureInfo.InvariantCulture), $"{gb} GB"))],
            Smart.Limit.ToString(System.Globalization.CultureInfo.InvariantCulture), tag => Smart.Limit = int.Parse(tag, System.Globalization.CultureInfo.InvariantCulture), "SmartDownloadsLimit");
        limit.MinWidth = 110;
        AutomationProperties.SetName(limit, T("Limit"));
        // Also while only a kept smart playlist is saved.
        var limitCard = Card("\uEDA2", T("Limit"), used, limit);
        panel.Children.Insert(1, limitCard);

        var chosen = new TextBlock { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap };
        var choose = Plain(T("Choose…"), "SmartDownloadsPlaylists", ChooseSmartPlaylistsAsync);
        var sources = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var (source, text) in new[]
        {
            (SmartDownloads.Next, T("What Plays Next")), (SmartDownloads.Played, T("Most Played Songs")), (SmartDownloads.DailyMix, T("Your Mix")),
            (SmartDownloads.Liked, T("Newest Liked Songs")), (SmartDownloads.Playlists, T("Chosen Playlists")),
        })
        {
            // Your Mix only while it is made (Settings › Suggestions).
            if (source == SmartDownloads.DailyMix && !S.Settings.Values.DailyMix) continue;
            var box = new CheckBox { Content = text, IsChecked = Smart.Sources.Contains(source) };
            AutomationProperties.SetAutomationId(box, "SmartSource-" + source);
            box.Click += (_, _) => Smart.SetSource(source, box.IsChecked == true);
            sources.Children.Add(box);
        }
        options.Children.Add(Card("\uE8FD", T("Songs to Keep"), sources, null));
        var playlists = Card("\uE142", T("Chosen Playlists"), chosen, choose);
        options.Children.Add(playlists);

        var remove = Card("\uE74D", T("Remove Smart Downloads"), "", Plain(T("Remove All…"), "SmartDownloadsRemove", async () =>
        {
            var dialog = new ContentDialog
            {
                Title = T("Remove Smart Downloads?"),
                Content = T("The songs saved this way are deleted, and Smart Downloads is turned off. Songs you downloaded yourself stay."),
                PrimaryButtonText = T("Remove Smart Downloads"), CloseButtonText = T("Cancel"), DefaultButton = ContentDialogButton.Close,
            };
            if (await Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary) Smart.RemoveAll();
        }));
        panel.Children.Add(remove);

        void Draw()
        {
            if (toggle.IsOn != Smart.IsOn) toggle.IsOn = Smart.IsOn;
            options.Visibility = Smart.IsOn ? Visibility.Visible : Visibility.Collapsed;
            limitCard.Visibility = Smart.Runs ? Visibility.Visible : Visibility.Collapsed;
            remove.Visibility = Smart.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            playlists.Visibility = Smart.Sources.Contains(SmartDownloads.Playlists) ? Visibility.Visible : Visibility.Collapsed;
            chosen.Text = T("Their most played, liked and newest songs.") + "\n"
                + (Smart.Playlists.Count == 0 ? T("No playlists chosen") : string.Join(", ", Smart.Playlists.Select(p => p.Title)));
            used.Draw();
            alongside();
        }
        void Redraw() => panel.DispatcherQueue.TryEnqueue(Draw);
        panel.Loaded += (_, _) => DownloadCenter.Shared.Changed += Redraw;
        panel.Unloaded += (_, _) => DownloadCenter.Shared.Changed -= Redraw;
        Draw();
        return panel;
    }

    /// <summary>The listener's Songless playlists and the ones on the services, with a check mark each.</summary>
    internal static async Task ChooseSmartPlaylistsAsync()
    {
        var chosen = Smart.Playlists.ToDictionary(p => p.Id);
        var list = new StackPanel { MinWidth = 320 };
        void Add(string title, IEnumerable<KeptCollection> playlists)
        {
            var any = false;
            foreach (var playlist in playlists)
            {
                if (!any) list.Children.Add(Header(title));
                any = true;
                var box = new CheckBox { Content = new TextBlock { Text = playlist.Title, TextTrimming = TextTrimming.CharacterEllipsis }, IsChecked = chosen.ContainsKey(playlist.Id), HorizontalAlignment = HorizontalAlignment.Stretch };
                AutomationProperties.SetName(box, playlist.Title);
                box.Click += (_, _) =>
                {
                    if (box.IsChecked == true) chosen[playlist.Id] = playlist;
                    else chosen.Remove(playlist.Id);
                };
                list.Children.Add(box);
            }
        }
        var dialog = new ContentDialog
        {
            Title = T("Choose Playlists"),
            Content = new ScrollViewer { Content = list, MaxHeight = 440, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 16, 0) },
            PrimaryButtonText = T("Done"), CloseButtonText = T("Cancel"), DefaultButton = ContentDialogButton.Primary,
        };
        AutomationProperties.SetAutomationId(dialog, "SmartPlaylistsDialog");
        var mixes = S.Mixes.Sorted.Select(KeptCollection.Of).Where(DownloadCenter.Shared.CanStayDownloaded).ToList();
        Add(T("Songless Playlists"), mixes);
        var wait = new ProgressRing { IsActive = true, Width = 20, Height = 20, Margin = new Thickness(0, 12, 0, 12) };
        AutomationProperties.SetName(wait, T("Loading…"));
        list.Children.Add(wait);
        async Task LoadAsync()
        {
            var listed = mixes.Select(m => m.Id).ToHashSet();
            foreach (var service in LibraryPlaylists.Services)
            {
                List<KeptCollection> playlists = [];
                try
                {
                    var found = (await LibraryPlaylists.LoadAsync(service)).Concat(await LibraryPlaylists.LoadMoreAsync(service));
                    playlists = [.. found.Select(p => KeptCollection.Of(p.Playlist)).DistinctBy(p => p.Id)];
                }
                catch (Exception e)
                {
                    Log.Info($"smart downloads: playlists of {service.Id.RawValue()}: {Log.Redact(e.Message)}");
                }
                // One that was chosen and isn't listed (the service couldn't be asked, or it left the library) can still be taken out.
                playlists.AddRange(Smart.Playlists.Where(p => p.Service == service.Id && playlists.All(l => l.Id != p.Id)));
                listed.UnionWith(playlists.Select(p => p.Id));
                list.Children.Remove(wait);
                Add(service.Id.DisplayName(), playlists);
                list.Children.Add(wait);
            }
            list.Children.Remove(wait);
            Add(T("Chosen Playlists"), Smart.Playlists.Where(p => !listed.Contains(p.Id)));
            if (list.Children.Count == 0) list.Children.Add(new TextBlock { Text = T("No Playlists"), Style = Ui.Style("OpenMusicSecondaryTextStyle") });
        }
        _ = LoadAsync();
        if (await Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary) Smart.SetPlaylists(chosen.Values);
    }
}

/// <summary>What Smart Downloads use of their limit, as a bar, and what they're doing.</summary>
internal sealed partial class SmartMeter : StackPanel
{
    private readonly ProgressBar _bar = new() { Maximum = 1, Margin = new Thickness(0, 6, 0, 4) };
    private readonly TextBlock _text = new() { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap };

    public SmartMeter()
    {
        Children.Add(_bar);
        Children.Add(_text);
        AutomationProperties.SetName(_bar, T("Smart Downloads"));
        AutomationProperties.SetAutomationId(_text, "SmartDownloadsStatus");
        AutomationProperties.SetLiveSetting(_text, AutomationLiveSetting.Polite);
    }

    public void Draw()
    {
        var smart = DownloadCenter.Shared.Smart;
        var bytes = smart.Bytes;
        _bar.Value = Math.Min(1, (double)bytes / smart.LimitBytes);
        var text = F("{0} of {1} used", DownloadCenter.FormatBytes(bytes), $"{smart.Limit} GB");
        if (smart.Count > 0) text += " · " + (smart.Count == 1 ? T("1 song") : F("{0} songs", smart.Count));
        if (Words(smart) is { Length: > 0 } words) text += "\n" + words;
        if (_text.Text != text) _text.Text = text;
    }

    /// <summary>What it's doing or waiting for; empty when it's off.</summary>
    public static string Words(SmartDownloader smart)
    {
        var (state, detail) = smart.Status;
        return state switch
        {
            SmartDownloader.State.Offline => T("Waiting for the internet connection"),
            SmartDownloader.State.Metered => T("Waits for a connection that isn't metered"),
            SmartDownloader.State.Battery => T("Waits until the battery is charging or above 30%"),
            SmartDownloader.State.Game => T("Waits until the game is over"),
            SmartDownloader.State.BotCheck => F("YouTube asked for a break. It goes on at {0} or later.", detail),
            SmartDownloader.State.Resting => F("Paused until {0}", detail),
            SmartDownloader.State.Busy => T("Your own downloads go first"),
            SmartDownloader.State.Loading => F("Saving “{0}”", detail),
            SmartDownloader.State.Waiting => detail.Length > 0 ? F("Next song at {0}", detail) : T("Getting ready"),
            SmartDownloader.State.UpToDate => T("Everything is up to date"),
            SmartDownloader.State.Nothing => T("Nothing to save yet. Play or like songs, or choose playlists."),
            SmartDownloader.State.NoSpace => T("Not enough free storage. 2 GB always stay free."),
            _ => "",
        };
    }
}
