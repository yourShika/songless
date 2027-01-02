using OpenMusic.App.Controls;
using OpenMusic.App.Pages;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;

namespace OpenMusic.App;

/// <summary>
/// The shell: navigation, search, the right pane, Now Playing, the InfoBars above the page and the account menu.
/// Screens navigate through <see cref="Open(MediaItem)"/> and <see cref="Navigate(string, object?)"/> so every page goes
/// through one place.
/// </summary>
public sealed partial class ShellPage : Page
{
    private readonly MainWindow _window;
    private readonly Dictionary<string, PlaylistRow> _playlistItems = [];
    private bool _syncingSelection;
    private int _suggestionGeneration;
    private Func<Task>? _pageErrorAction;
    private DispatcherTimerLite? _noticeTimer;
    private int _playlistsGeneration;

    public static ShellPage Current { get; private set; } = null!;

    public UIElement TitleBarElement => AppTitleBar;

    public Border SchemeLayerElement => SchemeLayer;

    private RemoteNowPlaying? _remoteNowPlaying;

    /// <summary>Now Playing for the song another device plays (from the bar while it remote-controls one).</summary>
    public void ShowRemoteNowPlaying(bool show)
    {
        if (show && _remoteNowPlaying is null)
        {
            _remoteNowPlaying = new RemoteNowPlaying();
            // Over the page, under the right pane (which lies over it in a narrow window).
            ContentArea.Children.Insert(ContentArea.Children.IndexOf(SidePane), _remoteNowPlaying);
        }
        if (_remoteNowPlaying is null || show == _remoteNowPlaying.IsOpen) return;
        if (show)
        {
            _remoteNowPlaying.Open();
            if (IsNowPlayingOpen) ShowNowPlaying(false);
        }
        else _remoteNowPlaying.Close();
        UpdateBackButton();
        LayoutForWidth(ActualWidth);
        UpdatePageReach();
    }

    /// <summary>A page covered by Now Playing (this PC's or another device's) is out of the Tab order: Tab and Enter
    /// reached its hidden buttons (win-3). Disabled, its controls take no focus; nobody sees them meanwhile.</summary>
    private void UpdatePageReach()
    {
        var reach = !IsNowPlayingOpen && !IsRemoteNowPlayingOpen;
        if (ContentFrame.IsEnabled == reach) return;
        ContentFrame.IsEnabled = reach;
        foreach (var bar in InfoBars.Children.OfType<Control>()) bar.IsEnabled = reach;
    }

    public bool IsRemoteNowPlayingOpen => _remoteNowPlaying?.IsOpen == true;
    internal RemoteNowPlaying? RemotePlayer => _remoteNowPlaying;
    public Frame ContentFrameElement => ContentFrame;
    public NowPlayingBarAccess BarAccess => new(Bar);

