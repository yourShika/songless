using System.Text.Json;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>The iPhone's settings ported for parity: Shortcuts &amp; Links (the songless:// commands), Downloads, Play
/// from SoundCloud Instead, Keep Screen On, the YouTube cookie fallback, the backup's settings, About's links.</summary>
public sealed partial class SettingsPage
{
    // MARK: Shortcuts & Links

    /// <summary>The songless:// links a desktop shortcut, a hotkey tool or a Stream Deck can open (iOS
    /// <c>ShortcutsHelpPage</c>). Clicking one copies it.</summary>
    private void BuildShortcutsPage()
    {
        string[] titles = [T("Controls"), T("Play Music"), T("Switches")];
        for (var section = 0; section < SonglessCommand.Help.Count; section++)
        {
            Body.Children.Add(Header(titles[section]));
            foreach (var (link, what) in SonglessCommand.Help[section]) Body.Children.Add(LinkRow(link, T(what)));
        }
        // Not in the list both apps share: on the iPhone the volume belongs to iOS.
        Body.Children.Add(LinkRow("songless://volume?level=40", T("Set the volume, 0 to 100")));
        Body.Children.Add(new TextBlock
        {
            Text = T("Put one of these links in a desktop shortcut, a hotkey tool, a Stream Deck button or a browser bookmark: opening it runs the command in Songless. Controls and switches leave the window where it is. Click a link to copy it."),
            Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0),
        });
        Body.Children.Add(Header(T("Recipes")));
        Body.Children.Add(Recipe("\uE787", T("Wake up with music"), "songless://liked?shuffle=1",
            T("In Task Scheduler, create a basic task for the morning with “Start a program”. Program: explorer.exe, arguments: the link below in quotes.")));
        Body.Children.Add(Recipe("\uE708", T("Fall asleep to music"), "songless://sleep?minutes=30",
            T("Put the link in a desktop shortcut: right-click the desktop, New, Shortcut, and paste it as the location. A double-click starts the sleep timer.")));
        Body.Children.Add(Recipe("\uE765", T("One key for your favorite playlist"), "songless://playlist?name=Road%20Trip&shuffle=1",
            T("On a Stream Deck, add “Open” or “Website” and paste the link with your playlist's name (a space is %20).")));
    }

    /// <summary>A recipe: what it does, how to set it up, and its link to copy.</summary>
    private static Grid Recipe(string glyph, string title, string link, string how)
    {
        var copy = new Button { Content = T("Copy Link") };
        AutomationProperties.SetName(copy, $"{T("Copy Link")}: {title}");
        AutomationProperties.SetAutomationId(copy, "Recipe-" + link.Split('?')[0].Replace("songless://", ""));
        copy.Click += (_, _) => CopyLink(link);
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = how, Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap });
        text.Children.Add(new TextBlock
        {
            Text = link, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, TextWrapping = TextWrapping.Wrap,
            Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), IsTextSelectionEnabled = true,
        });
        return Card(glyph, title, text, copy);
    }

    private static void CopyLink(string link)
    {
        var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
        data.SetText(link);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
        ShellPage.Current.ShowNotice(T("Copied"), InfoBarSeverity.Success);
    }

    private static Button LinkRow(string link, string what)
    {
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = what, TextWrapping = TextWrapping.Wrap });
        text.Children.Add(new TextBlock
        {
            Text = link, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, TextWrapping = TextWrapping.Wrap,
            Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), IsTextSelectionEnabled = true,
        });
        var row = new Button
        {
            Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(16, 10, 16, 10), CornerRadius = new CornerRadius(6),
        }.AsCard();
        ToolTipService.SetToolTip(row, T("Copy"));
        AutomationProperties.SetName(row, what);
        AutomationProperties.SetAutomationId(row, "ShortcutLink-" + link.Split('?')[0].Replace("songless://", ""));
        row.Click += (_, _) => CopyLink(link);
        return row;
    }

    // MARK: Downloads

    private static string DownloadsSummary()
    {
        var store = DownloadCenter.Shared.Store;
        var parts = new List<string> { DownloadCenter.Shared.DownloadLiked ? T("Download Liked Songs") + ": " + T("On") : T("Download Liked Songs") + ": " + T("Off") };
        if (store.Count > 0) parts.Add(DownloadCenter.FormatBytes(store.TotalBytes));
        return string.Join(" · ", parts);
    }

    /// <summary>Settings › Downloads (iOS <c>DownloadsSettingsPage</c>).</summary>
    private void BuildDownloadsSettingsPage()
    {
        var center = DownloadCenter.Shared;
        Body.Children.Add(Card("\uE8F1", T("Saved Only"),
            T("Only downloaded songs play, as when you're offline, and nothing downloads. For a flight, abroad or when data runs short."),
            Toggle(center.SavedOnly, on => center.SavedOnly = on, "SavedOnlySwitch")));
        Body.Children.Add(Card("\uEB51", T("Download Liked Songs"),
            T("Saves every song you like, and the ones you liked before, from all signed-in services, a few at a time. Spotify songs are saved from YouTube Music, as Spotify's own audio can't be saved."),
            Toggle(center.DownloadLiked, on => center.DownloadLiked = on, "DownloadLikedSwitch")));
        var store = center.Store;
        var stored = new TextBlock { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap };
        Button? removeAll = null;
        Body.Children.Add(SmartDownloadsSection(() =>
        {
            stored.Text = $"{DownloadCenter.FormatBytes(store.TotalBytes)} · {F("{0} songs", store.Count)}";
            if (removeAll is not null) removeAll.IsEnabled = store.Count > 0 || center.Pending.Count > 0;
        }));
        Body.Children.Add(Card("\uE8B7", T("Storage Used"), stored,
            Plain(T("Show Downloads"), "SettingsShowDownloads", () =>
            {
                ShellPage.Current.Navigate("downloads");
                return Task.CompletedTask;
            })));
        if (center.Kept.Count > 0)
        {
            Body.Children.Add(Header(T("Keep Downloaded")));
            foreach (var kept in center.Kept.ToList())
            {
                var collection = kept;
                var kind = collection.Kind switch { "album" => T("Album"), "mix" => T("Songless Playlist"), _ => T("Playlist") };
                Grid? card = null;
                card = Card("\uEBD3", collection.Title, kind, Plain(T("Stop Keeping"), "StopKeeping-" + collection.ProviderID, () =>
                {
                    center.StopKeeping(collection);
                    Body.Children.Remove(card);
                    return Task.CompletedTask;
                }));
                Body.Children.Add(card);
            }
            Body.Children.Add(new TextBlock
            {
                Text = T("New songs added to these albums and playlists download by themselves."),
                Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
            });
        }
        removeAll = Plain(T("Remove All…"), "SettingsRemoveAllDownloads", async () =>
        {
            var dialog = new ContentDialog
            {
                Title = T("Remove All Downloads?"),
                Content = T("The saved songs, their lyrics and Canvas clips are deleted from this PC. Your liked songs and playlists stay."),
                PrimaryButtonText = T("Remove All Downloads"), CloseButtonText = T("Cancel"), DefaultButton = ContentDialogButton.Close,
            };
            if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
            center.RemoveAll();
            Show(_page);
        });
        removeAll.IsEnabled = store.Count > 0 || center.Pending.Count > 0;
        var removeCard = Card("\uE74D", T("Remove All Downloads"), "", removeAll);
        AutomationProperties.SetName(removeAll, T("Remove All Downloads"));
        Body.Children.Add(removeCard);
    }

    // MARK: Playback and Now Playing

    /// <summary>Play from SoundCloud Instead (iOS Settings › Playback, under When a Song Can't Play).</summary>
    private static FrameworkElement SoundCloudStandInCard()
    {
        var values = S.Settings.Values;
        return Card("\uE8AB", T("Play from SoundCloud Instead"),
            T("When YouTube can't play a song (age-restricted, blocked or removed), Songless plays the SoundCloud copy if there is one."),
            Toggle(values.SoundCloudStandIn, on => { values.SoundCloudStandIn = on; S.Settings.Save(); }, "SoundCloudStandInSwitch"));
    }

    /// <summary>SoundCloud kept for its playlists and search alone (iOS: Always Play from YouTube Music): each song plays its
    /// YouTube Music match at once, without a note.</summary>
    private static FrameworkElement SoundCloudAlwaysYouTubeCard()
    {
        var values = S.Settings.Values;
        return Card("\uE8AB", T("SoundCloud: Always Play from YouTube Music"),
            T("Songs from these services always play from YouTube Music, at once and without a note. Their playlists, albums and search stay."),
            Toggle(values.SoundCloudAlwaysYouTube, on => { values.SoundCloudAlwaysYouTube = on; S.Settings.Save(); }, "SoundCloudAlwaysYouTubeSwitch"));
    }

    /// <summary>Main Service and Only This Service (iOS the same; <see cref="OpenMusic.Core.Library.MainService"/>).</summary>
    private static List<FrameworkElement> MainServiceCards()
    {
        var values = S.Settings.Values;
        var caption = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = Ui.Style("OpenMusicSecondaryCaptionStyle") };
        var only = Card("\uE71C", T("Only This Service"), caption, Toggle(values.OnlyMainService, on =>
        {
            values.OnlyMainService = on;
            S.Settings.Save();
            S.MainServiceChanged();
        }, "OnlyMainServiceSwitch"));
        void Describe()
        {
            only.Visibility = values.MainService.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            caption.Text = T("Home, New, search and suggestions show only this service. Your playlists, library, history and downloads stay.") + "\n"
                + (values.MainService == ProviderId.Spotify.RawValue()
                    ? values.SpotifyPlayback == "youtube" ? T("Every song plays from where it does now: Spotify's from YouTube Music, the others from their own service.") : T("Songs from YouTube Music and SoundCloud still play from there. Spotify needs Premium, and Flow, Crossfade and the equalizer don't reach it.")
                    : T("Songs from other services play from here when it has them, otherwise from their own service."));
        }
        Describe();
        List<(string, string)> services = [(OpenMusic.Core.Library.MainService.AllServices, T("All Services")), .. S.Providers.Select(p => (p.Id.RawValue(), p.Id.DisplayName()))];
        var main = Combo(services, OpenMusic.Core.Library.MainService.Valid(values.MainService), tag =>
        {
            if (values.MainService == tag) return;
            values.MainService = tag;
            S.Settings.Save();
            Describe();
            S.MainServiceChanged();
        }, "MainServiceBox");
        return [Card("\uE8D6", T("Main Service"), T("A song that several services have shows as this one's."), main), only];
    }

    /// <summary>Keep Played Songs (iOS the same): how much of what was played stays on this PC, and emptying it.</summary>
    private static FrameworkElement PlayedSongsCard()
    {
        var songs = S.Played;
        var used = new TextBlock { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap };
        var pick = new ComboBox { MinWidth = 120 };
        AutomationProperties.SetAutomationId(pick, "PlayedSongsLimit");
        AutomationProperties.SetName(pick, T("Keep Played Songs"));
        var limits = PlayedSongs.Limits.Union([S.Settings.Values.PlayedSongsLimit]).Order().ToList();
        foreach (var limit in limits) pick.Items.Add(PlayedSongs.Label(limit, T("Off")));
        pick.SelectedIndex = limits.IndexOf(S.Settings.Values.PlayedSongsLimit);
        Button? clear = null;
        void Count()
        {
            used.Text = T("A YouTube Music song you play again comes from this device instead of YouTube. YouTube then blocks this network less often, and these songs also play while it does or while you're offline.")
                + "\n" + F("{0} songs", songs.Count) + " · " + DownloadCenter.FormatBytes(songs.TotalBytes);
            if (clear is not null) clear.IsEnabled = songs.Count > 0;
        }
        pick.SelectionChanged += (_, _) =>
        {
            if (pick.SelectedIndex < 0) return;
            S.Settings.Values.PlayedSongsLimit = limits[pick.SelectedIndex];
            S.Settings.Save();
            songs.Limit = limits[pick.SelectedIndex] * PlayedSongs.Megabyte;
            Count();
        };
        clear = Plain(T("Clear"), "PlayedSongsClear", () =>
        {
            songs.Clear();
            Count();
            return Task.CompletedTask;
        });
        Count();
        return Card("\uE81C", T("Keep Played Songs"), used,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { pick, clear } });
    }

    /// <summary>Keep Screen On (iOS ScreenKeeper): the display stays awake while Now Playing or full-screen lyrics is open
    /// and music plays.</summary>
    private static FrameworkElement KeepScreenOnCard()
    {
        var values = S.Settings.Values;
        return Card("\uE7F4", T("Keep Screen On"),
            T("While Now Playing or full-screen lyrics is open and music plays, the screen doesn't turn off."),
            Toggle(values.KeepScreenOnMinutes != 0, on =>
            {
                // On keeps an iPhone's minutes from a backup; the iPhone reads -1 as "always while playing".
                values.KeepScreenOnMinutes = on ? (values.KeepScreenOnMinutes != 0 ? values.KeepScreenOnMinutes : -1) : 0;
                S.Settings.Save();
            }, "KeepScreenOnSwitch"));
    }

    // MARK: YouTube cookie

    /// <summary>Settings › Services › Advanced: sign in to YouTube Music with a Cookie header from a signed-in browser
    /// (iOS <c>YTMSettingsView</c>), for when the sign-in window can't.</summary>
    private static FrameworkElement CookieSignIn()
    {
        var youtube = S.YouTube;
        var signedIn = youtube?.AuthStatus.IsSignedIn == true;
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        panel.Children.Add(new TextBlock { Text = signedIn ? T("Replace with a browser cookie") : T("Sign in with a browser cookie"), Style = Ui.Style("BodyStrongTextBlockStyle") });
        panel.Children.Add(new TextBlock
        {
            Text = T("In a browser signed in to music.youtube.com, open the developer tools, copy the Cookie request header from any request to music.youtube.com, and paste it here. It's stored only on this PC, encrypted for your Windows account."),
            Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap,
        });
        var box = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70, MaxHeight = 140,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, PlaceholderText = "SAPISID=…; SID=…",
            IsSpellCheckEnabled = false,
        };
        AutomationProperties.SetAutomationId(box, "YouTubeCookieBox");
        AutomationProperties.SetName(box, T("Cookie"));
        var message = new TextBlock { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var use = new Button { Content = T("Use Cookie"), IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetAutomationId(use, "YouTubeUseCookie");
        box.TextChanged += (_, _) => use.IsEnabled = youtube is not null && box.Text.Trim().Length > 0;
        use.Click += async (_, _) =>
        {
            if (youtube is null) return;
            use.IsEnabled = false;
            message.Text = "";
            try
            {
                await youtube.SignInWithCookieHeaderAsync(box.Text.Trim());
                box.Text = "";
                message.Text = T("Signed in.");
            }
            catch (Exception e)
            {
                message.Text = Strings.Error(e);
            }
            use.IsEnabled = box.Text.Trim().Length > 0;
        };
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(message);
        Grid.SetColumn(use, 1);
        row.Children.Add(use);
        panel.Children.Add(box);
        panel.Children.Add(row);
        panel.Children.Add(new TextBlock
        {
            Text = T("Your account is used for your library, likes and playlists. Songs play without it, so signing in doesn't get around age limits or YouTube asking to confirm you're not a bot."),
            Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap,
        });
        return panel;
    }

    // MARK: Backup

    /// <summary>What a backup carries from this PC's stores (OpenMusic.Core's BackupSettings maps it to the keys). Flow,
    /// the equalizer and History's forgetting are the stores' own objects: a restore changes them in place.</summary>
    private static BackupState CurrentBackupState()
    {
        var v = S.Settings.Values;
        return new BackupState
        {
            Autoplay = S.Player.Autoplay,
            NormalizeVolume = S.Player.NormalizationEnabled,
            CrossfadeSeconds = v.CrossfadeSeconds,
            CrossfadeCurve = v.CrossfadeCurve,
            GaplessAlbums = v.GaplessAlbums,
            FadeOnPause = v.FadeOnPause,
            SkipSilence = v.SkipSilence,
            SoftNext = v.SoftNext,
            SleepTimerMinutes = v.SleepTimerMinutes,
            Volume = S.Player.Volume,
            OutputDevice = v.OutputDevice,
            YouTubeStandIn = v.SpotifyFallback,
            SoundCloudStandIn = v.SoundCloudStandIn,
            KeepScreenOnMinutes = v.KeepScreenOnMinutes,
            Canvas = v.Canvas,
            CanvasChoices = CanvasVideos.BackupChoices(),
            FlowMarker = v.FlowMarker,
            Flow = v.Flow,
            SongColoredProgress = v.SongColoredProgress,
            CleanTitles = v.CleanTitles,
            LyricsStyle = v.LyricsStyle,
            LyricsKeep = v.LyricsKeep,
            LyricsTranslate = v.LyricsTranslate,
            LyricsTranslateTo = v.LyricsTranslateTo,
            SoundPicture = v.SoundPicture,
            LockScreenLyrics = v.LiveLyrics,
            LyricsSize = v.LyricsSize,
            LyricsAlign = v.LyricsAlign,
            ShownOnly = [.. new[] { v.SpotifyPlayback == "youtube" ? "spotify" : null, v.SoundCloudAlwaysYouTube ? "soundcloud" : null }.OfType<string>()],
            PlayedSongsLimit = v.PlayedSongsLimit,
            Accent = v.Accent,
            Equalizer = v.Equalizer,
            ContinueListening = v.ContinueListening,
            DailyMix = v.DailyMix,
            Finds = v.Finds,
            ReleaseRadar = v.ReleaseRadar,
            ReleaseNotices = v.ReleaseNotices,
            MainService = OpenMusic.Core.Library.MainService.Valid(v.MainService),
            OnlyMainService = v.OnlyMainService,
            OwnLookup = v.OwnLookup,
            SameEqualizer = v.SameEqualizer,
            SongsFromDevices = v.SongsFromDevices,
            DownloadLiked = v.DownloadLiked,
            HomeStats = v.HomeStats,
            SmartDownloads = v.SmartDownloads,
            SmartLimit = DownloadCenter.Shared.Smart.Limit,
            SmartSources = [.. DownloadCenter.Shared.Smart.Sources],
            SmartPlaylists = [.. v.SmartPlaylists],
            Kept = [.. v.KeptCollections],
            Language = v.Language,
            HistoryForgetting = v.HistoryForgetting,
            RemovedMixes = S.Mixes.Removed.ToDictionary(),
            Carried = v.BackupCarried.Select(p => (p.Key, Value: CarriedValue(p.Value)))
                .Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value!, StringComparer.Ordinal),
        };
    }

    /// <summary>A restored state back into the stores, each told so it shows and plays at once.</summary>
    private static void TakeBackupState(BackupState state)
    {
        var v = S.Settings.Values;
        S.Player.Autoplay = state.Autoplay;
        S.Player.NormalizationEnabled = state.NormalizeVolume;
        S.Player.Volume = (float)state.Volume;
        v.CrossfadeSeconds = state.CrossfadeSeconds;
        v.CrossfadeCurve = state.CrossfadeCurve;
        v.GaplessAlbums = state.GaplessAlbums;
        v.FadeOnPause = state.FadeOnPause;
        v.SkipSilence = state.SkipSilence;
        v.SoftNext = state.SoftNext;
        v.SleepTimerMinutes = state.SleepTimerMinutes;
        v.OutputDevice = state.OutputDevice;
        v.SpotifyFallback = state.YouTubeStandIn;
        v.SoundCloudStandIn = state.SoundCloudStandIn;
        v.KeepScreenOnMinutes = state.KeepScreenOnMinutes;
        v.Canvas = state.Canvas;
        v.FlowMarker = state.FlowMarker;
        v.SongColoredProgress = state.SongColoredProgress;
        v.CleanTitles = state.CleanTitles;
        v.LyricsStyle = state.LyricsStyle;
        v.LyricsKeep = state.LyricsKeep;
        v.LyricsTranslate = state.LyricsTranslate;
        v.LyricsTranslateTo = state.LyricsTranslateTo;
        v.SoundPicture = state.SoundPicture;
        v.LiveLyrics = state.LockScreenLyrics;
        v.LyricsSize = state.LyricsSize;
        v.LyricsAlign = state.LyricsAlign;
        // Spotify's "Always YouTube Music" is one of its three ways; without it, Connect (with or without YouTube Music
        // after it, as playback.youtubeStandIn says).
        if (state.ShownOnly.Contains("spotify")) v.SpotifyPlayback = "youtube";
        else if (v.SpotifyPlayback == "youtube") v.SpotifyPlayback = "connect";
        v.SoundCloudAlwaysYouTube = state.ShownOnly.Contains("soundcloud");
        v.MainService = state.MainService;
        v.OnlyMainService = state.OnlyMainService;
        v.OwnLookup = state.OwnLookup;
        v.PlayedSongsLimit = state.PlayedSongsLimit;
        S.Played.Limit = state.PlayedSongsLimit * PlayedSongs.Megabyte;
        v.Accent = state.Accent;
        v.ContinueListening = state.ContinueListening;
        v.DailyMix = state.DailyMix;
        v.Finds = state.Finds;
        v.ReleaseRadar = state.ReleaseRadar;
        v.ReleaseNotices = state.ReleaseNotices;
        v.SameEqualizer = state.SameEqualizer;
        v.SongsFromDevices = state.SongsFromDevices;
        v.Language = state.Language;
        v.HomeStats = state.HomeStats;
        v.BackupCarried = state.Carried.Select(p => (p.Key, Value: CarriedElement(p.Value)))
            .Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value!.Value, StringComparer.Ordinal);
        // Flow, the equalizer and History's forgetting were changed in place.
        CanvasVideos.TakeBackupChoices(state.CanvasChoices);
        DownloadCenter.Shared.DownloadLiked = state.DownloadLiked;
        DownloadCenter.Shared.RestoreKept(state.Kept);
        DownloadCenter.Shared.Smart.Restore(state.SmartDownloads, state.SmartLimit, state.SmartSources, state.SmartPlaylists);
        S.Mixes.MergeRemoved(state.RemovedMixes);
        S.Settings.Save(); // the player's crossfade, the engine's style and speakers, the equalizer, Canvas, the tint
        v.Flow.Changed?.Invoke();
        Controls.LyricsView.NotifyLookChanged();
        S.LiveLyrics.Update();
        S.Lyrics.SetTranslates(v.LyricsTranslate);
        AccentColor.Apply();
        S.MainServiceChanged();
    }

    private static object? CarriedValue(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => element.GetDouble(),
        JsonValueKind.String => element.GetString(),
        _ => null,
    };

    private static JsonElement? CarriedElement(object value) => value switch
    {
        bool b => JsonSerializer.SerializeToElement(b, AppSettingsJson.Default.Boolean),
        double d => JsonSerializer.SerializeToElement(d, AppSettingsJson.Default.Double),
        string s => JsonSerializer.SerializeToElement(s, AppSettingsJson.Default.String),
        _ => null,
    };

    // MARK: About

    /// <summary>The person behind Songless and the source (iOS About).</summary>
    private void AddAboutLinks()
    {
        Body.Children.Add(Card("\uE77B", T("Made by yourShika"), "github.com/yourShika",
            Plain(T("Open"), "AboutMadeBy", async () => await Windows.System.Launcher.LaunchUriAsync(new Uri("https://github.com/yourShika")))));
        Body.Children.Add(Card("\uE943", T("Source Code"),
            $"{T("Open source under the MIT License. Songless began as a fork of OpenMusic (© 2026 The OpenMusic Authors, MIT). Lyrics come from the services or LRCLIB.")} {T("Not affiliated with YouTube, Google, Spotify or SoundCloud.")}",
            Plain(T("Open"), "AboutSourceCode", async () => await Windows.System.Launcher.LaunchUriAsync(new Uri("https://github.com/yourShika/songless")))));
    }
}
