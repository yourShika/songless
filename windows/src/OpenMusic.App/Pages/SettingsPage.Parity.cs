using System.Text.Json;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>The iPhone's settings ported for parity: Shortcuts &amp; Links (the songless:// commands), Downloads, Play
/// from SoundCloud Instead, Keep Screen On, the YouTube cookie fallback, the backup's extra keys, About's links.</summary>
public sealed partial class SettingsPage
{
    // MARK: Shortcuts & Links

    /// <summary>The songless:// links a desktop shortcut, a hotkey tool or a Stream Deck can open (iOS
    /// <c>ShortcutsHelpPage</c>). Clicking one copies it.</summary>
    private void BuildShortcutsPage()
    {
        foreach (var (link, what) in SonglessCommand.Help)
        {
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(new TextBlock { Text = T(what), TextWrapping = TextWrapping.Wrap });
            text.Children.Add(new TextBlock
            {
                Text = link, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12,
                Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), IsTextSelectionEnabled = true,
            });
            var row = new Button
            {
                Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(16, 10, 16, 10), CornerRadius = new CornerRadius(6),
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"], BorderThickness = new Thickness(1),
            };
            ToolTipService.SetToolTip(row, T("Copy"));
            AutomationProperties.SetName(row, T(what));
            AutomationProperties.SetAutomationId(row, "ShortcutLink-" + link.Split('?')[0].Replace("songless://", ""));
            row.Click += (_, _) =>
            {
                var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
                data.SetText(link);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
                ShellPage.Current.ShowNotice(T("Copied"), InfoBarSeverity.Success);
            };
            Body.Children.Add(row);
        }
        Body.Children.Add(new TextBlock
        {
            Text = T("Put one of these links in a desktop shortcut, a hotkey tool, a Stream Deck button or a browser bookmark: opening it runs the command in Songless. Play, pause, next, previous and Like leave the window where it is. Click a link to copy it."),
            Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 8, 4, 0),
        });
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
        Body.Children.Add(Card("\uEB51", T("Download Liked Songs"),
            T("Saves every song you like, and the ones you liked before, from all signed-in services, a few at a time. Spotify songs are saved from YouTube Music, as Spotify's own audio can't be saved."),
            Toggle(center.DownloadLiked, on => center.DownloadLiked = on, "DownloadLikedSwitch")));
        var store = center.Store;
        Body.Children.Add(Card("\uE8B7", T("Storage Used"), $"{DownloadCenter.FormatBytes(store.TotalBytes)} · {F("{0} songs", store.Count)}",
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
                Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0, 4, 0),
            });
        }
        var removeAll = Plain(T("Remove All Downloads"), "SettingsRemoveAllDownloads", async () =>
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
        removeCard.Margin = new Thickness(0, 16, 0, 0);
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
                message.Text = e.Message;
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

    /// <summary>Windows' Flow choices in a backup. The iPhone keeps them as data, which its backup leaves out, so they go
    /// under a key it ignores (only <c>playback.*</c>, <c>canvas.*</c> and <c>nowPlaying.cleanTitles</c> are restored there).</summary>
    private const string FlowBackupKey = "windows.flowSettings";

    /// <summary>The backup's keys beyond the first ones, under the iPhone's names where it has them.</summary>
    private static void AddParityBackupSettings(Dictionary<string, object> settings)
    {
        var v = S.Settings.Values;
        settings["playback.soundCloudStandIn"] = v.SoundCloudStandIn;
        settings["playback.keepScreenOn"] = (double)v.KeepScreenOnMinutes;
        settings["playback.flow"] = v.Flow.Flow;
        settings[TitleNoise.SettingKey] = v.CleanTitles;
        if (v.OutputDevice is { } device) settings["playback.outputDeviceUID"] = device;
        settings[FlowBackupKey] = JsonSerializer.Serialize(v.Flow, AppSettingsJson.Default.FlowSettings);
    }

    private static void ApplyParityBackupSettings(IReadOnlyDictionary<string, object> settings)
    {
        var v = S.Settings.Values;
        var flowChanged = false;
        foreach (var (key, value) in settings)
        {
            switch (key, value)
            {
                case ("playback.soundCloudStandIn", bool b): v.SoundCloudStandIn = b; break;
                case ("playback.keepScreenOn", double d): v.KeepScreenOnMinutes = (int)Math.Clamp(d, -1, 600); break;
                case (TitleNoise.SettingKey, bool b): v.CleanTitles = b; break;
                case ("playback.flow", bool b):
                    v.Flow.Flow = b;
                    flowChanged = true;
                    break;
                // An iPhone's speakers mean nothing here: only a Windows device id is taken.
                case ("playback.outputDeviceUID", string s) when s.StartsWith(@"\\?\", StringComparison.Ordinal) || s.StartsWith("{0.0.", StringComparison.Ordinal):
                    v.OutputDevice = s;
                    break;
                case (FlowBackupKey, string json):
                    try
                    {
                        if (JsonSerializer.Deserialize(json, AppSettingsJson.Default.FlowSettings) is { } flow)
                        {
                            v.Flow.Flow = flow.Flow;
                            v.Flow.FlowDefault = flow.FlowDefault;
                            v.Flow.Transitions = flow.Transitions;
                            v.Flow.PairTransitions = flow.PairTransitions;
                            v.Flow.FlowPlaylists = flow.FlowPlaylists;
                            flowChanged = true;
                        }
                    }
                    catch (JsonException e)
                    {
                        Log.Info($"backup: Flow choices unreadable ({e.Message})");
                    }
                    break;
            }
        }
        if (flowChanged) v.Flow.Changed?.Invoke();
    }

    // MARK: About

    /// <summary>The person behind Songless and the source (iOS About).</summary>
    private void AddAboutLinks()
    {
        Body.Children.Add(Card("\uE77B", T("Made by yourShika"), "github.com/yourShika",
            Plain(T("Open"), "AboutMadeBy", async () => await Windows.System.Launcher.LaunchUriAsync(new Uri("https://github.com/yourShika")))));
        Body.Children.Add(Card("\uE943", T("Source Code"),
            T("Open source under the MIT License. Songless began as a fork of OpenMusic (© 2026 The OpenMusic Authors, MIT). Lyrics come from the services or LRCLIB."),
            Plain(T("Open"), "AboutSourceCode", async () => await Windows.System.Launcher.LaunchUriAsync(new Uri("https://github.com/yourShika/songless")))));
    }
}