    public ShellPage(MainWindow window)
    {
        _window = window;
        Current = this;
        InitializeComponent();
        OpenMusic.App.Services.Strings.Localize(this);
        AddShellNavItems();
        InitPaneWidth();
        // The title bar sits outside the tree Localize walks.
        SearchBox.PlaceholderText = Strings.T(SearchBox.PlaceholderText);
        ActualThemeChanged += (_, _) => SetTitleIcon();
        SetTitleIcon();
        AddHandler(PreviewKeyDownEvent, new KeyEventHandler(Root_PreviewKeyDown), true);
        // The mouse's side buttons go back and forward, as in a browser.
        AddHandler(PointerPressedEvent, new PointerEventHandler(Root_PointerPressed), true);
        // No player shortcuts during the first run (its buttons and fields take the keys).
        Shortcuts.Register(this, () => IsTyping(XamlRoot) || IsOnboarding || IsRecapOpen);
        Loaded += OnLoaded;
        SizeChanged += (_, e) => LayoutForWidth(e.NewSize.Width);
        ActualThemeChanged += (_, _) => _window.UpdateCaptionColors();
        Bar.LyricsToggled += ShowLyrics;
        Bar.QueueToggled += on => ShowPane(on ? SidePaneTab.UpNext : null);
        Bar.NowPlayingRequested += () => ShowNowPlaying(!IsNowPlayingOpen);
        Bar.MiniPlayerRequested += () => _window.ShowMiniPlayer();
        SidePane.CloseRequested += () => ShowPane(null);
        // Switching tabs in the pane: the bar's Lyrics and Playing Next buttons follow.
        SidePane.TabChanged += _ => UpdatePaneButtons();
        NowPlaying.CloseRequested += () => ShowNowPlaying(false);
        PageErrorBar.IsOpen = false;
        NoticeBar.IsOpen = false;
        UpdateBar.IsOpen = false;
        Onboarding.Finished += FinishOnboarding;
        foreach (var bar in new[] { PageErrorBar, NoticeBar, UpdateBar })
            bar.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (_, _) => UpdateInfoBars());
        UpdateInfoBars();
        NavHome.Content = Strings.T("Home");
        NavSearch.Content = Strings.T("Search");
        NavLibrary.Content = Strings.T("Library");
        NavHistory.Content = Strings.T("History");
        PlaylistsHeader.Content = Strings.T("Playlists");
        NewMixItem.Content = Strings.T("New Playlist");
        NavSettings.Content = Strings.T("Settings");
        var player = App.Services.PlayerViewModel;
        PageGlow.Show(player.Palette, animate: false);
        player.PaletteChanged += p => PageGlow.Show(p, animate: true);
        ActualThemeChanged += (_, _) => UpdateGlowStrength();
        ShelvesPage.Drawn += () => Splash.Ready();
        App.Services.Mixes.Changed += () => _ = LoadPlaylistsAsync();
        InitFolders();
        InitPrivateSession();
    }

    /// <summary>Home glows fully with the song's colors; other pages faintly; light theme gently.</summary>
    private void UpdateGlowStrength()
    {
        var home = ContentFrame.Content is ShelvesPage { IsHome: true };
        var light = ActualTheme == ElementTheme.Light;
        PageGlow.Strength = (home ? 1.0 : 0.55) * (light ? 0.45 : 1.0);
    }

    public LaunchSplash LaunchSplash => Splash;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        var services = App.Services;
        UpdateAccount();
        services.SessionChanged += OnSessionChanged;
        OpenMusic.Core.Support.TitleNoise.EnabledChanged += OnTitleNoiseChanged;
        foreach (var provider in services.Providers)
            provider.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(IMusicProvider.AuthStatus)) return;
                DispatcherQueue.TryEnqueue(UpdateAccount);
                if (ReferenceEquals(provider, services.Provider)) DispatcherQueue.TryEnqueue(NoteSignInCheck);
            };
        AutoBackup.Start(DispatcherQueue); // also while waiting in the tray
        await _window.Seen; // started with Windows: the rest waits until it's opened
        NoteSignInCheck();
        services.Smart.Start(DispatcherQueue);
        services.Links.Start(DispatcherQueue);
        _ = LoadPlaylistsAsync();
        // The first run covers the window from the start (Home loads behind it), so nothing flashes before it.
        switch (FirstRunAtLaunch())
        {
            case OpenMusic.Core.Support.FirstRunGate.Decision.Show: ShowOnboarding(); break;
            case OpenMusic.Core.Support.FirstRunGate.Decision.Resume: OfferToContinueSetup(); break;
        }
        var screen = services.Options.Screen ?? "home";
        await OpenScreenAsync(screen);
        if (services.Options.Pane == "lyrics") ShowPane(SidePaneTab.Lyrics);
        if (services.Options.Pane == "queue") ShowPane(SidePaneTab.UpNext);
        if (services.Options.Link is { } link) HandleLink(link);
        InitUpdates();
        InitOfflineBar();
        InitFileProblemBar();
        RunWaiting();
        _ = services.Suggestions.StartDayAsync();
    }

    /// <summary>Opens a screen by its command-line name (<c>--screen</c>): a tag, or <c>album:&lt;id&gt;</c>,
    /// <c>artist:&lt;id&gt;</c>, <c>playlist:&lt;id&gt;</c>, <c>search:&lt;query&gt;</c>. Demo runs pick sample items.</summary>
    public async Task OpenScreenAsync(string screen)
    {
        var colon = screen.IndexOf(':');
        if (colon > 0)
        {
            var (tag, arg) = (screen[..colon], screen[(colon + 1)..]);
            if (tag == "search") SearchBox.Text = arg;
            Navigate(tag, arg);
            await Task.Yield();
            return;
        }
        var mock = App.Services.Mock;
        switch (screen)
        {
            case "album" when mock is not null:
                Navigate("album", mock.DemoNowPlaying?.Album.ProviderID ?? mock.Catalog.Albums.First().ProviderID);
                break;
            case "artist" when mock is not null:
                Navigate("artist", mock.DemoNowPlaying?.Album.Artists.FirstOrDefault()?.Id ?? mock.Catalog.Artists.First().ProviderID);
                break;
            case "playlist" when mock is not null:
                var playlist = mock.Catalog.Playlists.FirstOrDefault(x => x.IsEditable) ?? mock.Catalog.Playlists.First();
                Navigate("playlist", playlist.ProviderID);
                break;
            case "search":
                var query = mock is not null ? "olivia" : "daft punk";
                SearchBox.Text = query;
                Navigate("search", query);
                break;
            case "nowplaying":
                Navigate("home");
                ShowNowPlaying(true);
                break;
            case "browse":
                Navigate("search");
                break;
            case "mix" when App.Services.Mixes.Sorted.FirstOrDefault() is { } firstMix:
                Navigate("mix", firstMix.Id.ToString());
                break;
            default:
                Navigate(screen);
                break;
        }
        await Task.Yield();
    }

    // MARK: Account

    private void OnSessionChanged()
    {
        UpdateAccount();
        App.Services.PlayerViewModel.RefreshLiked();
        _ = LoadPlaylistsAsync();
        // Pages showing the account's things load again for the new one.
        if (ContentFrame.Content is ShelvesPage or SongsPage or LibraryGridPage or PlaylistPage) Reload();
    }

    /// <summary>Settings › Now Playing › Clean Up Song Titles changed. Rows take their titles when they're made, so the
    /// pages the frame keeps are dropped (they're made again when shown) and the page on screen loads again; Settings
    /// itself lists no songs. The bar, Now Playing and the queue follow <see cref="PlayerViewModel"/>.</summary>
    private void OnTitleNoiseChanged()
    {
        var size = ContentFrame.CacheSize;
        ContentFrame.CacheSize = 0;
        ContentFrame.CacheSize = size;
        if (ContentFrame.Content is Page and not SettingsPage) Reload();
    }

    /// <summary>Loads the current page again (Try Again, a new account).</summary>
    public void Reload()
    {
        if (ContentFrame.Content is not Page page) return;
        var parameter = ContentFrame.Tag;
        ContentFrame.Tag = null;
        ContentFrame.Navigate(page.GetType(), parameter, new SuppressNavigationTransitionInfo());
        if (ContentFrame.BackStack.Count > 0) ContentFrame.BackStack.RemoveAt(ContentFrame.BackStack.Count - 1);
    }

    private bool _signInCheckNoted;

    /// <summary>Once per run: YouTube didn't confirm the saved sign-in (it stays; Settings › Services has Check Again).</summary>
    private void NoteSignInCheck()
    {
        if (_signInCheckNoted || !_window.Seen.IsCompleted || App.Services.YouTube is not { SignInNeedsCheck: true } youtube) return;
        _signInCheckNoted = true;
        if (youtube.SignInCheckUnreadable)
        {
            YouTubePageCheck.Tell();
            return;
        }
        ShowNotice(Strings.T("Check your YouTube Music sign-in"), InfoBarSeverity.Informational, Strings.T("Settings"), () => Navigate("settings", "services"));
    }

    private void AccountMenu_Opening(object? sender, object e)
    {
        var menu = AccountMenu;
        menu.Items.Clear();
        AddAccountItems(menu);
        AddPrivateSessionItems(menu);
        menu.Items.Add(new MenuFlyoutSeparator());
        AddShellMenuItems(menu);
        menu.Items.Add(Item(Strings.T("Settings"), "\uE713", () => Navigate("settings"), "MenuSettings"));
        var help = new MenuFlyoutSubItem { Text = Strings.T("Help"), Icon = new FontIcon { Glyph = "\uE897" } };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(help, "MenuHelp");
        var keys = Item(Strings.T("Keyboard Shortcuts"), "\uE765", () => _ = Shortcuts.ShowDialogAsync(), "MenuShortcuts");
        keys.KeyboardAcceleratorTextOverride = Shortcuts.KeysFor("help");
        help.Items.Add(keys);
        help.Items.Add(Item(Strings.F("About {0}", ProductInfo.Name), "\uE946", () => Navigate("settings", "about"), "MenuAbout"));
        menu.Items.Add(help);
    }

    private static MenuFlyoutItem Item(string text, string glyph, Action run, string id)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        item.Click += (_, _) => run();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(item, id);
        return item;
    }

    public void OpenAccountMenu() => AccountMenu.ShowAt(AccountButton);

    public void SignInToYouTube()
    {
        if (App.Services.YouTube is { } youtube) YouTubeSignInWindow.Show(youtube, ActualTheme);
    }

    /// <summary>Signs out of YouTube Music on this PC.</summary>
    public async Task SignOutOfYouTubeAsync()
    {
        try
        {
            await App.Services.Provider.TrySignOutAsync();
            ShowNotice(Strings.T("Signed out of YouTube Music"), InfoBarSeverity.Informational);
        }
        catch (Exception e)
        {
            ShowNotice(Strings.F("Couldn't remove the saved sign-in. {0}", e.Message), InfoBarSeverity.Error);
        }
    }

    /// <summary>The accounts and brand channels this sign-in can switch to.</summary>
    public async Task SwitchYouTubeAccountAsync()
    {
        if (App.Services.YouTube is not { } youtube) return;
        try
        {
            var list = await youtube.SwitchableAccountsAsync();
            if (list.Accounts.Count <= 1)
            {
                ShowNotice(Strings.T("This Google account has one YouTube channel. To use another Google account, sign out and sign in again."), InfoBarSeverity.Informational);
                return;
            }
            var picker = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 360 };
            foreach (var choice in list.Accounts) picker.Items.Add(new ListViewItem { Content = $"{choice.Info.Name}{(choice.Info.Detail is { } d ? " · " + d : "")}", Tag = choice });
            var dialog = new ContentDialog { Title = Strings.T("Switch account"), Content = picker, PrimaryButtonText = Strings.T("Switch"), CloseButtonText = Strings.T("Cancel"), DefaultButton = ContentDialogButton.Primary };
            if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary || (picker.SelectedItem as ListViewItem)?.Tag is not OpenMusic.Providers.YouTube.Auth.AccountChoice picked) return;
            await youtube.CommitSignInAsync(picked);
            ShowNotice(Strings.F("Switched to {0}", picked.Info.Name), InfoBarSeverity.Success);
        }
        catch (Exception e)
        {
            ShowNotice(Strings.F("Couldn't switch accounts. {0}", e.Message), InfoBarSeverity.Error);
        }
    }

    /// <summary><c>songless://</c> links: the commands (ShellPage.Links.cs) and a hub's pairing link.</summary>
    public void HandleLink(Uri link)
    {
        if (SonglessFiles.IsSonglessFile(link))
        {
            _ = SonglessFiles.OpenAsync(link.LocalPath);
            return;
        }
        Log.Info($"link: {link.Scheme}://{link.Host}");
        if (HandleCommandLink(link)) return;
        // songless://pair?hub=…&code=… (a hub's pairing link): Settings › Devices with it filled in.
        if (link.Host == "pair" && Songless.Hub.Protocol.PairingUri.TryParse(link.OriginalString, out _))
        {
            Pages.SettingsPage.PendingPairLink = link.OriginalString;
            Navigate("settings", "devices");
            return;
        }
        Log.Info("link: not one Songless handles; ignored");
    }

    // MARK: First run

    public bool IsOnboarding => Onboarding.Visibility == Visibility.Visible;

    /// <summary>The first-run setup's step on screen (for self-tests).</summary>
    public OnboardingView.Step OnboardingStep => Onboarding.Current;

    /// <summary>Whether the first-run setup shows at launch: <c>--onboarding</c> always; otherwise on a new install (no
    /// settings file yet), and again at later launches until it is finished or skipped (<c>firstRunPending</c>, set when
    /// it first shows, so closing the app during it doesn't lose it), never with a saved sign-in. An install that was in
    /// use before the setup existed, or that has a sign-in, is marked done without seeing it (the iPhone does the same,
    /// <c>FirstRun.showAtLaunch</c>). A setup left for Spotify's steps (<c>setupPaused</c>) comes back as the Continue Setup
    /// bar, also with a sign-in. Demo and snapshot runs don't show it.</summary>
    private static OpenMusic.Core.Support.FirstRunGate.Decision FirstRunAtLaunch()
    {
        var services = App.Services;
        if (services.Options.Onboarding) return OpenMusic.Core.Support.FirstRunGate.Decision.Show;
        if (services.IsDemo || services.Options.IsSnapshot) return OpenMusic.Core.Support.FirstRunGate.Decision.Hidden;
        var settings = services.Settings;
        if (settings.Values.WelcomeDone) return OpenMusic.Core.Support.FirstRunGate.Decision.Hidden;
        var secrets = Dpapi.SecretsDirectory;
        var signedIn = services.Providers.Any(p => p.AuthStatus.IsSignedIn)
                       || (Directory.Exists(secrets) && Directory.EnumerateFiles(secrets).Any());
        var decision = OpenMusic.Core.Support.FirstRunGate.Decide(settings.Values.WelcomeDone, settings.Values.FirstRunPending, settings.IsNew, signedIn, settings.Values.SetupPaused);
        switch (decision)
        {
            case OpenMusic.Core.Support.FirstRunGate.Decision.Show:
                if (!settings.Values.FirstRunPending)
                {
                    // Written at once: a listener who closes the app during the setup sees it again next time.
                    settings.Values.FirstRunPending = true;
                    settings.SaveNow();
                }
                break;
            case OpenMusic.Core.Support.FirstRunGate.Decision.MarkDone:
                settings.Values.WelcomeDone = true;
                settings.Values.FirstRunPending = false;
                settings.Save();
                Log.Info($"onboarding: not shown, marked done ({(signedIn ? "signed in" : "existing install")})");
                break;
        }
        return decision;
    }

    /// <summary>Shows the first run over the window: the shell's own controls hide (and leave the tab order) until it's done.</summary>
    public void ShowOnboarding(OnboardingView.Step step = OnboardingView.Step.Welcome)
    {
        ShowNowPlaying(false);
        Onboarding.Visibility = Visibility.Visible;
        Nav.Visibility = Visibility.Collapsed;
        Bar.Visibility = Visibility.Collapsed;
        SearchBox.Visibility = Visibility.Collapsed;
        AccountButton.Visibility = Visibility.Collapsed;
        AppTitleBar.IsPaneToggleButtonVisible = false;
        Onboarding.Start(step);
        Log.Info($"onboarding: shown at {step}");
    }

    /// <summary>The first run moved to another step: the title bar's Back follows it.</summary>
    public void OnboardingStepChanged()
    {
        if (IsOnboarding) AppTitleBar.IsBackButtonEnabled = Onboarding.CanGoBack;
    }

    private void FinishOnboarding()
    {
        Onboarding.Visibility = Visibility.Collapsed;
        Nav.Visibility = Visibility.Visible;
        Bar.Visibility = Visibility.Visible;
        SearchBox.Visibility = Visibility.Visible;
        AccountButton.Visibility = Visibility.Visible;
        AppTitleBar.IsPaneToggleButtonVisible = true;
        UpdateBackButton();
        if (ContentFrame.Content?.GetType() != typeof(ShelvesPage)) Navigate("home");
        UpdateAccount();
        // Focus the page quietly, not the first control XAML finds.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => ContentFrame.Focus(FocusState.Pointer));
    }

    public void ShowDevices() => Bar.ShowDevices();

    public void CloseDevices() => Bar.CloseDevices();

    // MARK: InfoBars

    /// <summary>
    /// A short message. A confirmation is a toast at the foot of the page that closes by itself (with
    /// <paramref name="action"/>, such as Undo, while it shows); a problem is an InfoBar above the page that stays.
    /// </summary>
    public void ShowNotice(string text, InfoBarSeverity severity, string? action = null, Action? run = null)
    {
        if (severity is InfoBarSeverity.Success or InfoBarSeverity.Informational)
        {
            ShowToast(Shown(text), severity, action, run);
            return;
        }
        // Full screen and the Recap cover the InfoBars: say it there too (the bar is still there afterwards).
        if (IsFullscreenLyricsOpen || IsRecapOpen) ShowToast(Shown(text), severity, action, run);
        NoticeBar.Title = "";
        NoticeBar.Message = Shown(text);
        NoticeBar.Severity = severity;
        NoticeBar.IsOpen = true;
    }

    /// <summary>Takes a warning away that isn't so any more.</summary>
    public void DropNotice(string text)
    {
        if (NoticeBar.IsOpen && NoticeBar.Message == Shown(text)) NoticeBar.IsOpen = false;
    }

    private Action? _toastAction;

    private void ShowToast(string text, InfoBarSeverity severity, string? action, Action? run)
    {
        ToastText.Text = text;
        var (glyph, brush) = severity switch
        {
            InfoBarSeverity.Success => ("\uE73E", "SystemFillColorSuccessBrush"),
            InfoBarSeverity.Warning => ("\uE7BA", "SystemFillColorCautionBrush"),
            InfoBarSeverity.Error => ("\uE783", "SystemFillColorCriticalBrush"),
            _ => ("\uE946", "AccentTextFillColorPrimaryBrush"),
        };
        ToastIcon.Glyph = glyph;
        ToastIcon.Foreground = Appearance.ThemeBrush(brush);
        _toastAction = run;
        ToastAction.Content = action;
        ToastAction.Visibility = run is null ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(ToastAction, action == Strings.T("Undo") ? Shortcuts.Tip(action, "undo") : null);
        ToolTipService.SetToolTip(ToastClose, Strings.T("Close"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ToastClose, Strings.T("Close"));
        Toast.Margin = Toast.Margin with { Bottom = 20 + LyricsView.TimingBarRoom() };
        Toast.Visibility = Visibility.Visible;
        _noticeTimer?.Cancel();
        // With an action, long enough to reach it; a problem, long enough to read it.
        var problem = severity is InfoBarSeverity.Warning or InfoBarSeverity.Error;
        _noticeTimer = DispatcherTimerLite.After(TimeSpan.FromSeconds(run is null && !problem ? 4 : 8), HideToast);
    }

    private void HideToast()
    {
        Toast.Visibility = Visibility.Collapsed;
        _toastAction = null;
    }

    /// <summary>Takes back a notice whose button no longer does anything.</summary>
    internal void CloseNotice(Action run)
    {
        if (_toastAction == run) HideToast();
    }

    private void ToastAction_Click(object sender, RoutedEventArgs e)
    {
        var run = _toastAction;
        _toastAt = Toast.TransformToVisual(this).TransformPoint(new Windows.Foundation.Point(Toast.ActualWidth / 2, Toast.ActualHeight));
        HideToast();
        run?.Invoke();
    }

    private void ToastClose_Click(object sender, RoutedEventArgs e) => HideToast();

    private bool _choosesVersion;
    /// <summary>The foot of the notice whose button was clicked last.</summary>
    private Windows.Foundation.Point _toastAt;

    /// <summary>The recordings that may play for a song that can't (<see cref="Controls.VersionMenu"/>), at the row it was asked
    /// from, else where the notice was.</summary>
    public async void ChooseVersion(Track song, FrameworkElement? from = null)
    {
        if (_choosesVersion) return;
        _choosesVersion = true;
        try
        {
            await Controls.VersionMenu.ShowAsync(song, App.Services.StandInChoices.Choice(SongKey.Of(song))?.Id, copy => App.Services.ChooseCopy(copy, song), menu =>
            {
                if (from is { IsLoaded: true }) menu.ShowAt(from);
                else
                    menu.ShowAt(this, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
                    {
                        Position = _toastAt,
                        Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Top,
                    });
            });
        }
        finally
        {
            _choosesVersion = false;
        }
    }

    /// <summary>Ctrl+Z and the toasts' Undo: takes back the last undoable change (Clear Queue, a removal).</summary>
    public void Undo()
    {
        var undo = App.Services.Undo;
        if (!undo.CanUndo) return;
        undo.Undo();
        // Said, since what came back may be out of sight (Playing Next with the pane closed).
        ShowNotice(Strings.T("Undone"), InfoBarSeverity.Informational);
    }

    private void SetTitleIcon() => AppTitleBar.IconSource = new ImageIconSource
    {
        ImageSource = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(ActualTheme == ElementTheme.Light
            ? "ms-appx:///Assets/SonglessSymbolOnLight.png" : "ms-appx:///Assets/SonglessSymbolOnDark.png")),
    };

    /// <summary>A page couldn't load: say so above it, with an action (Try Again, or Sign In).</summary>
    public void ShowPageError(string title, string message, string action, Func<Task>? run)
    {
        PageErrorBar.Title = title;
        PageErrorBar.Message = Shown(message);
        PageErrorAction.Content = action;
        PageErrorAction.Visibility = run is null ? Visibility.Collapsed : Visibility.Visible;
        _pageErrorAction = run;
        PageErrorBar.Severity = action == Strings.T("Sign In") || action == Strings.T("Open Settings") ? InfoBarSeverity.Informational : InfoBarSeverity.Warning;
        PageErrorBar.IsOpen = true;
    }

    public void ClearPageError() => PageErrorBar.IsOpen = false;

    /// <summary>Text for an InfoBar: secrets redacted, and only the first line of an error (a server may add details below
    /// it).</summary>
    private static string Shown(string text)
    {
        var redacted = Log.Redact(text);
        var line = redacted.Split('\n', 2)[0].Trim();
        return line.Length > 240 ? line[..240] + "…" : line;
    }

    private async void PageErrorAction_Click(object sender, RoutedEventArgs e)
    {
        PageErrorBar.IsOpen = false;
        if (_pageErrorAction is { } run) await run();
    }

    private void UpdateInfoBars() =>
        InfoBars.Visibility = PageErrorBar.IsOpen || NoticeBar.IsOpen || UpdateBar.IsOpen || _offlineBar?.IsOpen == true
            || _fileProblemBar?.IsOpen == true || _setupBar?.IsOpen == true ? Visibility.Visible : Visibility.Collapsed;

    // MARK: Playlists in the pane

    /// <summary>A playlist in the pane: its row, its twin under More Playlists (or the compact pane's flyout), and what
    /// songs dropped on either do.</summary>
    private sealed class PlaylistRow
    {
        public NavigationViewItem Item { get; } = new();
        public NavigationViewItem Child { get; } = new();
        public Action<IReadOnlyList<Track>>? Add { get; set; }
        /// <summary>What its icon shows, or is loading; null when the cover couldn't be loaded, so the next update asks again.</summary>
        public string? Icon { get; set; }
        public required string Key { get; init; }
        /// <summary>What it lists: a playlist (or a pinned album), or a folder.</summary>
        public ListedPlaylist? Playlist { get; set; }
        public OpenMusic.Core.Library.PlaylistFolder? Folder { get; set; }
        /// <summary>The folder it is listed in.</summary>
        public string? In { get; set; }
    }

    /// <summary>Lists the playlists, changing only what changed: rows that stay keep their cover, and the open playlist
    /// stays marked.</summary>
    private async Task LoadPlaylistsAsync()
    {
        if (!_window.Seen.IsCompleted) return; // started with Windows: they load when the window first shows
        var generation = ++_playlistsGeneration;
        var services = App.Services;
        PlaylistsHeader.Visibility = Visibility.Visible;
        // The same playlists as Library: Songless's, then each signed-in service's.
        var items = new List<MediaItem.PlaylistItem>();
        foreach (var service in LibraryPlaylists.Services)
        {
            try
            {
                items.AddRange(await LibraryPlaylists.LoadAsync(service));
            }
            catch (Exception e)
            {
                Log.Error($"playlists ({service.Id.DisplayName()}): {e.Message}");
                YouTubePageCheck.TellIf(e);
            }
            if (generation != _playlistsGeneration) return;
        }
        _libraryPlaylists = items;
        ListPlaylists();
    }

    /// <summary>The row of a Songless playlist or a service's.</summary>
    private PlaylistRow RowFor(ListedPlaylist listed, string key)
    {
        if (listed.Mix is { } mix)
            return UpdateRow(key, mix.Title, MediaMenus.KindOf(mix), App.Services.Smart.IsSmart(mix.Id) ? MediaMenus.SmartGlyph : "\uE8D6", () => MediaMenus.ForMix(mix),
                !MediaMenus.TakesSongs(mix.Id) ? null : tracks =>
            {
                var added = App.Services.Mixes.Add(tracks, mix.Id);
                App.Services.Suggestions.Added(tracks);
                ShowNotice(added == 0 ? Strings.F("Already in {0}", mix.Title) : Strings.F("Added to {0}", mix.Title), InfoBarSeverity.Success);
            }, Controls.MixCoverImage.For(mix, 64), mix.Covers(120).FirstOrDefault()); // win-n-data: the photo
        var item = listed.Item!;
        Action<IReadOnlyList<Track>>? add = null;
        if (item is MediaItem.PlaylistItem { Playlist: { IsEditable: true } playlist } && LibraryPlaylists.Services.FirstOrDefault(p => p.Id == playlist.Provider) is { } owner
            && owner.Capabilities.HasFlag(ProviderCapabilities.PlaylistEditing))
            add = tracks => _ = AddToServicePlaylistAsync(owner, playlist, tracks);
        // Which service it's on, as the Library card's mark says.
        var on = Strings.F("On {0}", item.Provider.DisplayName());
        return UpdateRow(key, item.Title, item is MediaItem.AlbumItem ? $"{Strings.T("Album")} · {on}" : on, item is MediaItem.AlbumItem ? MediaMenus.AlbumGlyph : MediaMenus.PlaylistGlyph,
            () => MediaMenus.For(item, listed.IsKept ? null : false), add, null, item.Artwork?.Url(120));
    }

    /// <summary>Puts the rows into the pane: Songless's own playlists first (newest first), then the services'; pinned ones and
    /// folders before all of them, the group item after them.</summary>
    private void ListPlaylists()
    {
        var rows = ArrangeRows();
        var keep = rows.Select(r => r.Key).ToHashSet();
        _syncingSelection = true;
        foreach (var (key, row) in _playlistItems.Where(p => !keep.Contains(p.Key)).ToList())
        {
            Nav.MenuItems.Remove(row.Item);
            _playlistItems.Remove(key);
        }
        var index = Nav.MenuItems.IndexOf(NewMixItem) + 1;
        foreach (var row in rows)
        {
            if (index >= Nav.MenuItems.Count || !ReferenceEquals(Nav.MenuItems[index], row.Item))
            {
                Nav.MenuItems.Remove(row.Item);
                Nav.MenuItems.Insert(index, row.Item);
            }
            index++;
        }
        _syncingSelection = false;
        _playlistOrder.Clear();
        _playlistOrder.AddRange(rows.Select(r => r.Item));
        _paneRows = rows;
        // Fit them afresh (the last fit was for the old list).
        _shownPlaylists = -1;
        _shownCompact = null;
        UpdatePlaylistsForPane();
        // Once laid out, the pane knows how many rows fit above its footer.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, UpdatePlaylistsForPane);
    }

    /// <summary>The row of a playlist, made or brought up to date: both its entries get the same name, menu, cover and
    /// song drop.</summary>
    private PlaylistRow UpdateRow(string key, string title, string where, string glyph, Func<MenuFlyout> menu,
        Action<IReadOnlyList<Track>>? add, BitmapImage? photo, Uri? art)
    {
        if (!_playlistItems.TryGetValue(key, out var row))
        {
            _playlistItems[key] = row = new PlaylistRow { Key = key };
            AcceptSongs(row.Item, row);
            AcceptSongs(row.Child, row);
            AcceptPlaylists(row);
        }
        row.Add = add;
        var icon = photo is not null ? $"photo:{photo.GetHashCode()}" : art?.ToString() ?? glyph;
        var newIcon = row.Icon != icon;
        row.Icon = icon;
        foreach (var nav in new[] { row.Item, row.Child })
        {
            // A long name ends in … (a plain text is cut in the middle of a letter).
            nav.Content = new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(nav, title);
            nav.Tag = key;
            nav.ContextFlyout = menu();
            ToolTipService.SetToolTip(nav, $"{title}\n{where}");
            if (!newIcon) continue;
            if (photo is not null)
            {
                nav.Icon = new ImageIcon { Source = photo, Width = 20, Height = 20 };
                continue;
            }
            nav.Icon = new FontIcon { Glyph = glyph };
            if (art is not null) _ = SetPlaylistIconAsync(row, nav, art, icon);
        }
        return row;
    }

    private readonly List<NavigationViewItem> _playlistOrder = [];
    private int _shownPlaylists = -1;
    private bool? _shownCompact;

    private void Nav_DisplayModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args)
    {
        UpdatePlaylistsForPane();
        Appearance.SetNavigationOverPage(Nav.IsPaneOpen && args.DisplayMode != NavigationViewDisplayMode.Expanded);
    }

    private void Nav_PaneOpening(NavigationView sender, object args) =>
        Appearance.SetNavigationOverPage(Nav.DisplayMode != NavigationViewDisplayMode.Expanded);

    private void Nav_PaneClosed(NavigationView sender, object args) => Appearance.SetNavigationOverPage(false);

    /// <summary>Expanded, the pane lists the playlists by name, as many as fit in whole rows above the footer, and puts
    /// the rest under a More Playlists item (no row half hidden behind Devices); compact, one Playlists item holds them
    /// all in its flyout.</summary>
    private void UpdatePlaylistsForPane()
    {
        var compact = Nav.DisplayMode != NavigationViewDisplayMode.Expanded;
        var count = _playlistOrder.Count;
        var shown = compact ? 0 : Math.Min(count, PlaylistRowsThatFit(count));
        if (shown == _shownPlaylists && compact == _shownCompact) return;
        _shownPlaylists = shown;
        _shownCompact = compact;
        for (var i = 0; i < count; i++) _playlistOrder[i].Visibility = i < shown ? Visibility.Visible : Visibility.Collapsed;
        _syncingSelection = true;
        PlaylistsGroup.MenuItems.Clear();
        FillGroup(shown);
        _syncingSelection = false;
        PlaylistsGroup.Content = compact ? Strings.T("Playlists") : Strings.T("More Playlists");
        ToolTipService.SetToolTip(PlaylistsGroup, PlaylistsGroup.Content);
        PlaylistsGroup.Visibility = count > shown ? Visibility.Visible : Visibility.Collapsed;
        if (count > 0) PlaylistsHeader.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        // The open playlist may have moved in or out of the group.
        SelectCurrentPage();
    }

    /// <summary>How many playlist rows fit between New Playlist and the pane's footer, leaving one for More
    /// Playlists when they don't all fit. Unknown before layout: all of them.</summary>
    private int PlaylistRowsThatFit(int count)
    {
        if (Nav.ContainerFromMenuItem(NewMixItem) is not FrameworkElement above || Nav.FooterMenuItems.FirstOrDefault() is not { } first
            || Nav.ContainerFromMenuItem(first) is not FrameworkElement footer || above.ActualHeight <= 0) return count;
        var top = above.TransformToVisual(Nav).TransformPoint(new Windows.Foundation.Point(0, above.ActualHeight)).Y;
        var bottom = footer.TransformToVisual(Nav).TransformPoint(default).Y - 12; // the footer's divider and spacing
        const double row = 40;
        var rows = (int)Math.Floor((bottom - top) / row);
        return rows >= count ? count : Math.Max(0, rows - 1);
    }

    private void Nav_SizeChanged(object sender, SizeChangedEventArgs e) =>
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, UpdatePlaylistsForPane);

    /// <summary>A playlist's cover as its navigation icon, so playlists stay told apart when the pane is compact (the
    /// glyph stays until the cover arrives, or when there is none). A cover that arrives after the row got another one
    /// (<paramref name="icon"/> is no longer the row's) is dropped.</summary>
    private async Task SetPlaylistIconAsync(PlaylistRow row, NavigationViewItem nav, Uri art, string icon)
    {
        var scale = XamlRoot?.RasterizationScale ?? 1.0;
        var source = await ArtworkLoader.Shared.LoadAsync(art, Art.Bucket(20 * scale));
        if (row.Icon != icon) return;
        if (source is null) row.Icon = null;
        else nav.Icon = new ImageIcon { Source = source, Width = 20, Height = 20 };
    }

    private async void NewMixItem_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e) => await NewMixAsync();

    /// <summary>Asks for a name and makes a new Songless playlist (which can hold songs from every service), then opens it.
    /// <paramref name="tracks"/> go in right away ("Add to Playlist › New Playlist…").</summary>
    public async Task<OpenMusic.Core.Library.Mix?> NewMixAsync(IReadOnlyList<Track>? tracks = null)
    {
        var box = new TextBox { PlaceholderText = Strings.Get("NewPlaylist_Placeholder", "My playlist"), MinWidth = 320 };
        var dialog = new ContentDialog
        {
            Title = Strings.Get("NewPlaylist_Title", "New Playlist"),
            Content = box,
            PrimaryButtonText = Strings.Get("Create", "Create"),
            CloseButtonText = Strings.Get("Cancel", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return null;
        var mix = App.Services.Mixes.Create(box.Text, tracks);
        App.Services.Suggestions.Added(tracks ?? []);
        if (tracks is null) Navigate("mix", mix.Id.ToString());
        else ShowNotice(Strings.Format("AddedToPlaylist", "Added to {0}", mix.Title), InfoBarSeverity.Success);
        return mix;
    }

    /// <summary>The playlists changed (New Playlist): list them again.</summary>
    public void RefreshPlaylists()
    {
        LibraryPlaylists.Forget();
        _ = LoadPlaylistsAsync();
    }

    /// <summary>Songs dragged from a list (<see cref="TrackList"/>) onto <paramref name="nav"/> go into its playlist.</summary>
    private static void AcceptSongs(NavigationViewItem nav, PlaylistRow row)
    {
        nav.DragOver += (_, e) =>
        {
            if (TrackList.Dragged is null || row.Add is null) return;
            e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
            e.DragUIOverride.Caption = Strings.F("Add to {0}", row.Playlist?.Title ?? "");
        };
        nav.Drop += (_, _) =>
        {
            if (TrackList.Dragged is { Count: > 0 } tracks) row.Add?.Invoke(tracks);
        };
    }

    /// <summary>A drop on a service playlist: only that service's songs can go in.</summary>
    private async Task AddToServicePlaylistAsync(IMusicProvider service, Playlist playlist, IReadOnlyList<Track> tracks)
    {
        var own = tracks.Where(t => t.Provider == service.Id).ToList();
        if (own.Count == 0)
        {
            ShowNotice(Strings.F("Only {0} songs can go in a {0} playlist.", service.Id.DisplayName()), InfoBarSeverity.Warning);
            return;
        }
        try
        {
            await service.AddAsync(own, playlist.ProviderID, new PlaylistWriteAccount(service.AuthStatus.Account?.Id, service.Session));
            App.Services.Suggestions.Added(own);
            App.Services.Cache.Remove($"playlist:{AppServices.PageId(playlist.Provider, playlist.ProviderID)}");
            ShowNotice(Strings.F("Added to {0}", playlist.Title), InfoBarSeverity.Success);
        }
        catch (Exception e)
        {
            ShowNotice(Strings.F("Couldn't add to {0}. {1}", playlist.Title, e.Message), InfoBarSeverity.Error);
        }
    }

    // MARK: Navigation

    public void Navigate(string tag, object? parameter = null)
    {
        ShowNowPlaying(false);
        ShowRemoteNowPlaying(false);
        // After Now Playing: leaving full screen would otherwise open Playing Next beside it.
        ShowFullscreenLyrics(false);
        var (type, arg) = tag switch
        {
            "home" => (typeof(ShelvesPage), (object?)ShelvesPage.Home),
            "new" => (typeof(ShelvesPage), ShelvesPage.New),
            "search" when parameter is null => (typeof(ShelvesPage), ShelvesPage.Browse),
            "library" => (typeof(LibraryPage), null),
            "history" => (typeof(HistoryPage), null),
            "stats" => (typeof(StatsPage), null),
            "deleted" => (typeof(RecentlyDeletedPage), null),
            "mix" => (typeof(MixPage), parameter),
            _ when tag.StartsWith("mix:", StringComparison.Ordinal) => (typeof(MixPage), tag["mix:".Length..]),
            "radio" => (typeof(RadioPage), null),
            "recent" => (typeof(LibraryGridPage), LibraryGridPage.Recent),
            "albums" => (typeof(LibraryGridPage), LibraryGridPage.Albums),
            "artists" => (typeof(LibraryGridPage), LibraryGridPage.Artists),
            "songs" => (typeof(SongsPage), SongsPage.Songs),
            "liked" => (typeof(SongsPage), SongsPage.Liked),
            "album" => (typeof(AlbumPage), parameter),
            "artist" => (typeof(ArtistPage), parameter),
            "playlist" => (typeof(PlaylistPage), parameter),
            "search" => (typeof(SearchPage), parameter),
            "devices" => (typeof(DevicesPage), null),
            "party" => (typeof(PartyPage), null),
            "sync" => (typeof(SyncPage), null),
            "yourmix" => (typeof(YourMixPage), null),
            "yearmix" => (typeof(YourMixPage), YourMixPage.OfYear),
            "finds" => (typeof(FindsPage), null),
            "yearago" => (typeof(YearAgoPage), null),
            "radar" => (typeof(RadarPage), null),
            "settings" => (typeof(SettingsPage), parameter),
            "downloads" => (typeof(DownloadsPage), null),
            "own" => (typeof(OwnFilesPage), parameter),
            "ownlist" => (typeof(OwnListPage), parameter),
            "convert" => (typeof(ConvertPage), parameter),
            "smart" => (typeof(SmartPage), parameter),
            "floworder" => (typeof(FlowOrderPage), parameter),
            "tidy" => (typeof(TidyPage), parameter),
            "versions" => (typeof(VersionsPage), parameter),
            _ when tag.StartsWith("playlist:", StringComparison.Ordinal) => (typeof(PlaylistPage), tag["playlist:".Length..]),
            _ when tag.StartsWith("album:", StringComparison.Ordinal) => (typeof(AlbumPage), tag["album:".Length..]), // pinned
            _ => (typeof(ShelvesPage), ShelvesPage.Home),
        };
        // Same page with the same argument: nothing to do (clicking the selected item again).
        if (ContentFrame.Content?.GetType() == type && Equals(ContentFrame.Tag, arg)) return;
        ContentFrame.Tag = arg;
        ContentFrame.Navigate(type, arg, new EntranceNavigationTransitionInfo());
    }

    /// <summary>Opens an album, artist or playlist page, or plays a song.</summary>
    public void Open(MediaItem item)
    {
        switch (item)
        {
            case MediaItem.AlbumItem a: Navigate("album", AppServices.PageId(a.Album.Provider, a.Album.ProviderID)); break;
            case MediaItem.ArtistItem a: Navigate("artist", AppServices.PageId(a.Artist.Provider, a.Artist.ProviderID)); break;
            case MediaItem.PlaylistItem p when p.Playlist.Extra.GetValueOrDefault("moreToken") is { } token:
                Navigate("search", "shelf:" + AppServices.PageId(p.Playlist.Provider, token)); // a mood or genre ("mood:Chill"): its playlists, from its service
                break;
            case MediaItem.PlaylistItem p: Navigate("playlist", AppServices.PageId(p.Playlist.Provider, p.Playlist.ProviderID)); break;
            case MediaItem.TrackItem t: App.Services.Player.Play(t.Track); break;
        }
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_syncingSelection) return;
        if (args.SelectedItemContainer?.Tag is string tag) Navigate(tag);
    }

    /// <summary>The selected item picked again: the selection doesn't change, but the page under Now Playing should show,
    /// and a page below the item's own (Library › Albums, search results, a Settings page) goes back to it.</summary>
    private void Nav_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer is NavigationViewItem { Tag: string tag, SelectsOnInvoked: true }) OpenItemAgain(tag);
        else if (args.InvokedItemContainer is NavigationViewItem folder) ToggleFolder(folder);
    }

    /// <summary>For the self-test: More Playlists opened or closed.</summary>
    internal void ExpandPlaylists(bool open) => PlaylistsGroup.IsExpanded = open;

    internal void OpenItemAgain(string tag)
    {
        var covered = IsNowPlayingOpen || IsRemoteNowPlayingOpen;
        ShowNowPlaying(false);
        ShowRemoteNowPlaying(false);
        // Does nothing when the item's own page shows already (a new selection navigated, or is about to).
        if (!covered) Navigate(tag);
    }

    private void ContentFrame_Navigated(object sender, NavigationEventArgs e)
    {
        // Back and Forward change the page without Navigate: keep the "already showing this" check honest.
        ContentFrame.Tag = e.Parameter;
        UpdateBackButton();
        // A new page: the last one's load error isn't about it.
        PageErrorBar.IsOpen = false;
        SelectCurrentPage();
        ShowSearchedText(e.SourcePageType, e.Parameter);
        UpdateGlowStrength();
    }

    /// <summary>Marks the navigation item of the page on screen.</summary>
    private void SelectCurrentPage()
    {
        if (ContentFrame.Content is not Page page) return;
        var parameter = ContentFrame.Tag;
        var tag = page.GetType().Name switch
        {
            nameof(ShelvesPage) => parameter as string switch { ShelvesPage.New or ShelvesPage.Browse => "search", _ => "home" },
            // Library's own pages; an album or artist can be opened from anywhere, so they mark no item.
            nameof(LibraryPage) or nameof(LibraryGridPage) or nameof(SongsPage) => "library",
            nameof(HistoryPage) => "history",
            nameof(StatsPage) => "stats",
            nameof(MixPage) => "mix:" + parameter,
            nameof(SearchPage) => "search",
            nameof(RadioPage) => "search",
            nameof(PlaylistPage) => "playlist:" + parameter,
            nameof(AlbumPage) => "album:" + parameter, // in the pane only while pinned
            nameof(DevicesPage) or nameof(PartyPage) or nameof(SyncPage) => "devices",
            nameof(SettingsPage) => "settings",
            nameof(DownloadsPage) => "downloads",
            nameof(OwnFilesPage) or nameof(OwnListPage) => "own",
            _ => null,
        };
        _syncingSelection = true;
        var item = tag is null ? null : FindItem(tag);
        // Under the closed group the group is marked: the pane can't mark an entry that isn't on screen. It refuses to
        // select an item that doesn't select when pressed, so the group does for a moment.
        if (item is not null && !PlaylistsGroup.IsExpanded && IsInGroup(item)) item = PlaylistsGroup;
        PlaylistsGroup.SelectsOnInvoked = item == PlaylistsGroup;
        Nav.SelectedItem = item;
        PlaylistsGroup.SelectsOnInvoked = false;
        _syncingSelection = false;
    }

    /// <summary>The item on show for <paramref name="tag"/>: a playlist without a row of its own is under More Playlists.</summary>
    private NavigationViewItem? FindItem(string tag) =>
        Nav.MenuItems.Concat(Nav.FooterMenuItems).Concat(GroupItems).OfType<NavigationViewItem>()
            .FirstOrDefault(i => i.Tag as string == tag && i.Visibility == Visibility.Visible);

    private void UpdateBackButton() =>
        AppTitleBar.IsBackButtonEnabled = IsOnboarding ? Onboarding.CanGoBack : ContentFrame.CanGoBack || IsNowPlayingOpen || IsRemoteNowPlayingOpen;

    private void TitleBar_BackRequested(TitleBar sender, object args) => GoBack();

    public void GoBack()
    {
        if (IsOnboarding) Onboarding.GoBack();
        else if (IsFullscreenLyricsOpen) ShowFullscreenLyrics(false);
        else if (IsNowPlayingOpen) ShowNowPlaying(false);
        else if (IsRemoteNowPlayingOpen) ShowRemoteNowPlaying(false);
        else if (ContentFrame.CanGoBack) ContentFrame.GoBack();
    }

    public void GoForward()
    {
        if (IsOnboarding || IsFullscreenLyricsOpen || IsNowPlayingOpen || IsRemoteNowPlayingOpen) return;
        if (ContentFrame.CanGoForward) ContentFrame.GoForward();
    }

    private void Root_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(this).Properties;
        if (point.IsXButton1Pressed) GoBack();
        else if (point.IsXButton2Pressed) GoForward();
        else return;
        e.Handled = true;
    }

    /// <summary>Esc has something to close: Now Playing, else the right pane.</summary>
    public bool CanCloseTopmost => IsFullscreenLyricsOpen || IsNowPlayingOpen || IsRemoteNowPlayingOpen || OpenPane is not null;

    public void CloseTopmost()
    {
        if (IsFullscreenLyricsOpen) ShowFullscreenLyrics(false);
        else if (IsNowPlayingOpen) ShowNowPlaying(false);
        else if (IsRemoteNowPlayingOpen) ShowRemoteNowPlaying(false);
        else if (OpenPane is not null) ShowPane(null);
    }

    private void TitleBar_PaneToggleRequested(TitleBar sender, object args) => SetNavigationOpen(!Nav.IsPaneOpen);

    public void SetNavigationOpen(bool open)
    {
        if (open) LayoutNavigation(IsNowPlayingOpen || IsRemoteNowPlayingOpen, ActualWidth, opening: true);
        Nav.IsPaneOpen = open;
        SidePane.Width = PaneWidthIn(ActualWidth); // a wide one makes room for the navigation, or takes it
        if (open) MakeRoomForPlayer(keepNavigation: true);
    }

    // MARK: Panes

    public bool IsNowPlayingOpen => NowPlaying.Visibility == Visibility.Visible;

    public void ShowNowPlaying(bool show)
    {
        if (show == IsNowPlayingOpen) return;
        // Closing: focus goes back to the page, quietly (programmatic focus draws no focus box), not to whatever
        // control XAML picks next, which was the bar's song tile, left with a keyboard focus box and its tooltip.
        var hadFocus = !show && FocusManager.GetFocusedElement(XamlRoot) is DependencyObject focused && ListHelpers.IsInside(focused, NowPlaying);
        // Lyrics in the pane move to the middle of Now Playing, and back to the pane when it closes with them on.
        if (show)
        {
            _lyricsFromPane = OpenPane == SidePaneTab.Lyrics;
            if (_lyricsFromPane)
            {
                SidePane.Visibility = Visibility.Collapsed;
                NowPlaying.ShowsLyrics = true;
            }
        }
        NowPlaying.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        UpdatePageReach();
        SidePane.QueueOnly = show;
        // Playing Next came along from full screen only: it goes with Now Playing.
        if (!show && _queueFromFullscreen && OpenPane == SidePaneTab.UpNext) SidePane.Visibility = Visibility.Collapsed;
        _queueFromFullscreen = false;
        if (!show && _lyricsFromPane && NowPlaying.ShowsLyrics && OpenPane is null)
        {
            SidePane.Tab = SidePaneTab.Lyrics;
            SidePane.Visibility = Visibility.Visible;
        }
        UpdatePaneButtons();
        LayoutForWidth(ActualWidth);
        if (hadFocus) ContentFrame.Focus(FocusState.Programmatic);
        if (show) NowPlaying.OnShown();
        else NowPlaying.OnHidden();
        Bar.SetNowPlayingOpen(show);
        UpdateBackButton();
        ScreenKeeper.Update();
    }

    public SidePaneTab? OpenPane => SidePane.Visibility == Visibility.Visible ? SidePane.Tab : null;

    /// <summary>The lyrics came from the right pane when Now Playing opened: closing it puts them back there.</summary>
    private bool _lyricsFromPane;

    /// <summary>Leaving full screen opened Playing Next beside Now Playing, not the listener.</summary>
    private bool _queueFromFullscreen;

    /// <summary>Lyrics on or off: in the middle of Now Playing while it's open (instead of the cover), else in the right
    /// pane.</summary>
    public void ShowLyrics(bool show)
    {
        if (!IsNowPlayingOpen)
        {
            ShowPane(show ? SidePaneTab.Lyrics : null);
            return;
        }
        NowPlaying.ShowsLyrics = show;
        UpdatePaneButtons();
    }

    private void UpdatePaneButtons() =>
        Bar.SetPaneState(IsNowPlayingOpen ? NowPlaying.ShowsLyrics : OpenPane == SidePaneTab.Lyrics, OpenPane == SidePaneTab.UpNext);

    /// <summary>Opens the right pane on <paramref name="tab"/>, or closes it (null). While Now Playing is open the pane
    /// beside it is the queue's; the lyrics show in its middle.</summary>
    public void ShowPane(SidePaneTab? tab)
    {
        if (IsNowPlayingOpen && tab == SidePaneTab.Lyrics)
        {
            ShowLyrics(true);
            return;
        }
        _queueFromFullscreen = false;
        if (tab is { } t)
        {
            SidePane.Tab = t;
            SidePane.Visibility = Visibility.Visible;
        }
        else
        {
            SidePane.Visibility = Visibility.Collapsed;
        }
        UpdatePaneButtons();
        LayoutForWidth(ActualWidth);
    }

    public void TogglePane(SidePaneTab tab)
    {
        if (IsNowPlayingOpen && tab == SidePaneTab.Lyrics) ShowLyrics(!NowPlaying.ShowsLyrics);
        else ShowPane(OpenPane == tab ? null : tab);
    }

    private const double MinPlayerWidth = 280;
    private const double CompactNavigation = 48;
    private bool _navigationBeside;

    /// <summary>While a player is open the navigation opens beside it in a narrow window too, instead of lying over the
    /// cover; pages keep NavigationView's own way.</summary>
    private void LayoutNavigation(bool player, double width, bool opening = false)
    {
        // Only once it is open: switching modes and closing the pane again would leave the narrow strip without its icons.
        var beside = player && width >= 220 + MinPlayerWidth && (_navigationBeside || opening || Nav.IsPaneOpen);
        if (beside == _navigationBeside) return;
        _navigationBeside = beside;
        var open = Nav.IsPaneOpen;
        Nav.PaneDisplayMode = beside ? NavigationViewPaneDisplayMode.Left : NavigationViewPaneDisplayMode.Auto;
        // Switching modes opens or closes the pane by itself: leave it as it was (over a page it closes).
        Nav.IsPaneOpen = (open || opening) && (beside || width >= Nav.ExpandedModeThresholdWidth);
    }

    /// <summary>Navigation, player and queue side by side need some width: without it, the one opened last stays.</summary>
    private void MakeRoomForPlayer(bool keepNavigation)
    {
        if (!_navigationBeside || !Nav.IsPaneOpen || OpenPane is null || SidePane.IsOverlay) return;
        if (ActualWidth - Nav.OpenPaneLength - SidePane.Width >= MinPlayerWidth) return;
        if (keepNavigation) ShowPane(null);
        else Nav.IsPaneOpen = false;
    }

    /// <summary>The pane pushes the content aside (pages then lay out for the narrower width); only a window too narrow
    /// to leave a page beside it lays the pane over the content.</summary>
    private void LayoutForWidth(double width)
    {
        var player = IsNowPlayingOpen || IsRemoteNowPlayingOpen;
        LayoutNavigation(player, width);
        // Beside the player both sides slim down a little in a narrow window; only a tiny one lays the queue over it.
        var slim = player && width < 1100;
        Nav.OpenPaneLength = slim ? 220 : 260;
        SidePane.Width = PaneWidthIn(width);
        var overlay = PaneLiesOver(width, player);
        Grid.SetColumn(SidePane, overlay ? 0 : 1);
        Grid.SetColumnSpan(SidePane, overlay ? 2 : 1);
        SidePane.HorizontalAlignment = overlay ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        SidePane.IsOverlay = overlay;
        MakeRoomForPlayer(keepNavigation: false);
        // The search box (and its suggestions, which take its width) is as wide as the title bar allows.
        SearchBox.Width = width >= 1200 ? 440 : width >= 960 ? 360 : 280;
        FitSearchPlaceholder();
        // A narrow title bar has no room for the words beside the search box; the tip says them.
        PrivateBadgeText.Visibility = width >= 960 ? Visibility.Visible : Visibility.Collapsed;
        Bar.LayoutForWidth(width);
    }

    // MARK: Search

    /// <summary>The search box's hint in full, or just "Search" where a language's wording doesn't fit the narrow box.</summary>
    private void FitSearchPlaceholder()
    {
        var full = Strings.T("Search songs, albums, artists");
        var probe = new TextBlock { Text = full };
        probe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        // The box's padding and its magnifier take the rest.
        SearchBox.PlaceholderText = probe.DesiredSize.Width <= SearchBox.Width - 56 ? full : Strings.T("Search");
    }

    /// <summary>What the box said when it was last used: the search on screen, or the words a song was picked with. The box
    /// keeps the focus after Enter, so focus alone doesn't mean someone is typing.</summary>
    private string? _usedSearch;

    /// <summary>The box says what the results on screen are for; other pages leave it empty. Words being typed stay.</summary>
    private void ShowSearchedText(Type page, object? parameter)
    {
        if (page == typeof(SearchPage) && parameter is string query && !query.StartsWith("shelf:", StringComparison.Ordinal))
        {
            if (SearchBox.Text != query) SearchBox.Text = query;
            _usedSearch = query;
            return;
        }
        var typing = SearchBox.Text != _usedSearch && XamlRoot is { } root && FocusManager.GetFocusedElement(root) is DependencyObject focused && ListHelpers.IsInside(focused, SearchBox);
        if (!typing && SearchBox.Text.Length > 0) ClearSearch();
    }

    public void ClearSearch()
    {
        SearchBox.Text = "";
        SearchBox.ItemsSource = null;
        _usedSearch = null;
    }

    public void FocusSearch() => SearchBox.Focus(FocusState.Keyboard);

