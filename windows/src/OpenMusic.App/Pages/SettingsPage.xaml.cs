using System.ComponentModel;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Discord;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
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
    private readonly StackPanel YouTubeSection = new() { Spacing = 4 };
    private bool _rebuildPending;
    private string _page = "";
    /// <summary>The part of the page to open at ("playback#cant-play"), or empty for its top.</summary>
    private string _section = "";

    private static AppServices S => App.Services;

    public SettingsPage()
    {
        InitializeComponent();
        AutomationProperties.SetAutomationId(YouTubeSection, "YouTubeSection");
        Loaded += (_, _) =>
        {
            S.Provider.PropertyChanged += Changed;
        };
        Unloaded += (_, _) =>
        {
            S.Provider.PropertyChanged -= Changed;
            DetachUpdater(); // win-update
            DetachLocalInterface();
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        // "account" was the old Sync Server page; Devices is the one place for your other devices now.
        var (page, section) = (e.Parameter as string ?? "").Split('#') is [var p, var at] ? (p, at) : (e.Parameter as string ?? "", "");
        _page = page is "account" ? "devices" : page;
        _section = section;
        Show(_page);
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        // Rebuild once per burst of changes.
        if (_rebuildPending) return;
        _rebuildPending = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _rebuildPending = false;
            if (_page == "services") BuildYouTube();
        });
    }

    private string _youtubeShape = "";

    private sealed record Category(string Key, string Glyph, string Title, string Caption)
    {
        /// <summary>What is on the page (the English names), for the command palette.</summary>
        public string[] Also { get; init; } = [];
    }

    /// <summary>What opens the page where <paramref name="part"/>, one of its <see cref="Category.Also"/>, is.</summary>
    internal static string PlaceOf(string key, string? part) => part is not null && key == "playback" && CantPlayParts.Contains(part) ? CantPlaySection
        : part == "Songless Server" ? "server" : key;

    private static IEnumerable<Category> Categories()
    {
        yield return new("general", "\uE770", T("General"), GeneralSummary()) { Also = ["Tray", "Notifications", "Overlay at a Song Change", "Game Mode", "Start with Windows", "Go On Playing", "Graphics", "Graphics Card or CPU", "Processor (CPU)", "Global Hotkeys"] };
        yield return new("services", "", T("Services"), T("YouTube Music and SoundCloud work without an account. Sign in to see your library and like songs.")) { Also = ["YouTube Music", "Spotify", "SoundCloud", "Stream Format"] };
        yield return new("playback", "", T("Playback"), $"{T("Autoplay")}, {T("Sound Check")}, {T("When a Song Can't Play")}, {T("Sleep Timer")}") { Also = ["Main Service", "Only This Service", "Where Songs Come From", .. CantPlayParts, "Output Device", "When Someone Speaks"] };
        yield return new("crossfade", "", T("Transitions"), CrossfadeSummary()) { Also = ["Crossfade", "Flow", "Curve", "Gapless Albums", "Fade on Play & Pause", "Skip Silence", "Soft Next", "Show Transitions on the Progress Bar", "Flow Version", "Character", "Effect Intensity", "Smart Bass Handover", "Protect Vocals", "Mind the Harmony", "Even Out Loudness", "Prefer Natural Endings"] };
        yield return new("equalizer", "\uE9E9", T("Equalizer"), EqualizerSummary()) { Also = ["Same Equalizer on All Devices"] }; // win-eq
        yield return new("nowplaying", "", T("Now Playing"), $"{T("Canvas")}, {T("Song-Colored Progress Bar")}, {T("Keep Screen On")}") { Also = ["Clean Up Song Titles", "Sound Picture"] };
        yield return new("suggestions", "\uE82F", T("Suggestions"), SuggestionsSummary()) { Also = ["Notify About New Releases", "Not Suggested"] };
        yield return new("downloads", "\uE896", T("Downloads"), DownloadsSummary()) { Also = ["Saved Only", "Keep Downloaded", "Smart Downloads"] };
        yield return new("devices", "", T("Devices & Hub"), DevicesSummary()) { Also = ["Songless Server", "Run the Hub on This PC", "Locking This PC", "Get What’s Saved From Your Devices"] };
        yield return new("discord", "", T("Discord Status"), S.Discord.Enabled || !S.Overtone.IsConnected ? S.Discord.StatusText : S.Overtone.StatusText);
        yield return new("appearance", "", T("Appearance"), T("Light, dark, or follow Windows")) { Also = ["Theme", "Color Scheme", "Accent Color", "Lyrics Size", "Lyrics Alignment", "Cover in Full-Screen Lyrics", "Translate Lyrics", "Translate into", "Keep Lyrics on This PC"] };
        yield return new("language", "", T("Language"), LanguageName(S.Settings.Values.Language));
        yield return new("shortcuts", "\uE71B", T("Shortcuts & Links"), T("songless:// links for desktop shortcuts, hotkeys and the Stream Deck")) { Also = ["Recipes"] };
        yield return new("streamdeck", "\uE93E", T("Stream Deck & OBS"), LocalInterfaceSummary()) { Also = ["Overlay for OBS", "Files for OBS"] };
        yield return new("backup", "\uE74E", T("Backup"), T("Save a backup of your playlists, history and settings as a file.")) { Also = ["Automatic Backup"] };
        yield return new("log", "", T("Diagnostics Log"), T("The Diagnostics Log shows what Songless asked Spotify, YouTube and SoundCloud and what came back, to find out why a song didn't play."));
        yield return new("about", "", F("About {0}", ProductInfo.Name), F("Version {0}", ProductInfo.Version)) { Also = ["Updates"] };
    }

    private static TransitionMode TransitionMode => TransitionModes.Of(S.Flow.Flow, S.Settings.Values.CrossfadeSeconds);

    private static string CrossfadeSummary()
    {
        var values = S.Settings.Values;
        return TransitionMode switch
        {
            TransitionMode.Flow => $"{T("Flow")} · {(S.Flow.Version == FlowVersion.Experimental ? "Experimental" : FlowText.Title(S.Flow.FlowDefault.Style))}",
            TransitionMode.Crossfade => F("Crossfade · {0} s", (int)Math.Round(values.CrossfadeSeconds)) + " · " + CurveTitle(CrossfadeCurves.Parse(values.CrossfadeCurve)),
            _ => T("Off"),
        };
    }

    private void Show(string page)
    {
        DetachUpdater(); // win-update
        DetachLocalInterface();
        Body.Children.Clear();
        var home = new Crumb("", T("Settings"));
        Crumbs.ItemsSource = page.Length == 0
            ? new[] { home }
            : page == "server" ? new[] { home, new Crumb("devices", T("Devices & Hub")), new Crumb(page, ServerName) }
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
            case "suggestions": BuildSuggestionsPage(); break;
            case "downloads": BuildDownloadsSettingsPage(); break;
            case "shortcuts": BuildShortcutsPage(); break;
            case "streamdeck": BuildLocalInterfacePage(); break;
            case "devices": BuildDevicesPage(); break;
            case "server": BuildServerPage(); break;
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
        // QOL-02: a word finds the page a setting is on, with the words the command palette knows (Ctrl+K).
        var search = new TextBox
        {
            PlaceholderText = T("Search Settings"), Margin = new Thickness(0, 0, 0, 12),
        };
        // On the left, up to 480 wide: narrower in a small window.
        var searchRow = new Grid();
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 480 });
        searchRow.Children.Add(search);
        AutomationProperties.SetName(search, T("Search Settings"));
        AutomationProperties.SetAutomationId(search, "SettingsSearch");
        var list = new StackPanel { Spacing = 4 };
        var first = (Action?)null;
        search.TextChanged += (_, _) => first = ShowCategories(list, search.Text);
        search.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter || first is null) return;
            e.Handled = true;
            first();
        };
        Body.Children.Add(searchRow);
        Body.Children.Add(list);
        first = ShowCategories(list, "");
    }

    /// <summary>Every page, or those that fit what was typed, best first; a page found by one of its settings names it.
    /// Returns what opens the first one.</summary>
    private Action? ShowCategories(StackPanel list, string typed)
    {
        list.Children.Clear();
        typed = typed.Trim();
        if (typed.Length == 0) list.Children.Add(PrivateSessionCard()); // win-n-data
        var found = Categories().Select((c, order) =>
        {
            if (typed.Length == 0) return (c, Caption: c.Caption, Part: (string?)null, Score: 0.0, order);
            var names = c.Also.Select(p => (Name: (string?)p, Score: Math.Max(FuzzyMatch.Score(typed, T(p)) ?? -1, FuzzyMatch.Score(typed, p) ?? -1))).ToList();
            var title = FuzzyMatch.Score(typed, c.Title, $"{c.Caption} {c.Key}");
            var part = names.Count == 0 ? (Name: null, Score: -1.0) : names.MaxBy(n => n.Score);
            var best = Math.Max(title ?? -1, part.Score);
            var found = title is null || part.Score > title ? part.Name : null;
            return (c, Caption: found is null ? c.Caption : T(found), Part: found, Score: best, order);
        }).Where(x => x.Score >= 0).OrderByDescending(x => x.Score).ThenBy(x => x.order).ToList();
        Action? first = null;
        foreach (var (category, caption, part, _, _) in found)
        {
            var key = category.Key;
            void Open() => ShellPage.Current.Navigate("settings", PlaceOf(key, part));
            first ??= Open;
            var row = NavCard(category.Glyph, category.Title, caption, Open);
            AutomationProperties.SetAutomationId(row, "SettingsCategory-" + key);
            list.Children.Add(row);
        }
        if (found.Count == 0) list.Children.Add(new TextBlock { Text = T("No results"), Opacity = 0.75, Margin = new Thickness(4, 8, 0, 0) });
        return first;
    }

    // MARK: Pages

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
        var expander = new Expander
        {
            Header = header,
            Content = advanced,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MinHeight = 64,
        };
        // BUG-23: its toggle is read as "Advanced", not left without a name.
        AutomationProperties.SetName(expander, T("Advanced"));
        expander.Loaded += (_, _) => AccessibleNames.NamePart(expander, "ExpanderHeader", T("Advanced"));
        Body.Children.Add(CantPlayRow(ProviderId.YouTubeMusic));
        Body.Children.Add(expander);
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
        // Flow and the crossfade are one choice, on their own page.
        var transitions = NavCard("\uE8AB", T("Transitions"), CrossfadeSummary(), () => ShellPage.Current.Navigate("settings", "crossfade"));
        AutomationProperties.SetAutomationId(transitions, "PlaybackTransitions");
        Body.Children.Add(transitions);

        BuildSources();
        BuildDucking(values);
    }

    /// <summary>The speakers or headphones Songless plays on (Devices and the volume panel have the same list).</summary>
    private static FrameworkElement OutputDeviceCard()
    {
        var box = new ComboBox { MinWidth = 200, MaxWidth = 320 };
        AutomationProperties.SetAutomationId(box, "OutputDeviceBox");
        AutomationProperties.SetName(box, T("Output Device"));
        _ = OutputDevices.FillAsync(box);
        return Card("\uE7F5", T("Output Device"), T("The speakers or headphones Songless plays on. Windows Default follows the sound settings."), box);
    }

    private FrameworkElement SleepTimerCard()
    {
        var player = S.Player;
        var options = new List<(string, string)> { ("off", T("Off")) };
        foreach (var m in SleepTimerMenu.Minutes) options.Add((m.ToString(System.Globalization.CultureInfo.InvariantCulture), F("{0} min", m)));
        options.Add(("end", T("End of Song")));
        options.Add(("list", T("End of Playlist or Album")));
        string Current() => player.SleepTimer.Kind switch
        {
            SleepTimerKind.EndOfTrack => "end",
            SleepTimerKind.EndOfList => "list",
            SleepTimerKind.Off => "off",
            _ => S.Settings.Values.SleepTimerMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        ComboBox? box = null;
        var following = false;
        var caption = new TextBlock { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap };
        void Update()
        {
            caption.Text = player.SleepTimerRemaining is { } left
                ? F("Music stops in {0}.", TimeSpan.FromSeconds(Math.Ceiling(left)).ToString(left >= 3600 ? @"h\:mm\:ss" : @"m\:ss", System.Globalization.CultureInfo.InvariantCulture))
                : SleepTimerMenu.Status() ?? T("Stop the music after a while.");
            // Set or turned off in the player bar or the tray menu, or run out.
            var index = options.FindIndex(o => o.Item1 == Current());
            if (box is null || index < 0 || box.SelectedIndex == index || box.IsDropDownOpen) return;
            following = true;
            box.SelectedIndex = index;
            following = false;
        }
        var combo = box = Combo(options, Current(), tag =>
        {
            if (following) return;
            switch (tag)
            {
                case "off": player.CancelSleepTimer(); break;
                case "end": player.SetSleepTimerEndOfTrack(); break;
                case "list": player.SetSleepTimerEndOfList(); break;
                default:
                    SleepTimerMenu.Start(int.Parse(tag, System.Globalization.CultureInfo.InvariantCulture));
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

    /// <summary>The curve as two lines over the overlap: the next song rising (accent) and this one falling.</summary>
    private static FrameworkElement CurvePreview(CrossfadeCurve curve)
    {
        const double w = 120, h = 44;
        var canvas = new Canvas { Width = w, Height = h, HorizontalAlignment = HorizontalAlignment.Left };
        var incoming = new Polyline { StrokeThickness = 2.5, StrokeLineJoin = PenLineJoin.Round }.Painted((line, brush) => line.Stroke = brush("AccentFillColorDefaultBrush"));
        var outgoing = new Polyline { StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round }.Painted((line, brush) => line.Stroke = brush("TextFillColorTertiaryBrush"));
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
        Body.Children.Add(SoundPictureCard());
        Body.Children.Add(Card("", T("Song-Colored Progress Bar"), T("The progress bar takes the color of the song's artwork."),
            Toggle(values.SongColoredProgress, on => { values.SongColoredProgress = on; S.Settings.Save(); }, "SongColoredSwitch")));
        Body.Children.Add(Card("\uE8AC", T("Clean Up Song Titles"), T("Hides tags such as (Official Video) or [Lyrics] in song titles. The songs themselves stay the same."),
            Toggle(values.CleanTitles, on => { values.CleanTitles = on; S.Settings.Save(); }, "CleanTitlesSwitch")));
        Body.Children.Add(KeepScreenOnCard());
    }

    private void BuildDiscordPage()
    {
        var (discord, overtone) = (S.Discord, S.Overtone);
        static TextBlock Line(string text) => new() { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap, Text = text };
        var (direct, viaOvertone) = (Line(discord.StatusText), Line(overtone.StatusText));
        // One way at a time, or the song would show twice: turning one on turns the other off.
        ToggleSwitch directSwitch = null!, overtoneSwitch = null!;
        // Only means something while the status is on.
        var lyricsSwitch = Toggle(discord.ShowsLyrics, on => discord.ShowsLyrics = on, "DiscordLyricsSwitch");
        lyricsSwitch.IsEnabled = discord.Enabled;
        directSwitch = Toggle(discord.Enabled, on =>
        {
            if (on == discord.Enabled) return;
            if (on) _ = overtone.StopAsync();
            discord.Enabled = on;
            if (!on) overtone.Start();
            Refresh();
        }, "DiscordSwitch");
        overtoneSwitch = Toggle(overtone.Enabled, on =>
        {
            if (on == overtone.Enabled) return;
            if (on) discord.Enabled = false;
            overtone.Enabled = on;
            Refresh();
        }, "OvertoneSwitch");
        directSwitch.IsEnabled = DiscordSdk.IsAvailable;
        void Refresh() => DispatcherQueue.TryEnqueue(() =>
        {
            (direct.Text, viaOvertone.Text) = (discord.StatusText, overtone.StatusText);
            (directSwitch.IsOn, overtoneSwitch.IsOn) = (discord.Enabled, overtone.Enabled);
            lyricsSwitch.IsEnabled = discord.Enabled;
        });
        discord.StatusChanged += Refresh;
        overtone.StatusChanged += Refresh;
        Unloaded += (_, _) =>
        {
            discord.StatusChanged -= Refresh;
            overtone.StatusChanged -= Refresh;
        };
        Body.Children.Add(Card("", T("Show Songs on Discord"),
            T("While Songless plays, your Discord profile shows the song, its artist and cover, and the time left. It needs the Discord app on this PC and no sign-in. Songless sends Discord nothing while it's paused."),
            directSwitch));
        Body.Children.Add(Card("\uE8D6", T("Lyrics in the Status"),
            T("When a song has synced lyrics, the line being sung shows under the title, short lines a few at a time. The artist then shows on the cover."),
            lyricsSwitch));
        Body.Children.Add(Card("", T("Status"), direct, null));
        Body.Children.Add(Card("", T("Discord Status via Overtone"),
            T("The other way, if you use the Overtone app for your Discord status. Only one of the two is on at a time."),
            overtoneSwitch));
        Body.Children.Add(Card("", T("Status"), viaOvertone, null));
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
        ((Button)restart.ActionButton).Click += (_, _) => Restart(T("Close and open Songless again to switch the language."));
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

    /// <param name="byHand">What to say when it can't.</param>
    private static void Restart(string byHand)
    {
        S.Settings.SaveNow();
        S.SharedRecords.Flush();
        DownloadCenter.Flush();
        try
        {
            Microsoft.Windows.AppLifecycle.AppInstance.Restart("");
        }
        catch (Exception e)
        {
            Log.Error("restart", e);
            ShellPage.Current.ShowNotice(byHand, InfoBarSeverity.Informational);
        }
    }

    // MARK: Backup

    private void BuildBackupPage()
    {
        var mixes = S.Mixes.All.Count;
        var history = S.Player.RecentlyPlayed.Count;
        Body.Children.Add(Card("", T("Save Backup"),
            F("Your {0} playlists, {1} songs of history and your settings, in one file. The iPhone and Android apps open it too. Sign-ins are not in it.", mixes, history),
            Accent(T("Save…"), "BackupSave", SaveBackupAsync)));
        Body.Children.Add(Card("", T("Restore Backup"),
            T("Playlists from the file join yours, and a playlist that's in both is replaced by the file's copy. History joins yours and settings are taken over."),
            Plain(T("Open…"), "BackupRestore", RestoreBackupAsync)));
        Body.Children.Add(AutoBackupPanel());
    }

    /// <summary>The settings a backup carries (docs/backup.md), under the iPhone's keys.</summary>
    internal static Dictionary<string, object> BackupSettings() => OpenMusic.Core.Library.BackupSettings.Write(CurrentBackupState());

    /// <summary>Takes a backup's settings over, at once: the player, the equalizer, Flow, the lyrics and the rest follow
    /// without a restart (the language at the next launch). Returns whether the language changed.</summary>
    internal static bool ApplyBackupSettings(IReadOnlyDictionary<string, object> settings)
    {
        var state = CurrentBackupState();
        var language = state.Language;
        foreach (var key in OpenMusic.Core.Library.BackupSettings.Read(settings, state)) Log.Info($"backup: {key} unreadable, kept");
        TakeBackupState(state);
        return state.Language != language;
    }

    /// <summary>The whole backup as it would be saved now.</summary>
    internal static async Task<SonglessBackup> MakeBackupAsync()
    {
        var imports = await S.PlayImports.BackupTextAsync();
        return new()
        {
            Playlists = S.Mixes.All,
            History = S.Player.RecentlyPlayed,
            Plays = S.PlayLog.Plays,
            PlayImports = imports,
            Settings = BackupSettings(),
            Shared = S.SharedRecords.Backup(),
        };
    }

    /// <summary>Restores a backup: playlists replace the ones with the same id and join the rest, history and plays join
    /// (no play twice), settings are taken over.</summary>
    internal static void RestoreBackup(SonglessBackup backup)
    {
        S.Mixes.Restore(backup.Playlists);
        S.Player.MergeHistory(backup.History);
        var plays = S.PlayLog.Restore(backup.Plays);
        var shared = S.SharedRecords.Restore(backup.Shared);
        if (backup.Shared.TryGetValue(SmartRules.Shared.Name, out var rules)) S.Smart.TakeOver(rules.Keys);
        S.SharedRecords.Flush();
        _ = RestoreImportsAsync(backup.PlayImports);
        var languageChanged = ApplyBackupSettings(backup.Settings);
        Log.Info($"backup: restored {backup.Playlists.Count} playlists, {backup.History.Count} history entries, {plays} new plays, {shared} shared records, {backup.Settings.Count} settings (version {backup.Version})");
        var restored = F("Restored {0} playlists, your history and your settings.", backup.Playlists.Count);
        // One toast: a second one would replace the first at once. A new language needs a restart, offered there.
        if (languageChanged) ShellPage.Current?.ShowNotice(restored + " " + T("Restart Songless to switch the language."), InfoBarSeverity.Success, T("Restart Now"), () => Restart(T("Close and open Songless again to switch the language.")));
        else ShellPage.Current?.ShowNotice(restored, InfoBarSeverity.Success);
    }

    private static async Task RestoreImportsAsync(string? text)
    {
        if (await S.PlayImports.RestoreAsync(text) is not { } imports) Log.Error("backup: the backup's imported listening histories can't be read");
        else if (imports > 0) Log.Info($"backup: {imports} imported listening histories restored");
    }

    private static nint Hwnd => App.MainWindow?.Hwnd ?? 0;

    private static async Task SaveBackupAsync()
    {
        var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = $"Songless Backup {DateTime.Now:yyyy-MM-dd}" };
        picker.FileTypeChoices.Add(T("Songless Backup"), [".json"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        if (await picker.PickSaveFileAsync() is not { } file) return;
        try
        {
            var backup = await MakeBackupAsync();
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
            Content = string.Join("\n\n", [F("{0} playlists and {1} songs of history from {2}. Your playlists stay; a playlist that's in both is replaced by the file's copy.",
                backup.Playlists.Count, backup.History.Count, backup.Created.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture)), .. LeftOut(backup)]),
            PrimaryButtonText = T("Restore"),
            CloseButtonText = T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        RestoreBackup(backup);
    }

    /// What of the file can't be read and stays out (audit 2026-12-20, BUG-27): said, not skipped without a word.
    private static IEnumerable<string> LeftOut(SonglessBackup backup)
    {
        if (backup.UnreadablePlaylists > 0)
            yield return backup.UnreadablePlaylists == 1 ? T("1 playlist in the file can't be read and is left out.") : F("{0} playlists in the file can't be read and are left out.", backup.UnreadablePlaylists);
        if (backup.UnreadableSongs > 0)
            yield return backup.UnreadableSongs == 1 ? T("1 song in the file can't be used and is left out.") : F("{0} songs in the file can't be used and are left out.", backup.UnreadableSongs);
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
                // The newest lines are at the end.
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    box.UpdateLayout();
                    if (Inside(box) is { } scroller) scroller.ChangeView(0, scroller.ScrollableHeight, null, disableAnimation: true);
                });
            }
            catch (Exception e)
            {
                box.Text = e.Message;
            }
        }
        static ScrollViewer? Inside(DependencyObject root)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                if (VisualTreeHelper.GetChild(root, i) is var child && (child as ScrollViewer ?? Inside(child)) is { } found) return found;
            return null;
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
        if (box.IsLoaded) _ = Load();
        else box.Loaded += (_, _) => _ = Load();
    }

    // MARK: About

    private void BuildAboutPage()
    {
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = $"{F("Version {0}", ProductInfo.Version)} · Windows App SDK 1.8 · .NET {Environment.Version}", Style = Ui.Style("OpenMusicSecondaryCaptionStyle") });
        var icon = new Image { Source = new BitmapImage(new Uri("ms-appx:///Assets/Songless.png")), Width = 48, Height = 48 };
        Body.Children.Add(Card(icon, ProductInfo.Name, text, null, "AboutCard"));
        AddAboutLinks();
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
    internal static Button NavCard(string glyph, string title, string caption, Action open)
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
        }.AsCard();
        AutomationProperties.SetName(button, title);
        button.Click += (_, _) => open();
        return button;
    }

    internal static ToggleSwitch Toggle(bool on, Action<bool> changed, string id)
    {
        var toggle = new ToggleSwitch { IsOn = on, OnContent = T("On"), OffContent = T("Off"), MinWidth = 0 };
        AutomationProperties.SetAutomationId(toggle, id);
        toggle.Toggled += (_, _) => changed(toggle.IsOn);
        return toggle;
    }

    internal static ComboBox Combo(IReadOnlyList<(string Tag, string Text)> options, string selected, Action<string> changed, string id)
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

    // MARK: YouTube Music

    private void BuildYouTube()
    {
        var services = App.Services;
        var status = services.Provider.AuthStatus;
        var check = services.YouTube?.SignInNeedsCheck == true;
        var unreadable = services.YouTube?.SignInCheckUnreadable == true;
        var shape = $"{status.State}|{status.Account?.Id}|{status.Account?.Name}|{check}|{unreadable}";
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
            if (check && services.YouTube is { } youtube)
            {
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                actions.Children.Add(Plain(T("Check Again"), "SettingsCheckYouTube", () => youtube.CheckSignInAgainAsync()));
                if (unreadable)
                {
                    section.Children.Add(Card("\uE7BA", T("YouTube changed something. Songless needs an update."),
                        T("Your sign-in stays saved."), actions, "YouTubeCheckCard"));
                }
                else
                {
                    actions.Children.Add(Plain(T("Sign In"), "SettingsSignInYouTubeAgain", () =>
                    {
                        ShellPage.Current.SignInToYouTube();
                        return Task.CompletedTask;
                    }));
                    section.Children.Add(Card("\uE7BA", T("Check your sign-in"),
                        T("YouTube didn't confirm this sign-in. It stays saved. Check again, or sign in again if your library doesn't load."), actions, "YouTubeCheckCard"));
                }
            }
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
    }

    // MARK: Pieces

    internal static Grid Card(object icon, string title, string caption, FrameworkElement? right, string? id = null)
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
            // A choice beside the title is named by it (BUG-23: Sleep Timer, On Lock and the others had no name).
            AccessibleNames.Name(right, title);
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);
            var wide = 0.0;
            grid.SizeChanged += (_, _) => MakeRoom(grid, right, ref wide);
        }
        if (id is not null) AutomationProperties.SetAutomationId(grid, id);
        AutomationProperties.SetName(grid, title);
        return grid;
    }

    /// <summary>The words of a card keep room to be read: in a narrow window, or with large text, what is chosen stands below
    /// them.</summary>
    /// <param name="wide">How wide <paramref name="right"/> is beside them.</param>
    private static void MakeRoom(Grid card, FrameworkElement right, ref double wide)
    {
        const double least = 190;
        var isBelow = Grid.GetRow(right) == 1;
        if (!isBelow) wide = right.DesiredSize.Width;
        var room = card.ActualWidth - card.Padding.Left - card.Padding.Right - card.ColumnDefinitions[0].ActualWidth - 2 * card.ColumnSpacing - wide;
        if (room < least == isBelow) return;
        card.RowDefinitions.Clear();
        if (!isBelow)
        {
            card.RowDefinitions.Add(new RowDefinition());
            card.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        card.RowSpacing = isBelow ? 0 : 10;
        Grid.SetRow(right, isBelow ? 0 : 1);
        Grid.SetColumn(right, isBelow ? 2 : 1);
        right.HorizontalAlignment = isBelow ? HorizontalAlignment.Right : HorizontalAlignment.Left;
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
