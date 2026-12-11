using System.ComponentModel;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Sync;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>
/// Settings, organized like the iPhone app's (Services, Playback, Crossfade, Now Playing, Language, Backup, Diagnostics
/// Log, About) and shown like Windows 11 Settings: a list of categories, each its own page with a breadcrumb back.
/// The parameter names the page ("crossfade"); none is the list.
/// </summary>
public sealed partial class SettingsPage : Page
{
    private readonly StackPanel AccountSection = new() { Spacing = 4 };
    private readonly StackPanel YouTubeSection = new() { Spacing = 4 };
    private bool _rebuildPending;
    private string _page = "";

    private static AppServices S => App.Services;

    public SettingsPage()
    {
        InitializeComponent();
        AutomationProperties.SetAutomationId(AccountSection, "AccountSection");
        AutomationProperties.SetAutomationId(YouTubeSection, "YouTubeSection");
        Loaded += (_, _) =>
        {
            S.Provider.PropertyChanged += Changed;
            if (S.Sync is { } sync) sync.PropertyChanged += Changed;
        };
        Unloaded += (_, _) =>
        {
            S.Provider.PropertyChanged -= Changed;
            if (S.Sync is { } sync) sync.PropertyChanged -= Changed;
            DetachUpdater(); // win-update
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        // The Sync Server's page became a part of Devices (one place for your other devices).
        _page = e.Parameter as string is "account" ? "devices" : e.Parameter as string ?? "";
        Show(_page);
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        // Sync raises often (devices' heartbeats); rebuild once per burst.
        if (_rebuildPending) return;
        _rebuildPending = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _rebuildPending = false;
            if (_page == "services") BuildYouTube();
            if (_page == "devices" && S.Sync is not null) BuildAccount();
        });
    }

    private string _accountShape = "";
    private string _youtubeShape = "";

    private sealed record Category(string Key, string Glyph, string Title, string Caption);

    private static IEnumerable<Category> Categories()
    {
        yield return new("general", "\uE770", T("General"), GeneralSummary());
        yield return new("services", "", T("Services"), T("YouTube Music and SoundCloud work without an account. Sign in to see your library and like songs."));
        yield return new("playback", "", T("Playback"), $"{T("Autoplay")}, {T("Sound Check")}, {T("When a Song Can't Play")}, {T("Sleep Timer")}");
        yield return new("crossfade", "", T("Crossfade"), CrossfadeSummary());
        yield return new("equalizer", "\uE9E9", T("Equalizer"), EqualizerSummary()); // win-eq
        yield return new("nowplaying", "", T("Now Playing"), $"{T("Canvas")}, {T("Song-Colored Progress Bar")}, {T("Keep Screen On")}");
        yield return new("downloads", "\uE896", T("Downloads"), DownloadsSummary());
        yield return new("devices", "", T("Devices"), DevicesSummary());
        yield return new("discord", "", T("Discord Status"), S.Overtone.StatusText);
        yield return new("appearance", "", T("Appearance"), T("Light, dark, or follow Windows"));
        yield return new("language", "", T("Language"), LanguageName(S.Settings.Values.Language));
        yield return new("shortcuts", "\uE71B", T("Shortcuts & Links"), T("songless:// links for desktop shortcuts, hotkeys and the Stream Deck"));
        yield return new("backup", "", T("Backup"), T("Save a backup of your playlists, history and settings as a file."));
        yield return new("log", "", T("Diagnostics Log"), T("The Diagnostics Log shows what Songless asked Spotify, YouTube and SoundCloud and what came back, to find out why a song didn't play."));
        yield return new("about", "", F("About {0}", ProductInfo.Name), F("Version {0}", ProductInfo.Version));
    }

    private static string CrossfadeSummary()
    {
        var seconds = S.Settings.Values.CrossfadeSeconds;
        return seconds <= 0 ? T("Off") : F("{0} s", (int)Math.Round(seconds)) + " · " + CurveTitle(CrossfadeCurves.Parse(S.Settings.Values.CrossfadeCurve));
    }

    private void Show(string page)
    {
        DetachUpdater(); // win-update
        Body.Children.Clear();
        var home = new Crumb("", T("Settings"));
        Crumbs.ItemsSource = page.Length == 0
            ? new[] { home }
            : new[] { home, new Crumb(page, Categories().FirstOrDefault(c => c.Key == page)?.Title ?? page) };
        Scroller.ChangeView(null, 0, null, disableAnimation: true);
        switch (page)
        {
            case "general": BuildGeneralPage(); break;
            case "services": BuildServicesPage(); break;
            case "playback": BuildPlaybackPage(); break;
            case "crossfade": BuildCrossfadePage(); break;
            case "equalizer": BuildEqualizerPage(); break; // win-eq
            case "nowplaying": BuildNowPlayingPage(); break;
            case "downloads": BuildDownloadsSettingsPage(); break;
            case "shortcuts": BuildShortcutsPage(); break;
            case "devices":
                BuildDevicesPage();
                BuildSyncSection();
                break;
            case "discord": BuildDiscordPage(); break;
            case "appearance": BuildAppearancePage(); break;
            case "language": BuildLanguagePage(); break;
            case "backup": BuildBackupPage(); break;
            case "log": BuildLogPage(); break;
            case "about": BuildAboutPage(); break;
            default: BuildHome(); break;
        }
    }

    private sealed record Crumb(string Key, string Title)
    {
        public override string ToString() => Title;
    }

    private void Crumbs_ItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Item is Crumb { Key: var key } && key != _page) ShellPage.Current.Navigate("settings", key.Length == 0 ? null : key);
    }

    private void BuildHome()
    {
        Body.Children.Add(PrivateSessionCard()); // win-n-data
        foreach (var c in Categories())
        {
            var category = c;
            var row = NavCard(category.Glyph, category.Title, category.Caption, () => ShellPage.Current.Navigate("settings", category.Key));
            AutomationProperties.SetAutomationId(row, "SettingsCategory-" + category.Key);
            Body.Children.Add(row);
        }
    }

    // MARK: Pages

    /// <summary>The Sync Server, below the hub on the Devices page, only when this PC uses one.</summary>
    private void BuildSyncSection()
    {
        if (S.Sync is null) return;
        Body.Children.Add(Header(T("Sync Server")));
        Body.Children.Add(AccountSection);
        _accountShape = "";
        BuildAccount();
    }

    private void BuildServicesPage()
    {
        Body.Children.Add(Header("YouTube Music"));
        Body.Children.Add(YouTubeSection);
        _youtubeShape = "";
        BuildYouTube();
        var stream = Combo(
            [("direct", T("Direct (Recommended)")), ("hls", T("Streaming (HLS)"))],
            S.Settings.Values.StreamPreference == "hls" ? "hls" : "direct",
            tag => { S.Settings.Values.StreamPreference = tag; S.Settings.Save(); }, "StreamBox");
        // Stream formats are for troubleshooting: tucked away under Advanced.
        var advanced = new StackPanel { Spacing = 4 };
        advanced.Children.Add(Card("", T("Stream Format"), T("Which kind of YouTube stream to try first. Applies the next time Songless starts."), stream));
        advanced.Children.Add(CookieSignIn());
        // A plain row in the expander, not a card in a card.
        var row = (Grid)advanced.Children[0];
        row.Background = null;
        row.BorderThickness = new Thickness(0);
        row.Padding = new Thickness(0);
        row.MinHeight = 0;
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        header.Children.Add(new FontIcon { Glyph = "", FontSize = 16 });
        header.Children.Add(new TextBlock { Text = T("Advanced"), VerticalAlignment = VerticalAlignment.Center });
        Body.Children.Add(new Expander
        {
            Header = header,
            Content = advanced,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MinHeight = 64,
        });
        BuildOtherServices();
    }

    /// <summary>Spotify and SoundCloud (filled in by their providers).</summary>
    partial void BuildOtherServices();

    private void BuildPlaybackPage()
    {
        var values = S.Settings.Values;
        Body.Children.Add(Card("", T("Autoplay"), T("When the queue ends, keep playing similar music."),
            Toggle(S.Player.Autoplay, on => S.Player.Autoplay = on, "AutoplaySwitch")));
        Body.Children.Add(Card("", T("Sound Check"), T("Play songs at a similar loudness."),
            Toggle(S.Player.NormalizationEnabled, on => S.Player.NormalizationEnabled = on, "SoundCheckSwitch")));
        Body.Children.Add(SleepTimerCard());
        Body.Children.Add(OutputDeviceCard());
        BuildFlowSection(); // win-flow

        // One place for what happens when a service can't play a song (it was split between here and Settings › Spotify).
        Body.Children.Add(Header(T("When a Song Can't Play")));
        var spotify = Combo(
            [
                ("fallback", T("Spotify Connect, Then YouTube Music")),
                ("connect", T("Spotify Connect Only")),
                ("youtube", T("Always YouTube Music")),
            ],
            values.SpotifyPlayback == "youtube" ? "youtube" : values.SpotifyFallback ? "fallback" : "connect",
            tag =>
            {
                values.SpotifyPlayback = tag == "youtube" ? "youtube" : "connect";
                if (tag != "youtube") values.SpotifyFallback = tag == "fallback";
                S.Settings.Save();
            },
            "SpotifyPlaybackRoute");
        Body.Children.Add(Card("", T("Spotify Songs"),
            T("Spotify Connect plays them in the Spotify app on this PC (Premium, Spotify open). YouTube Music plays each song's match there instead, matched by title, artist and length."),
            spotify));
        Body.Children.Add(Card("", T("SoundCloud Previews"), T("When SoundCloud only plays a preview (Go+), play the full song from YouTube Music."),
            Toggle(values.SoundCloudPreviewFallback ?? values.SpotifyFallback, on => { values.SoundCloudPreviewFallback = on; S.Settings.Save(); }, "SoundCloudFallbackSwitch")));
        Body.Children.Add(SoundCloudStandInCard());
    }

    /// <summary>The speakers or headphones Songless plays on (the volume panel has the same list).</summary>
    private static FrameworkElement OutputDeviceCard()
    {
        var box = new ComboBox { MinWidth = 200, MaxWidth = 320 };
        AutomationProperties.SetAutomationId(box, "OutputDeviceBox");
        AutomationProperties.SetName(box, T("Play On"));
        _ = OutputDevices.FillAsync(box);
        return Card("\uE7F5", T("Play On"), T("The speakers or headphones Songless plays on. Windows Default follows the sound settings."), box);
    }

    private FrameworkElement SleepTimerCard()
    {
        var player = S.Player;
        var options = new List<(string, string)> { ("off", T("Off")) };
        foreach (var m in new[] { 5, 10, 15, 30, 45, 60, 90 }) options.Add((m.ToString(System.Globalization.CultureInfo.InvariantCulture), F("{0} min", m)));
        options.Add(("end", T("End of Song")));
        var current = player.SleepTimer.Kind switch
        {
            SleepTimerKind.EndOfTrack => "end",
            SleepTimerKind.Off => "off",
            _ => S.Settings.Values.SleepTimerMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        var caption = new TextBlock { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap };
        void Update()
        {
            caption.Text = player.SleepTimerRemaining is { } left
                ? F("Music stops in {0}.", TimeSpan.FromSeconds(Math.Ceiling(left)).ToString(left >= 3600 ? @"h\:mm\:ss" : @"m\:ss", System.Globalization.CultureInfo.InvariantCulture))
                : player.SleepTimer.Kind == SleepTimerKind.EndOfTrack ? T("Music stops when this song ends.") : T("Stop the music after a while.");
        }
        var combo = Combo(options, current, tag =>
        {
            switch (tag)
            {
                case "off": player.CancelSleepTimer(); break;
                case "end": player.SetSleepTimerEndOfTrack(); break;
                default:
                    var minutes = int.Parse(tag, System.Globalization.CultureInfo.InvariantCulture);
                    S.Settings.Values.SleepTimerMinutes = minutes;
                    S.Settings.Save();
                    player.SetSleepTimer(minutes);
                    break;
            }
            Update();
        }, "SleepTimerBox");
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += (_, _) => Update();
        timer.Start();
        Unloaded += (_, _) => timer.Stop();
        Update();
        return Card("", T("Sleep Timer"), caption, combo);
    }

    private void BuildCrossfadePage()
    {
        var values = S.Settings.Values;
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, MinWidth = 44, TextAlignment = TextAlignment.Right };
        void Label(double v) => label.Text = v <= 0 ? T("Off") : F("{0} s", (int)Math.Round(v));
        var slider = new Slider { Minimum = 0, Maximum = PlayerController.MaxCrossfade, StepFrequency = 1, TickFrequency = 1, Value = values.CrossfadeSeconds, Width = 240, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(slider, "CrossfadeSlider");
        AutomationProperties.SetName(slider, T("Crossfade"));
        slider.ValueChanged += (_, e) =>
        {
            values.CrossfadeSeconds = e.NewValue;
            S.Settings.Save();
            Label(e.NewValue);
        };
        Label(values.CrossfadeSeconds);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { slider, label } };
        Body.Children.Add(Card("", T("Crossfade"), T("Songs blend into each other at the end."), right));

        Body.Children.Add(Header(T("Curve")));
        var curves = new Grid { ColumnSpacing = 8 };
        var current = CrossfadeCurves.Parse(values.CrossfadeCurve);
        for (var i = 0; i < CrossfadeCurves.All.Length; i++)
        {
            var curve = CrossfadeCurves.All[i];
            curves.ColumnDefinitions.Add(new ColumnDefinition());
            var radio = new RadioButton
            {
                GroupName = "Curve",
                IsChecked = curve == current,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        CurvePreview(curve),
                        new TextBlock { Text = CurveTitle(curve), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                        new TextBlock { Text = CurveDetail(curve), Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap },
                    },
                },
            };
            AutomationProperties.SetAutomationId(radio, "Curve-" + curve.RawValue());
            radio.Checked += (_, _) =>
            {
                values.CrossfadeCurve = curve.RawValue();
                S.Settings.Save();
            };
            var cell = new Border
            {
                Padding = new Thickness(14, 12, 10, 12),
                CornerRadius = new CornerRadius(6),
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                Child = radio,
            };
            Grid.SetColumn(cell, i);
            curves.Children.Add(cell);
        }
        Body.Children.Add(curves);
        Body.Children.Add(Header(T("Options")));
        Body.Children.Add(Card("", T("Gapless Albums"), T("Songs from the same album follow each other without a crossfade."),
            Toggle(values.GaplessAlbums, on => { values.GaplessAlbums = on; S.Settings.Save(); }, "GaplessSwitch")));
        Body.Children.Add(Card("", T("Fade on Play & Pause"), T("Play and pause fade in and out over a moment instead of cutting."),
            Toggle(values.FadeOnPause, on => { values.FadeOnPause = on; S.Settings.Save(); }, "FadeOnPauseSwitch")));
        Body.Children.Add(Card("\uE74F", T("Skip Silence"), T("Songs start where their sound starts, and the next song (or the crossfade) begins where a long quiet ending starts."),
            Toggle(values.SkipSilence, on => { values.SkipSilence = on; S.Settings.Save(); }, "SkipSilenceSwitch")));
    }

    /// <summary>The curve as two lines over the overlap: the next song rising (accent) and this one falling.</summary>
    private static FrameworkElement CurvePreview(CrossfadeCurve curve)
    {
        const double w = 120, h = 44;
        var canvas = new Canvas { Width = w, Height = h, HorizontalAlignment = HorizontalAlignment.Left };
        var incoming = new Polyline { Stroke = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"], StrokeThickness = 2.5, StrokeLineJoin = PenLineJoin.Round };
        var outgoing = new Polyline { Stroke = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"], StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
        for (var i = 0; i <= 32; i++)
        {
            var p = i / 32.0;
            var (gIn, gOut) = curve.Gains(p);
            incoming.Points.Add(new Windows.Foundation.Point(p * w, 2 + (1 - gIn) * (h - 4)));
            outgoing.Points.Add(new Windows.Foundation.Point(p * w, 2 + (1 - gOut) * (h - 4)));
        }
        canvas.Children.Add(outgoing);
        canvas.Children.Add(incoming);
        return canvas;
    }

    private static string CurveTitle(CrossfadeCurve curve) => curve switch
    {
        CrossfadeCurve.Linear => T("Linear"),
        CrossfadeCurve.Gentle => T("Gentle"),
        CrossfadeCurve.Dip => T("Fade Out, Then In"),
        _ => T("Smooth"),
    };

    private static string CurveDetail(CrossfadeCurve curve) => curve switch
    {
        CrossfadeCurve.Linear => T("A straight fade, a little quieter in the middle."),
        CrossfadeCurve.Gentle => T("The next song eases in slowly, then takes over."),
        CrossfadeCurve.Dip => T("One song fades out before the next fades in."),
        _ => T("Both songs blend at an even loudness."),
    };

    private void BuildNowPlayingPage()
    {
        var values = S.Settings.Values;
        Body.Children.Add(Card("", T("Canvas"), T("A short, silent loop of the song's music video plays behind Now Playing, when there is one."),
            Toggle(values.Canvas, on => { values.Canvas = on; S.Settings.Save(); }, "CanvasSwitch")));
        Body.Children.Add(Card("", T("Song-Colored Progress Bar"), T("The progress bar takes the color of the song's artwork."),
            Toggle(values.SongColoredProgress, on => { values.SongColoredProgress = on; S.Settings.Save(); }, "SongColoredSwitch")));
        Body.Children.Add(Card("", T("Clean Up Song Titles"), T("Hides tags such as (Official Video) or [Lyrics] in song titles. The songs themselves stay the same."),
            Toggle(values.CleanTitles, on => { values.CleanTitles = on; S.Settings.Save(); }, "CleanTitlesSwitch")));
        Body.Children.Add(KeepScreenOnCard());
    }

    private void BuildDiscordPage()
    {
        var overtone = S.Overtone;
        var status = new TextBlock { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap, Text = overtone.StatusText };
        void Refresh() => DispatcherQueue.TryEnqueue(() => status.Text = overtone.StatusText);
        overtone.StatusChanged += Refresh;
        Unloaded += (_, _) => overtone.StatusChanged -= Refresh;
        Body.Children.Add(Card("", T("Discord Status via Overtone"),
            T("Shows what you're listening to on your Discord profile, through the Overtone app on this PC. Songless only talks to Overtone on this computer."),
            Toggle(overtone.Enabled, on => overtone.Enabled = on, "OvertoneSwitch")));
        Body.Children.Add(Card("", T("Status"), status, null));
    }

    private static string LanguageName(string tag) => tag switch
    {
        "en" => "English",
        "de" => "Deutsch",
        "pl" => "Polski",
        _ => T("System"),
    };

    private void BuildLanguagePage()
    {
        var values = S.Settings.Values;
        var restart = new InfoBar
        {
            Severity = InfoBarSeverity.Informational,
            Title = T("Restart Songless to switch the language."),
            IsClosable = false,
            IsOpen = Strings.Resolve(values.Language) != Strings.Current,
            ActionButton = new Button { Content = T("Restart Now") },
        };
        ((Button)restart.ActionButton).Click += (_, _) => Restart();
        var group = new StackPanel { Spacing = 4 };
        foreach (var (tag, name) in new[] { ("", T("System")), ("en", "English"), ("de", "Deutsch"), ("pl", "Polski") })
        {
            var radio = new RadioButton { GroupName = "Language", Content = name, IsChecked = values.Language == tag };
            AutomationProperties.SetAutomationId(radio, "Language-" + (tag.Length == 0 ? "system" : tag));
            radio.Checked += (_, _) =>
            {
                values.Language = tag;
                S.Settings.Save();
                restart.IsOpen = Strings.Resolve(tag) != Strings.Current;
            };
            group.Children.Add(radio);
        }
        Body.Children.Add(Card("", T("Language"), T("System follows the language of Windows."), group));
        Body.Children.Add(restart);
    }

    private static void Restart()
    {
        S.Settings.SaveNow();
        try
        {
            Microsoft.Windows.AppLifecycle.AppInstance.Restart("");
        }
        catch (Exception e)
        {
            Log.Error("restart", e);
            ShellPage.Current.ShowNotice(T("Close and open Songless again to switch the language."), InfoBarSeverity.Informational);
        }
    }

    // MARK: Backup

    private void BuildBackupPage()
    {
        var mixes = S.Mixes.All.Count;
        var history = S.Player.RecentlyPlayed.Count;
        Body.Children.Add(Card("", T("Save Backup"),
            F("Your {0} playlists, {1} songs of history and your settings, in one file. The iPhone app opens it too. Sign-ins are not in it.", mixes, history),
            Accent(T("Save…"), "BackupSave", SaveBackupAsync)));
        Body.Children.Add(Card("", T("Restore Backup"),
            T("Playlists from the file join yours, and a playlist that's in both is replaced by the file's copy. History joins yours and settings are taken over."),
            Plain(T("Open…"), "BackupRestore", RestoreBackupAsync)));
    }

    /// <summary>The settings a backup carries, under the iPhone's keys.</summary>
    internal static Dictionary<string, object> BackupSettings()
    {
        var v = S.Settings.Values;
        var settings = new Dictionary<string, object>
        {
            ["playback.autoplay"] = S.Player.Autoplay,
            ["playback.normalizeVolume"] = S.Player.NormalizationEnabled,
            ["playback.crossfadeSeconds"] = v.CrossfadeSeconds,
            ["playback.crossfadeCurve"] = v.CrossfadeCurve,
            ["playback.gaplessAlbums"] = v.GaplessAlbums,
            ["playback.fadeOnPause"] = v.FadeOnPause,
            ["playback.skipSilence"] = v.SkipSilence,
            ["playback.flowMarker"] = v.FlowMarker,
            ["playback.sleepTimerMinutes"] = (double)v.SleepTimerMinutes,
            ["playback.volume"] = (double)S.Player.Volume,
            ["playback.youtubeStandIn"] = v.SpotifyFallback,
            ["playback.canvas"] = v.Canvas,
        };
        AddParityBackupSettings(settings);
        return settings;
    }

    internal static void ApplyBackupSettings(IReadOnlyDictionary<string, object> settings)
    {
        var v = S.Settings.Values;
        foreach (var (key, value) in settings)
        {
            switch (key, value)
            {
                case ("playback.autoplay", bool b): S.Player.Autoplay = b; break;
                case ("playback.normalizeVolume", bool b): S.Player.NormalizationEnabled = b; break;
                case ("playback.crossfadeSeconds", double d): v.CrossfadeSeconds = Math.Clamp(d, 0, PlayerController.MaxCrossfade); break;
                case ("playback.crossfadeCurve", string s): v.CrossfadeCurve = CrossfadeCurves.Parse(s).RawValue(); break;
                case ("playback.gaplessAlbums", bool b): v.GaplessAlbums = b; break;
                case ("playback.fadeOnPause", bool b): v.FadeOnPause = b; break;
                case ("playback.skipSilence", bool b): v.SkipSilence = b; break;
                case ("playback.flowMarker", bool b): v.FlowMarker = b; break;
                case ("playback.sleepTimerMinutes", double d): v.SleepTimerMinutes = (int)Math.Clamp(d, 1, 600); break;
                case ("playback.volume", double d): S.Player.Volume = (float)Math.Clamp(d, 0, 1); break;
                case ("playback.youtubeStandIn", bool b): v.SpotifyFallback = b; break;
                case ("playback.canvas", bool b): v.Canvas = b; break;
            }
        }
        ApplyParityBackupSettings(settings);
        S.Settings.Save();
    }

    private static nint Hwnd => App.MainWindow?.Hwnd ?? 0;

    private static async Task SaveBackupAsync()
    {
        var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = $"Songless Backup {DateTime.Now:yyyy-MM-dd}" };
        picker.FileTypeChoices.Add(T("Songless Backup"), [".json"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        if (await picker.PickSaveFileAsync() is not { } file) return;
        var backup = new SonglessBackup
        {
            Playlists = S.Mixes.All,
            History = S.Player.RecentlyPlayed,
            Settings = BackupSettings(),
        };
        try
        {
            await File.WriteAllTextAsync(file.Path, backup.Encode());
            ShellPage.Current.ShowNotice(F("Saved {0}", file.Name), InfoBarSeverity.Success);
        }
        catch (Exception e)
        {
            ShellPage.Current.ShowNotice(F("Couldn't save the backup. {0}", e.Message), InfoBarSeverity.Error);
        }
    }

    private static async Task RestoreBackupAsync()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        picker.FileTypeFilter.Add(".json");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        if (await picker.PickSingleFileAsync() is not { } file) return;
        SonglessBackup backup;
        try
        {
            backup = SonglessBackup.Decode(await File.ReadAllTextAsync(file.Path));
        }
        catch (Exception e)
        {
            ShellPage.Current.ShowNotice(F("This file isn't a Songless backup. {0}", e.Message), InfoBarSeverity.Error);
            return;
        }
        var dialog = new ContentDialog
        {
            Title = T("Restore this backup?"),
            Content = F("{0} playlists and {1} songs of history from {2}. Your playlists stay; a playlist that's in both is replaced by the file's copy.",
                backup.Playlists.Count, backup.History.Count, backup.Created.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture)),
            PrimaryButtonText = T("Restore"),
            CloseButtonText = T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        S.Mixes.Restore(backup.Playlists);
        S.Player.MergeHistory(backup.History);
        ApplyBackupSettings(backup.Settings);
        ShellPage.Current.ShowNotice(F("Restored {0} playlists", backup.Playlists.Count), InfoBarSeverity.Success);
    }

    // MARK: Diagnostics Log

    private void BuildLogPage()
    {
        var box = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            Height = 520,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        AutomationProperties.SetAutomationId(box, "LogText");
        async Task Load()
        {
            try
            {
                using var stream = new FileStream(Log.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                var lines = (await reader.ReadToEndAsync()).Split('\n');
                box.Text = string.Join('\n', lines.TakeLast(400));
                box.SelectionStart = box.Text.Length;
            }
            catch (Exception e)
            {
                box.Text = e.Message;
            }
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Plain(T("Refresh"), "LogRefresh", Load));
        buttons.Children.Add(Plain(T("Copy"), "LogCopy", () =>
        {
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(box.Text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            return Task.CompletedTask;
        }));
        buttons.Children.Add(Plain(T("Open Folder"), "LogFolder", async () =>
            await Windows.System.Launcher.LaunchFolderPathAsync(System.IO.Path.GetDirectoryName(Log.Path)!)));
        Body.Children.Add(Card("", T("Diagnostics Log"), T("What Songless did recently. Sign-in tokens are left out."), buttons));
        Body.Children.Add(box);
        _ = Load();
    }

    // MARK: About

    private void BuildAboutPage()
    {
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = $"{F("Version {0}", ProductInfo.Version)} · Windows App SDK 1.8 · .NET {Environment.Version}", Style = Ui.Style("OpenMusicSecondaryCaptionStyle") });
        var icon = new Image { Source = new BitmapImage(new Uri("ms-appx:///Assets/Songless.png")), Width = 48, Height = 48 };
        Body.Children.Add(Card(icon, ProductInfo.Name, text, null, "AboutCard"));
        AddAboutLinks();
        Body.Children.Add(Card("", T("Open Source"),
            F("{0} is open source: a fork of {1}, under the MIT License. Not affiliated with YouTube, Google, Spotify or SoundCloud.", ProductInfo.Name, ProductInfo.UpstreamName), null));
        BuildUpdatesSection(); // win-update
    }

    // MARK: Building blocks

    private static TextBlock Header(string text) => new()
    {
        Text = text,
        Style = Ui.Style("BodyStrongTextBlockStyle"),
        Margin = new Thickness(0, 20, 0, 6),
    };

    /// <summary>A category row: icon, title and summary, a chevron; the whole row opens the page.</summary>
    private static Button NavCard(string glyph, string title, string caption, Action open)
    {
        var grid = Card(glyph, title, caption, new FontIcon { Glyph = "", FontSize = 12 });
        grid.Background = null;
        grid.BorderThickness = new Thickness(0);
        var button = new Button
        {
            Content = grid,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(6),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
        };
        AutomationProperties.SetName(button, title);
        button.Click += (_, _) => open();
        return button;
    }

    private static ToggleSwitch Toggle(bool on, Action<bool> changed, string id)
    {
        var toggle = new ToggleSwitch { IsOn = on, OnContent = T("On"), OffContent = T("Off"), MinWidth = 0 };
        AutomationProperties.SetAutomationId(toggle, id);
        toggle.Toggled += (_, _) => changed(toggle.IsOn);
        return toggle;
    }

    private static ComboBox Combo(IReadOnlyList<(string Tag, string Text)> options, string selected, Action<string> changed, string id)
    {
        var combo = new ComboBox { MinWidth = 200 };
        AutomationProperties.SetAutomationId(combo, id);
        foreach (var (tag, text) in options) combo.Items.Add(new ComboBoxItem { Content = text, Tag = tag });
        combo.SelectedIndex = Math.Max(0, options.ToList().FindIndex(o => o.Tag == selected));
        combo.SelectionChanged += (_, _) =>
        {
            if ((combo.SelectedItem as ComboBoxItem)?.Tag is string tag) changed(tag);
        };
        return combo;
    }

    /// <summary>A card whose caption changes (a TextBlock kept by the caller) or is more than text.</summary>
    private static Grid Card(object icon, string title, FrameworkElement caption, FrameworkElement? right, string? id = null)
    {
        var grid = Card(icon, title, "", right, id);
        var text = (StackPanel)grid.Children[1];
        text.Children.Add(caption);
        return grid;
    }

    // MARK: OpenMusic account

    private void BuildAccount()
    {
        var sync = App.Services.Sync;
        var shape = sync is null ? "demo" : string.Join("|", sync.Account.User?.Id, sync.Account.Server.Url, sync.Service.IsRegistered, SyncHub.Describe(sync.Service.KeyStatus),
            sync.ConnectFailure, string.Join(",", sync.Service.Devices.Select(d => $"{d.Id.Value}{d.Name}{sync.Service.IsOnline(d)}{d.KeyState}")));
        if (shape == _accountShape) return;
        _accountShape = shape;
        var section = AccountSection;
        section.Children.Clear();
        if (sync is null)
        {
            section.Children.Add(Card("\uE895", F("{0} Sync", ProductInfo.Name), T("Off in demo runs."), null));
            return;
        }
        var account = sync.Account;
        if (account.User is not { } user)
        {
            var signIn = Accent(T("Sign In"), "SettingsSignInOpenMusic", async () => await ShellPage.Current.SignInToOpenMusicAsync());
            section.Children.Add(Card("\uE8AF", T("Sign in to sync with your other devices"),
                F("Continue what your Mac or iPhone plays, send music to them, and share your YouTube Music sign-in. {0} works fully without an account.", ProductInfo.Name), signIn));
            section.Children.Add(ServerCard(sync));
            return;
        }
        var picture = new PersonPicture { Width = 40, Height = 40, DisplayName = user.DisplayName };
        if (user.ImageUrl is { } image && Uri.TryCreate(image, UriKind.Absolute, out var u)) picture.ProfilePicture = new BitmapImage(u) { DecodePixelWidth = 80 };
        var signOut = Plain(T("Sign Out"), "SettingsSignOutOpenMusic", async () =>
        {
            var dialog = new ContentDialog
            {
                Title = F("Sign out of {0}?", ProductInfo.Name),
                Content = T("This PC stops syncing and leaves your devices. Your YouTube Music sign-in on this PC stays."),
                PrimaryButtonText = T("Sign Out"),
                CloseButtonText = T("Cancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            if (await Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary) await sync.SignOutAsync();
        });
        section.Children.Add(Card(picture, user.DisplayName, user.Email ?? T("Signed in"), signOut, "SettingsAccountCard"));
        section.Children.Add(ServerCard(sync));
        section.Children.Add(KeyCard(sync));
        if (sync.ConnectFailure is { } why)
            section.Children.Add(Card("\uE871", "Not connected", why, Plain(T("Try Again"), "SettingsReconnect", sync.ConnectAsync)));
        var devices = new StackPanel { Spacing = 4 };
        devices.Children.Add(new TextBlock { Text = T("Devices"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], Margin = new Thickness(0, 16, 0, 2) });
        var service = sync.Service;
        foreach (var device in service.Devices.OrderByDescending(d => d.Id == service.SelfId).ThenByDescending(d => d.LastSeenAt))
        {
            var self = device.Id == service.SelfId;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            buttons.Children.Add(Plain(T("Rename"), $"Rename-{Controls.DevicesView.Id(device.Name)}", () => RenameAsync(sync, device)));
            if (!self) buttons.Children.Add(Plain(T("Remove"), $"Remove-{Controls.DevicesView.Id(device.Name)}", () => RemoveAsync(sync, device)));
            var seen = service.IsOnline(device) ? T("Online") : F("Last seen {0}", Ago(service.Clock.Now() - device.LastSeenAt));
            var key = device.KeyState switch
            {
                // Approval is about the account's sign-in key, not whether a service is signed in (YouTube Music's
                // own card below says that): an approved device receives the sign-ins you make anywhere.
                OpenMusic.Sync.KeyStateKind.Holder or OpenMusic.Sync.KeyStateKind.Granted => "approved",
                OpenMusic.Sync.KeyStateKind.Requested => "waiting for approval",
                OpenMusic.Sync.KeyStateKind.Denied => "not allowed",
                _ => null,
            };
            var glyph = self ? "\uE7F8" : device.Platform == OpenMusic.Core.Sync.DevicePlatform.Ios ? "\uE8EA" : "\uE7F8";
            devices.Children.Add(Card(glyph, self ? $"{device.Name} (this PC)" : device.Name, string.Join(" · ", new[] { seen, key }.Where(s => s is not null)), buttons, $"Device-{Controls.DevicesView.Id(device.Name)}"));
        }
        if (service.Devices.Count == 0) devices.Children.Add(Card("\uE8AF", "No devices yet", service.IsRegistered ? T("Your devices show up here.") : T("Connecting…"), null));
        section.Children.Add(devices);
    }

    private FrameworkElement ServerCard(SyncHub sync)
    {
        var server = sync.Account.Server;
        var change = Plain(T("Change…"), "SettingsServer", () => OpenMusicSignInDialog.ShowServerAsync(sync));
        return Card("\uE968", "Server", server.IsCustom ? server.Url.AbsoluteUri : ProductInfo.Name, change, "ServerCard");
    }

    /// <summary>Whether this PC has the key that opens the synced sign-ins, and what to do when it doesn't.</summary>
    private FrameworkElement KeyCard(SyncHub sync)
    {
        var service = sync.Service;
        FrameworkElement? action = null;
        string title, caption;
        switch (service.KeyStatus)
        {
            case KeyStatus.Available:
                var shared = App.Services.Provider.IsSignedIn;
                title = shared ? T("Sign-ins are shared") : T("Sign-in sharing is on");
                caption = shared
                    ? T("Your YouTube Music sign-in moves between this PC and the devices you approved, end-to-end encrypted.")
                    : T("Sign in to YouTube Music here or on another device and it arrives on the rest, end-to-end encrypted.");
                break;
            case KeyStatus.Comparing c:
                title = $"{T("Compare the codes")} · {KeyDialogs.FormatCode(c.Comparison.Code)}";
                caption = c.Comparison.Instructions("this PC");
                action = Accent(T("Compare…"), "SettingsCompare", () => KeyDialogs.CompareAsync(sync, c.Comparison));
                break;
            case KeyStatus.Waiting:
                title = T("Waiting for another device");
                caption = F("Open {0} on your Mac or iPhone and allow this PC there.", ProductInfo.Name);
                break;
            case KeyStatus.Denied:
                title = T("Another device didn't allow this PC");
                caption = T("Ask again, then allow it on the other device.");
                action = AskAgain(sync);
                break;
            case KeyStatus.Mismatch:
                title = T("The codes didn't match");
                caption = T("Nothing was shared. Ask again and compare the new codes.");
                action = AskAgain(sync);
                break;
            case KeyStatus.Failed f:
                title = "Sign-ins aren't shared";
                caption = f.Message;
                action = AskAgain(sync);
                break;
            default:
                title = service.IsRegistered ? T("Sign-ins aren't shared yet") : T("Connecting…");
                caption = service.KeyWarning ?? T("When your other devices allow this PC, your YouTube Music sign-in arrives here.");
                if (service.IsRegistered) action = AskAgain(sync);
                break;
        }
        return Card("\uE8D7", title, caption, action, "KeyCard");
    }

    private static Button AskAgain(SyncHub sync) => Plain(T("Ask Again"), "SettingsAskAgain", async () =>
    {
        sync.ForgetDismissedRequests();
        try { await sync.Service.RequestKeyAgainAsync(); }
        catch (Exception e) { ShellPage.Current.ShowNotice(F("Couldn't ask again. {0}", e.Message), InfoBarSeverity.Error); }
    });

    private static async Task RenameAsync(SyncHub sync, SyncDevice device)
    {
        var box = new TextBox { Text = device.Name, MaxLength = 64, MinWidth = 320 };
        AutomationProperties.SetAutomationId(box, "RenameBox");
        var dialog = new ContentDialog { Title = T("Rename Device"), Content = box, PrimaryButtonText = T("Rename"), CloseButtonText = T("Cancel"), DefaultButton = ContentDialogButton.Primary };
        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary || box.Text.Trim() is not { Length: > 0 } name || name == device.Name) return;
        try
        {
            await sync.Service.RenameAsync(device.Id, name);
            if (device.Id == sync.Service.SelfId)
            {
                App.Services.Settings.Values.DeviceName = name;
                App.Services.Settings.Save();
            }
        }
        catch (Exception e)
        {
            ShellPage.Current.ShowNotice(F("Couldn't rename it. {0}", e.Message), InfoBarSeverity.Error);
        }
    }

    private static async Task RemoveAsync(SyncHub sync, SyncDevice device)
    {
        var dialog = new ContentDialog
        {
            Title = F("Remove {0}?", device.Name),
            Content = $"{device.Name} stops syncing and loses your shared sign-ins. Sign in on it again to add it back.",
            PrimaryButtonText = T("Remove"),
            CloseButtonText = T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        try { await sync.Service.RemoveAsync(device.Id); }
        catch (Exception e) { ShellPage.Current.ShowNotice(F("Couldn't remove it. {0}", e.Message), InfoBarSeverity.Error); }
    }

    private static string Ago(double ms)
    {
        var t = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        return t.TotalMinutes < 2 ? "just now" : t.TotalHours < 1 ? $"{(int)t.TotalMinutes} minutes ago" : t.TotalDays < 1 ? $"{(int)t.TotalHours} hours ago" : $"{(int)t.TotalDays} days ago";
    }

    // MARK: YouTube Music

    private void BuildYouTube()
    {
        var services = App.Services;
        var status = services.Provider.AuthStatus;
        var sync = services.Sync;
        var synced = sync?.Service.SignIns.Status.GetValueOrDefault(ProviderId.YouTubeMusic);
        var shape = $"{status.State}|{status.Account?.Id}|{status.Account?.Name}|{synced}";
        if (shape == _youtubeShape) return;
        _youtubeShape = shape;
        var section = YouTubeSection;
        section.Children.Clear();
        if (services.YouTube is null)
        {
            section.Children.Add(Card("\uE8D6", status.Account?.Name ?? "Demo", "Sample data (demo run)", null));
            return;
        }
        if (status.Account is { } account && status.IsSignedIn)
        {
            var picture = new PersonPicture { Width = 40, Height = 40, DisplayName = account.Name };
            if (account.Avatar is { } avatar) picture.ProfilePicture = new BitmapImage(avatar) { DecodePixelWidth = 80 };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            buttons.Children.Add(Plain(T("Switch Account…"), "SettingsSwitchYouTube", () => ShellPage.Current.SwitchYouTubeAccountAsync()));
            buttons.Children.Add(Plain(T("Sign Out…"), "SettingsSignOutYouTube", () => ShellPage.Current.SignOutOfYouTubeAsync()));
            section.Children.Add(Card(picture, account.Name, account.Detail ?? T("Signed in"), buttons, "YouTubeAccountCard"));
        }
        else
        {
            var signIn = Accent(status.State == AuthState.SigningIn ? T("Signing In…") : T("Sign In"), "SettingsSignInYouTube", () =>
            {
                ShellPage.Current.SignInToYouTube();
                return Task.CompletedTask;
            });
            section.Children.Add(Card("\uE8D6", T("Not signed in"), T("Browse and play without an account. Sign in with Google for your library, likes and playlists."), signIn, "YouTubeAccountCard"));
        }
        if (synced is not null && sync!.Account.IsSignedIn)
        {
            var text = synced switch
            {
                SignInStatus.Synced => T("The same on all your devices"),
                SignInStatus.NeedsKey => T("Waiting until this PC is allowed to use your sign-ins"),
                SignInStatus.SignedOutHere => T("Signed out on this PC only"),
                SignInStatus.SignedOutEverywhere => T("Signed out on all your devices"),
                SignInStatus.NotSignedIn => T("Not signed in on any device"),
                SignInStatus.Failed f => F("Not synced: {0}", f.Message),
                _ => T("Syncing…"),
            };
            section.Children.Add(Card("\uE895", "Sign-in sync", text, null, "YouTubeSyncCard"));
        }
    }

    // MARK: Pieces

    private static Grid Card(object icon, string title, string caption, FrameworkElement? right, string? id = null)
    {
        var grid = new Grid { Style = Ui.Style("OpenMusicCardGridStyle") };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var iconElement = icon as FrameworkElement ?? new FontIcon { Glyph = (string)icon };
        iconElement.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(iconElement);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        if (caption.Length > 0)
            text.Children.Add(new TextBlock
            {
                Text = caption,
                Style = Ui.Style("OpenMusicSecondaryCaptionStyle"),
                TextWrapping = TextWrapping.Wrap,
            });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (right is not null)
        {
            right.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);
        }
        if (id is not null) AutomationProperties.SetAutomationId(grid, id);
        AutomationProperties.SetName(grid, title);
        return grid;
    }

    private static Button Plain(string text, string id, Func<Task> run)
    {
        var button = new Button { Content = text, MinWidth = 96 };
        AutomationProperties.SetAutomationId(button, id);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await run(); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }

    private static Button Accent(string text, string id, Func<Task> run)
    {
        var button = Plain(text, id, run);
        button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        return button;
    }
}