#if DEBUG
    /// <summary>Self-test: the problem shown above the page.</summary>
    internal string TestNotice => NoticeBar.IsOpen ? NoticeBar.Message : "";

    /// <summary>Debug self-test: types <paramref name="text"/> into the search box and opens its suggestions.</summary>
    public async Task ShowSuggestionsAsync(string text)
    {
        SearchBox.Focus(FocusState.Keyboard);
        SearchBox.Text = text;
        await UpdateSuggestionsAsync(SearchBox, text);
        SearchBox.IsSuggestionListOpen = true;
    }

    /// <summary>Debug self-test: words in the focused search box, submitted as Enter does or still being typed.</summary>
    public void TypeSearch(string text, bool submit)
    {
        SearchBox.Focus(FocusState.Keyboard);
        SearchBox.Text = text;
        if (submit) Search(text);
    }

    /// <summary>Debug self-test: the search box's words, and whether it has the focus.</summary>
    public string SearchState => $"\"{SearchBox.Text}\", focus {FocusManager.GetFocusedElement(XamlRoot) is DependencyObject f && ListHelpers.IsInside(f, SearchBox)}";

    public void CloseSuggestions()
    {
        SearchBox.IsSuggestionListOpen = false;
        ClearSearch();
        ContentFrame.Focus(FocusState.Programmatic);
    }
#endif

    private async void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        if (OpenPastedLink(sender, sender.Text)) return;
        await UpdateSuggestionsAsync(sender, sender.Text);
    }

    private async Task UpdateSuggestionsAsync(AutoSuggestBox sender, string text)
    {
        var gen = ++_suggestionGeneration;
        if (string.IsNullOrWhiteSpace(text))
        {
            // An empty box offers the recent searches.
            sender.ItemsSource = App.Services.Settings.Values.RecentSearches.Take(8).Select(SearchSuggestion.ForRecent).ToList();
            return;
        }
        // Wait for a pause in typing before asking the service.
        await Task.Delay(120);
        if (gen != _suggestionGeneration) return;
        SearchSuggestions suggestions;
        try
        {
            suggestions = await App.Services.ProviderFor(Pages.SearchPage.DefaultService).RichSearchSuggestionsAsync(text);
        }
        catch (Exception)
        {
            return; // suggestions are a convenience: offline just means none
        }
        if (gen != _suggestionGeneration) return;
        sender.ItemsSource = suggestions.Queries.Select(SearchSuggestion.ForQuery)
            .Concat(suggestions.Items.Select(SearchSuggestion.ForItem)).ToList();
    }

    private void SearchBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (SearchBox.Text.Length == 0 && App.Services.Settings.Values.RecentSearches.Count > 0)
        {
            SearchBox.ItemsSource = App.Services.Settings.Values.RecentSearches.Take(8).Select(SearchSuggestion.ForRecent).ToList();
            SearchBox.IsSuggestionListOpen = true;
        }
    }

    private void SearchBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is SearchSuggestion { IsQuery: true } s) sender.Text = s.Text;
    }

    private void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        // The choice is made: the page has the keyboard (Tab, arrows, Space), the suggestions close.
        sender.IsSuggestionListOpen = false;
        DispatcherQueue.TryEnqueue(() => ContentFrame.Focus(FocusState.Programmatic));
        if (args.ChosenSuggestion is SearchSuggestion { Item: { } item })
        {
            Open(item);
            // It opened a page: the words in the box were for finding it.
            if (item is not MediaItem.TrackItem) ClearSearch();
            else _usedSearch = sender.Text;
            return;
        }
        var query = (args.ChosenSuggestion as SearchSuggestion)?.Text ?? args.QueryText;
        if (string.IsNullOrWhiteSpace(query) || OpenPastedLink(sender, query)) return;
        Search(query);
    }

    private void Search(string query)
    {
        App.Services.Settings.AddRecentSearch(query);
        Navigate("search", query.Trim());
    }

    // MARK: Keyboard

    private static bool IsTyping(XamlRoot? root) => Shortcuts.IsTyping(FocusManager.GetFocusedElement(root));

    private void Root_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!IsOnboarding) Shortcuts.HandleSpace(XamlRoot, e);
    }
}

/// <summary>Lets the snapshotter reach the bar without exposing its internals.</summary>
public readonly record struct NowPlayingBarAccess(Controls.NowPlayingBar Bar);

/// <summary>A one-shot delay on the UI thread that can be cancelled (no timer object kept running).</summary>
public sealed class DispatcherTimerLite
{
    private bool _cancelled;

    public static DispatcherTimerLite After(TimeSpan delay, Action action)
    {
        var timer = new DispatcherTimerLite();
        _ = Run(timer, delay, action);
        return timer;
    }

    private static async Task Run(DispatcherTimerLite timer, TimeSpan delay, Action action)
    {
        await Task.Delay(delay);
        if (!timer._cancelled) action();
    }

    public void Cancel() => _cancelled = true;
}
