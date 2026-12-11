using OpenMusic.App.Controls;
using OpenMusic.App.Pages;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Sync;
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
    private readonly Dictionary<string, NavigationViewItem> _playlistItems = [];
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
            Grid.SetRow(_remoteNowPlaying, 1);
            Root.Children.Add(_remoteNowPlaying);
        }
        if (_remoteNowPlaying is null || show == _remoteNowPlaying.IsOpen) return;
        if (show)
        {
            if (IsNowPlayingOpen) ShowNowPlaying(false);
            _remoteNowPlaying.Open();
        }
        else _remoteNowPlaying.Close();
    }

    public bool IsRemoteNowPlayingOpen => _remoteNowPlaying?.IsOpen == true;
    public Frame ContentFrameElement => ContentFrame;
    public NowPlayingBarAccess BarAccess => new(Bar);

    public ShellPage(MainWindow window)
    {
        _window = window;
        Current = this;
        InitializeComponent();
        OpenMusic.App.Services.Strings.Localize(this);
        AddShellNavItems();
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
        Bar.LyricsToggled += on => ShowPane(on ? SidePaneTab.Lyrics : null);
        Bar.QueueToggled += on => ShowPane(on ? SidePaneTab.UpNext : null);
        Bar.NowPlayingRequested += () => ShowNowPlaying(!IsNowPlayingOpen);
        Bar.MiniPlayerRequested += () => _window.ShowMiniPlayer();
        SidePane.CloseRequested += () => ShowPane(null);
        // Switching tabs in the pane: the bar's Lyrics and Playing Next buttons follow.
        SidePane.TabChanged += tab => Bar.SetPaneState(tab);
        NowPlaying.CloseRequested += () => ShowNowPlaying(false);
        ContinueBar.IsOpen = false;
        ApproveBar.IsOpen = false;
        PageErrorBar.IsOpen = false;
        NoticeBar.IsOpen = false;
        UpdateBar.IsOpen = false;
        Onboarding.Finished += FinishOnboarding;
        foreach (var bar in new[] { ContinueBar, ApproveBar, PageErrorBar, NoticeBar, UpdateBar })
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
        services.Provider.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(IMusicProvider.AuthStatus)) DispatcherQueue.TryEnqueue(UpdateAccount);
        };
        if (services.Sync is { } sync) AttachSync(sync);
        else if (services.Options.DemoSync)
        {
            ContinueBar.Title = Strings.F("Continue from {0}", "Riley's iPhone");
            ContinueBar.Message = "One More Time · Daft Punk";
            ContinueBar.IsOpen = true;
        }
        _ = LoadPlaylistsAsync();
        // The first run covers the window from the start (Home loads behind it), so nothing flashes before it.
        if (OnboardingStartStep() is { } first) ShowOnboarding(first);
        var screen = services.Options.Screen ?? "home";
        await OpenScreenAsync(screen);
        if (services.Options.Pane == "lyrics") ShowPane(SidePaneTab.Lyrics);
        if (services.Options.Pane == "queue") ShowPane(SidePaneTab.UpNext);
        if (services.Options.Link is { } link) HandleLink(link);
        InitUpdates();
        InitOfflineBar();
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

    private void UpdateAccount()
    {
        var account = App.Services.Provider.AuthStatus.Account;
        AccountPicture.DisplayName = account?.Name ?? "";
        AccountPicture.ProfilePicture = account?.Avatar is { } avatar ? new BitmapImage(avatar) { DecodePixelWidth = 56 } : null;
        ToolTipService.SetToolTip(AccountButton, account is null ? Strings.T("Sign in") : $"{account.Name}{(account.Detail is { } d ? " · " + d : "")}");
    }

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

    private void AccountMenu_Opening(object? sender, object e)
    {
        var menu = AccountMenu;
        menu.Items.Clear();
        var services = App.Services;
        var status = services.Provider.AuthStatus;
        var header = new MenuFlyoutItem
        {
            Text = status.Account is { } account ? Strings.F("YouTube Music: {0}", account.Name) : Strings.T("YouTube Music: not signed in"),
            IsEnabled = false,
            Icon = new FontIcon { Glyph = "\uE8D6" },
        };
        menu.Items.Add(header);
        if (services.YouTube is not null)
        {
            if (status.IsSignedIn)
            {
                menu.Items.Add(Item("Switch Account…", "\uE8AB", () => _ = SwitchYouTubeAccountAsync(), "MenuSwitchYouTube"));
                menu.Items.Add(Item("Sign Out of YouTube Music…", "\uF3B1", () => _ = SignOutOfYouTubeAsync(), "MenuSignOutYouTube"));
            }
            else
            {
                menu.Items.Add(Item("Sign In to YouTube Music…", "\uE77B", SignInToYouTube, "MenuSignInYouTube"));
            }
        }
        if (services.Sync is { } sync)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(sync.Account.User is { } user
                ? new MenuFlyoutItem { Text = Strings.F("{0}: {1}", ProductInfo.Name, user.DisplayName), IsEnabled = false, Icon = new FontIcon { Glyph = "\uE77B" } }
                : Item(Strings.F("Sign In to {0}…", ProductInfo.Name), "\uE8AF", () => _ = SignInToOpenMusicAsync(), "MenuSignInOpenMusic"));
        }
        AddPrivateSessionItems(menu);
        menu.Items.Add(new MenuFlyoutSeparator());
        AddShellMenuItems(menu);
        menu.Items.Add(Item(Strings.T("Settings"), "\uE713", () => Navigate("settings"), "MenuSettings"));
        var help = new MenuFlyoutSubItem { Text = Strings.T("Help"), Icon = new FontIcon { Glyph = "\uE897" } };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(help, "MenuHelp");
        var keys = Item(Strings.T("Keyboard Shortcuts"), "\uE765", () => _ = Shortcuts.ShowDialogAsync(), "MenuShortcuts");
        keys.KeyboardAcceleratorTextOverride = "Ctrl+/";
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

    /// <summary>Signs out of YouTube Music here, or on every device when sync can (the question names both).</summary>
    public async Task SignOutOfYouTubeAsync()
    {
        var services = App.Services;
        var sync = services.Sync;
        var everywhere = false;
        if (sync?.CanSignOutEverywhere == true)
        {
            var dialog = new ContentDialog
            {
                Title = Strings.T("Sign out of YouTube Music?"),
                Content = Strings.F("Sign out on this PC only, or on all your devices that use {0}.", ProductInfo.Name),
                PrimaryButtonText = Strings.T("This PC"),
                SecondaryButtonText = Strings.T("All Devices"),
                CloseButtonText = Strings.T("Cancel"),
                DefaultButton = ContentDialogButton.Primary,
            };
            var result = await Dialogs.ShowAsync(dialog);
            if (result == ContentDialogResult.None) return;
            everywhere = result == ContentDialogResult.Secondary;
        }
        try
        {
            if (sync is not null) await sync.SignOutOfYouTubeAsync(everywhere);
            else await services.Provider.TrySignOutAsync();
            ShowNotice(everywhere ? Strings.T("Signed out of YouTube Music on all your devices") : Strings.T("Signed out of YouTube Music"), InfoBarSeverity.Informational);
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

    public async Task SignInToOpenMusicAsync()
    {
        if (App.Services.Sync is not { } sync) return;
        if (await OpenMusicSignInDialog.ShowAsync(sync)) await sync.DidSignInAsync();
    }

    // MARK: Sync

    private void AttachSync(SyncHub sync)
    {
        sync.Notice += (text, problem) => ShowNotice(text, problem ? InfoBarSeverity.Warning : InfoBarSeverity.Success);
        sync.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SyncHub.ContinueSuggestion) or nameof(SyncHub.Service)) UpdateContinueBar();
            if (e.PropertyName is nameof(SyncHub.Service) or nameof(SyncHub.Account)) UpdateApproveBar();
            // Approved since: the "needs to be approved" message is no longer true.
            if (_approvalShown && sync.HasKey)
            {
                _approvalShown = false;
                PageErrorBar.IsOpen = false;
            }
        };
        sync.PlayHereFailed += (device, title, error) => ShowPlayHereFailed(sync, device, title, error);
        // The first run shows the codes on its own Approve step (also when they arrive before it gets there); elsewhere they
        // come up as a dialog.
        sync.CompareRequested += comparison =>
        {
            if (!IsOnboarding) _ = KeyDialogs.CompareAsync(sync, comparison);
        };
        sync.KeyRequested += request => _ = KeyDialogs.AllowAsync(sync, request);
        UpdateContinueBar();
    }

    private string? _continueShown;
    /// <summary>The suggestion a failed Play Here was for: its InfoBar stays closed (the failure's warning, with Try
    /// Again, takes its place) until the other device plays something else.</summary>
    private string? _continueSuppressed;

    /// <summary>One warning for a Play Here that didn't start, in place of the Continue InfoBar: what failed, where it
    /// still plays, and Try Again. The technical reason goes to the log.</summary>
    private void ShowPlayHereFailed(SyncHub sync, OpenMusic.Sync.DeviceId device, string? title, OpenMusic.Sync.SyncException error)
    {
        _continueSuppressed = _continueShown;
        ContinueBar.IsOpen = false;
        var name = sync.DeviceName(device);
        var where = sync.IsPlayingOn(device) ? Strings.F("It's still playing on {0}.", name) : Strings.F("Nothing changed on {0}.", name);
        var heading = title is null ? Strings.T("Couldn't continue here") : Strings.F("Couldn't play {0} on this PC", title);
        // A failure Try Again can't fix (a service not signed in, no sign-in key yet) says why and points to Settings.
        if (error.Kind is OpenMusic.Sync.SyncErrorKind.ProviderUnavailable or OpenMusic.Sync.SyncErrorKind.NeedsKey or OpenMusic.Sync.SyncErrorKind.NotSignedIn)
            ShowPageError(heading, $"{error.Message} {where}", Strings.T("Open Settings"), () =>
            {
                Navigate("settings");
                return Task.CompletedTask;
            });
        else ShowPageError(heading, where, Strings.T("Try Again"), () => sync.PlayHereAsync(device));
    }

    private void UpdateContinueBar()
    {
        var suggestion = App.Services.Sync?.ContinueSuggestion;
        if (suggestion is null)
        {
            _continueShown = null;
            ContinueBar.IsOpen = false;
            return;
        }
        var track = suggestion.Playback.Track;
        var key = $"{suggestion.Device.Id.Value}|{track?.Id ?? "sealed"}|{suggestion.IsPlaying}";
        if (key == _continueSuppressed) return;
        _continueSuppressed = null;
        if (key == _continueShown && ContinueBar.IsOpen) return;
        _continueShown = key;
        ContinueBar.Title = Strings.F("Continue from {0}", suggestion.Device.Name);
        if (track is not null)
        {
            ContinueBar.Message = $"{track.DisplayTitle} · {track.ArtistLine}{(suggestion.IsPlaying ? "" : " (paused)")}";
        }
        else
        {
            // Sealed: this PC isn't approved yet, so it sees that the device plays and where, not the song.
            var at = App.Services.Sync?.Coordinator.LivePosition(suggestion.Device.Id) is { } p ? $" · {Format.Time(p)}" : "";
            ContinueBar.Message = $"{(suggestion.IsPlaying ? Strings.T("Playing") : Strings.T("Paused"))} on {suggestion.Device.Name}{at}";
        }
        ContinueBar.Tag = suggestion.Device.Id;
        ContinueBar.IsOpen = true;
    }

    private async void ContinuePlayHere_Click(object sender, RoutedEventArgs e)
    {
        if (App.Services.Sync is not { } sync || ContinueBar.Tag is not OpenMusic.Sync.DeviceId device) return;
        if (!sync.HasKey)
        {
            ShowNeedsApproval(sync.DeviceName(device));
            return;
        }
        ContinuePlayHere.IsEnabled = false;
        try { await sync.PlayHereAsync(device); }
        finally { ContinuePlayHere.IsEnabled = true; }
        UpdateContinueBar();
    }

    private void ContinueBar_CloseButtonClick(InfoBar sender, object args) => App.Services.Sync?.Coordinator.DismissSuggestion();

    /// <summary><c>songless://</c> links: the commands (ShellPage.Links.cs), a hub's pairing link, the sign-in callback
    /// from the browser.</summary>
    public void HandleLink(Uri link)
    {
        Log.Info($"link: {link.Scheme}://{link.Host}");
        if (HandleCommandLink(link)) return;
        // songless://pair?hub=…&code=… (a hub's pairing link): Settings › Devices with it filled in.
        if (link.Host == "pair" && Songless.Hub.Protocol.PairingUri.TryParse(link.OriginalString, out _))
        {
            Pages.SettingsPage.PendingPairLink = link.OriginalString;
            Navigate("settings", "devices");
            return;
        }
        if (!BrowserSignIn.HandleCallback(link)) Log.Info("link: not one Songless handles; ignored");
    }

    // MARK: First run

    public bool IsOnboarding => Onboarding.Visibility == Visibility.Visible;

    /// <summary>Where the first run starts at launch, or null when it's done (or this is a demo or snapshot run).</summary>
    private static OnboardingView.Step? OnboardingStartStep()
    {
        var services = App.Services;
        if (services.Options.Onboarding) return OnboardingView.Step.Welcome;
        if (services.IsDemo || services.Options.IsSnapshot || services.Sync is null) return null;
        var values = services.Settings.Values;
        // A restart to switch servers comes back to Sync, even when the flow had been finished before (--onboarding).
        if (values.OnboardingResume == "sync") return OnboardingView.Step.Sync;
        return values.WelcomeDone ? null : OnboardingView.Step.Welcome;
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

#if DEBUG
    public void OnboardingPreviewApprove(string holder, string code) => Onboarding.PreviewApprove(holder, code);
#endif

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
        AppTitleBar.IsBackButtonEnabled = ContentFrame.CanGoBack;
        if (ContentFrame.Content?.GetType() != typeof(ShelvesPage)) Navigate("home");
        UpdateContinueBar();
        UpdateApproveBar();
        UpdateAccount();
        // Focus the page quietly, not the first control XAML finds.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => ContentFrame.Focus(FocusState.Pointer));
    }

    private bool _approveBarDismissed;

    /// <summary>The quiet "Approve this PC" banner: signed in and registered, another device holds the key, this PC doesn't
    /// yet. It stays until the PC is approved (closing it hides it until the next launch).</summary>
    private void UpdateApproveBar()
    {
        if (App.Services.Sync is not { } sync || IsOnboarding)
        {
            ApproveBar.IsOpen = false;
            return;
        }
        var service = sync.Service;
        var needed = sync.Account.IsSignedIn && service.IsRegistered && service.KeyHolders.Count > 0
                     && service.KeyStatus is not (KeyStatus.Available or KeyStatus.None);
        if (!needed || _approveBarDismissed)
        {
            ApproveBar.IsOpen = false;
            if (!needed) _approveBarDismissed = false;
            return;
        }
        var holder = service.KeyStatus is KeyStatus.Comparing c ? c.Comparison.HolderName
            : service.KeyHolders is { Count: 1 } one ? one[0].Name : "your other device";
        ApproveBar.Title = Strings.T("Approve this PC");
        ApproveBar.Message = service.KeyStatus is KeyStatus.Comparing
            ? $"{holder} is ready: compare the codes to finish."
            : Strings.F("Open {0} on {1} to approve this PC. Until then, your sign-ins and what plays elsewhere stay locked here.", ProductInfo.Name, holder);
        ApproveBarAction.Content = service.KeyStatus is KeyStatus.Comparing ? Strings.T("Compare Codes") : Strings.T("Details");
        ApproveBar.IsOpen = true;
    }

    private void ApproveBar_CloseButtonClick(InfoBar sender, object args) => _approveBarDismissed = true;

    private void ApproveBarAction_Click(object sender, RoutedEventArgs e)
    {
        if (App.Services.Sync is not { } sync) return;
        if (sync.Service.KeyStatus is KeyStatus.Comparing c) _ = KeyDialogs.CompareAsync(sync, c.Comparison);
        else Navigate("settings");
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
        NoticeBar.Title = "";
        NoticeBar.Message = Shown(text);
        NoticeBar.Severity = severity;
        NoticeBar.IsOpen = true;
    }

    private Action? _toastAction;

    private void ShowToast(string text, InfoBarSeverity severity, string? action, Action? run)
    {
        ToastText.Text = text;
        ToastIcon.Glyph = severity == InfoBarSeverity.Success ? "\uE73E" : "\uE946";
        ToastIcon.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[
            severity == InfoBarSeverity.Success ? "SystemFillColorSuccessBrush" : "AccentTextFillColorPrimaryBrush"];
        _toastAction = run;
        ToastAction.Content = action;
        ToastAction.Visibility = run is null ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(ToastAction, action == Strings.T("Undo") ? Shortcuts.Tip(action, "undo") : null);
        ToolTipService.SetToolTip(ToastClose, Strings.T("Close"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ToastClose, Strings.T("Close"));
        Toast.Visibility = Visibility.Visible;
        _noticeTimer?.Cancel();
        // With an action, long enough to reach it.
        _noticeTimer = DispatcherTimerLite.After(TimeSpan.FromSeconds(run is null ? 4 : 8), HideToast);
    }

    private void HideToast()
    {
        Toast.Visibility = Visibility.Collapsed;
        _toastAction = null;
    }

    private void ToastAction_Click(object sender, RoutedEventArgs e)
    {
        var run = _toastAction;
        HideToast();
        run?.Invoke();
    }

    private void ToastClose_Click(object sender, RoutedEventArgs e) => HideToast();

    /// <summary>Ctrl+Z and the toasts' Undo: takes back the last undoable change (Clear Playing Next, a removal).</summary>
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

    /// <summary>Play Here before this PC was given the vault key: what plays elsewhere can't be opened here yet.</summary>
    public void ShowNeedsApproval(string deviceName)
    {
        _approvalShown = true;
        ShowPageError(Strings.T("This PC needs to be approved first"),
            Strings.F("To play what {0} is playing, approve this PC on a device that's already set up. Settings › Devices shows how.", deviceName),
            Strings.T("Open Settings"), () =>
            {
                Navigate("settings");
                return Task.CompletedTask;
            });
    }

    private bool _approvalShown;

    /// <summary>Text for an InfoBar: secrets redacted, and only the first line of a server's error (Convex adds the
    /// request and its validator below it).</summary>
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
        InfoBars.Visibility = ContinueBar.IsOpen || ApproveBar.IsOpen || PageErrorBar.IsOpen || NoticeBar.IsOpen || UpdateBar.IsOpen || _offlineBar?.IsOpen == true ? Visibility.Visible : Visibility.Collapsed;

    // MARK: Playlists in the pane

    private async Task LoadPlaylistsAsync()
    {
        var generation = ++_playlistsGeneration;
        foreach (var item in _playlistItems.Values) Nav.MenuItems.Remove(item);
        _playlistItems.Clear();
        _playlistOrder.Clear();
        _groupChildren.Clear();
        PlaylistsGroup.MenuItems.Clear();
        PlaylistsGroup.Visibility = Visibility.Collapsed;
        // New items: fit them afresh (the last fit was for the old list).
        _shownPlaylists = -1;
        _shownCompact = null;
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
            }
            if (generation != _playlistsGeneration) return;
        }
        if (generation != _playlistsGeneration) return;
        // Songless's own playlists first (newest first), then the service's; the group item after them.
        Nav.MenuItems.Remove(PlaylistsGroup);
        var index = Nav.MenuItems.IndexOf(NewMixItem) + 1;
        foreach (var mix in services.Mixes.Sorted)
        {
            var key = "mix:" + mix.Id;
            var nav = new NavigationViewItem { Content = mix.Title, Tag = key, Icon = new FontIcon { Glyph = "" } };
            ToolTipService.SetToolTip(nav, $"{mix.Title}\n{Strings.T("Songless Playlist")}");
            AcceptSongs(nav, tracks =>
            {
                var added = App.Services.Mixes.Add(tracks, mix.Id);
                ShowNotice(added == 0 ? Strings.F("Already in {0}", mix.Title) : Strings.F("Added to {0}", mix.Title), InfoBarSeverity.Success);
            });
            nav.ContextFlyout = MediaMenus.ForMix(mix);
            if (Controls.MixCoverImage.For(mix, 64) is { } photo) nav.Icon = new ImageIcon { Source = photo, Width = 20, Height = 20 }; // win-n-data
            else if (mix.Covers(120).FirstOrDefault() is { } art) _ = SetPlaylistIconAsync(nav, art);
            _playlistItems[key] = nav;
            _playlistOrder.Add(nav);
            Nav.MenuItems.Insert(index++, nav);
            var child = new NavigationViewItem { Content = mix.Title, Tag = key, Icon = new FontIcon { Glyph = "" } };
            ToolTipService.SetToolTip(child, ToolTipService.GetToolTip(nav));
            _groupChildren.Add(child);
        }
        foreach (var item in items)
        {
            var pageId = AppServices.PageId(item.Playlist.Provider, item.Playlist.ProviderID);
            if (_playlistItems.ContainsKey(pageId)) continue;
            var nav = new NavigationViewItem
            {
                Content = item.Playlist.Title,
                Tag = "playlist:" + pageId,
                Icon = new FontIcon { Glyph = MediaMenus.PlaylistGlyph },
            };
            // Which service it's on, as the Library card's mark says.
            ToolTipService.SetToolTip(nav, $"{item.Playlist.Title}\n{Strings.F("On {0}", item.Playlist.Provider.DisplayName())}");
            if (item.Playlist.IsEditable && LibraryPlaylists.Services.FirstOrDefault(p => p.Id == item.Playlist.Provider) is { } owner
                && owner.Capabilities.HasFlag(ProviderCapabilities.PlaylistEditing))
                AcceptSongs(nav, tracks => _ = AddToServicePlaylistAsync(owner, item.Playlist, tracks));
            nav.ContextFlyout = MediaMenus.For(item);
            if (item.Playlist.Artwork?.Url(120) is { } art) _ = SetPlaylistIconAsync(nav, art);
            _playlistItems[pageId] = nav;
            _playlistOrder.Add(nav);
            Nav.MenuItems.Insert(index++, nav);
            var child = new NavigationViewItem { Content = item.Playlist.Title, Tag = nav.Tag, Icon = new FontIcon { Glyph = MediaMenus.PlaylistGlyph } };
            ToolTipService.SetToolTip(child, ToolTipService.GetToolTip(nav));
            if (item.Playlist.Artwork?.Url(120) is { } childArt) _ = SetPlaylistIconAsync(child, childArt);
            _groupChildren.Add(child);
        }
        Nav.MenuItems.Insert(index, PlaylistsGroup);
        UpdatePlaylistsForPane();
        // Once laid out, the pane knows how many rows fit above its footer.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, UpdatePlaylistsForPane);
    }

    private readonly List<NavigationViewItem> _playlistOrder = [];
    private readonly List<NavigationViewItem> _groupChildren = [];
    private int _shownPlaylists = -1;
    private bool? _shownCompact;

    private void Nav_DisplayModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args) => UpdatePlaylistsForPane();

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
        PlaylistsGroup.MenuItems.Clear();
        foreach (var child in _groupChildren.Skip(shown)) PlaylistsGroup.MenuItems.Add(child);
        PlaylistsGroup.Content = compact ? Strings.T("Playlists") : Strings.T("More Playlists");
        ToolTipService.SetToolTip(PlaylistsGroup, PlaylistsGroup.Content);
        PlaylistsGroup.Visibility = count > shown ? Visibility.Visible : Visibility.Collapsed;
        if (count > 0) PlaylistsHeader.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>How many playlist rows fit between the Playlists header and the pane's footer, leaving one for More
    /// Playlists when they don't all fit. Unknown before layout: all of them.</summary>
    private int PlaylistRowsThatFit(int count)
    {
        if (Nav.ContainerFromMenuItem(PlaylistsHeader) is not FrameworkElement header || Nav.FooterMenuItems.FirstOrDefault() is not { } first
            || Nav.ContainerFromMenuItem(first) is not FrameworkElement footer || header.ActualHeight <= 0) return count;
        var top = header.TransformToVisual(Nav).TransformPoint(new Windows.Foundation.Point(0, header.ActualHeight)).Y;
        var bottom = footer.TransformToVisual(Nav).TransformPoint(default).Y - 12; // the footer's divider and spacing
        const double row = 40;
        var rows = (int)Math.Floor((bottom - top) / row);
        return rows >= count ? count : Math.Max(0, rows - 1);
    }

    private void Nav_SizeChanged(object sender, SizeChangedEventArgs e) =>
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, UpdatePlaylistsForPane);

    /// <summary>A playlist's cover as its navigation icon, so playlists stay told apart when the pane is compact (the
    /// glyph stays until the cover arrives, or when there is none).</summary>
    private async Task SetPlaylistIconAsync(NavigationViewItem nav, Uri art)
    {
        var scale = XamlRoot?.RasterizationScale ?? 1.0;
        if (await ArtworkLoader.Shared.LoadAsync(art, Art.Bucket(20 * scale)) is { } source)
            nav.Icon = new ImageIcon { Source = source, Width = 20, Height = 20 };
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
    private static void AcceptSongs(NavigationViewItem nav, Action<IReadOnlyList<Track>> add)
    {
        nav.AllowDrop = true;
        nav.DragOver += (_, e) =>
        {
            if (TrackList.Dragged is null) return;
            e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
            e.DragUIOverride.Caption = Strings.F("Add to {0}", nav.Content as string ?? "");
        };
        nav.Drop += (_, _) =>
        {
            if (TrackList.Dragged is { Count: > 0 } tracks) add(tracks);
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
        var (type, arg) = tag switch
        {
            "home" => (typeof(ShelvesPage), (object?)ShelvesPage.Home),
            "new" => (typeof(ShelvesPage), ShelvesPage.New),
            "search" when parameter is null => (typeof(ShelvesPage), ShelvesPage.Browse),
            "library" => (typeof(LibraryPage), null),
            "history" => (typeof(HistoryPage), null),
            "stats" => (typeof(StatsPage), null),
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
            "settings" => (typeof(SettingsPage), parameter),
            "downloads" => (typeof(DownloadsPage), null),
            _ when tag.StartsWith("playlist:", StringComparison.Ordinal) => (typeof(PlaylistPage), tag["playlist:".Length..]),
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

    private void ContentFrame_Navigated(object sender, NavigationEventArgs e)
    {
        // Back and Forward change the page without Navigate: keep the "already showing this" check honest.
        ContentFrame.Tag = e.Parameter;
        AppTitleBar.IsBackButtonEnabled = ContentFrame.CanGoBack || IsNowPlayingOpen;
        // A new page: the last one's load error isn't about it.
        PageErrorBar.IsOpen = false;
        var tag = e.SourcePageType.Name switch
        {
            nameof(ShelvesPage) => e.Parameter as string switch { ShelvesPage.New or ShelvesPage.Browse => "search", _ => "home" },
            // Library's own pages; an album or artist can be opened from anywhere, so they mark no item.
            nameof(LibraryPage) or nameof(LibraryGridPage) or nameof(SongsPage) => "library",
            nameof(HistoryPage) or nameof(StatsPage) => "history",
            nameof(MixPage) => "mix:" + e.Parameter,
            nameof(SearchPage) => "search",
            nameof(RadioPage) => "search",
            nameof(PlaylistPage) => "playlist:" + e.Parameter,
            nameof(DevicesPage) => "devices",
            nameof(SettingsPage) => "settings",
            nameof(DownloadsPage) => "downloads",
            _ => null,
        };
        _syncingSelection = true;
        Nav.SelectedItem = tag is null ? null : FindItem(tag);
        _syncingSelection = false;
        UpdateGlowStrength();
    }

    private NavigationViewItem? FindItem(string tag) =>
        Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag as string == tag);

    private void TitleBar_BackRequested(TitleBar sender, object args) => GoBack();

    public void GoBack()
    {
        if (IsOnboarding) Onboarding.GoBack();
        else if (IsNowPlayingOpen) ShowNowPlaying(false);
        else if (ContentFrame.CanGoBack) ContentFrame.GoBack();
    }

    public void GoForward()
    {
        if (IsOnboarding || IsNowPlayingOpen) return;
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
    public bool CanCloseTopmost => IsFullscreenLyricsOpen || IsNowPlayingOpen || OpenPane is not null;

    public void CloseTopmost()
    {
        if (IsFullscreenLyricsOpen) ShowFullscreenLyrics(false);
        else if (IsNowPlayingOpen) ShowNowPlaying(false);
        else if (OpenPane is not null) ShowPane(null);
    }

    private void TitleBar_PaneToggleRequested(TitleBar sender, object args) => Nav.IsPaneOpen = !Nav.IsPaneOpen;

    // MARK: Panes

    public bool IsNowPlayingOpen => NowPlaying.Visibility == Visibility.Visible;

    public void ShowNowPlaying(bool show)
    {
        if (show == IsNowPlayingOpen) return;
        // Closing: focus goes back to the page, quietly (programmatic focus draws no focus box), not to whatever
        // control XAML picks next, which was the bar's song tile, left with a keyboard focus box and its tooltip.
        var hadFocus = !show && FocusManager.GetFocusedElement(XamlRoot) is DependencyObject focused && ListHelpers.IsInside(focused, NowPlaying);
        // The bar's Lyrics and queue buttons follow what shows: Now Playing's card while it's open (the queue there if
        // the pane had it), the pane again after.
        if (show) NowPlaying.Panel = OpenPane == SidePaneTab.UpNext ? SidePaneTab.UpNext : SidePaneTab.Lyrics;
        Bar.SetPaneState(show ? NowPlaying.Panel : OpenPane);
        NowPlaying.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (hadFocus) ContentFrame.Focus(FocusState.Programmatic);
        if (show) NowPlaying.OnShown();
        else NowPlaying.OnHidden();
        Bar.SetNowPlayingOpen(show);
        AppTitleBar.IsBackButtonEnabled = ContentFrame.CanGoBack || show;
        ScreenKeeper.Update();
    }

    public SidePaneTab? OpenPane => SidePane.Visibility == Visibility.Visible ? SidePane.Tab : null;

    /// <summary>Opens the right pane on <paramref name="tab"/>, or closes it (null).</summary>
    public void ShowPane(SidePaneTab? tab)
    {
        // Now Playing open: its card beside the cover shows the lyrics or the queue instead (no tab: the cover alone).
        if (IsNowPlayingOpen)
        {
            // Closing the queue there goes back to the lyrics.
            if (tab is null && NowPlaying.Panel == SidePaneTab.UpNext) tab = SidePaneTab.Lyrics;
            NowPlaying.Panel = tab;
            Bar.SetPaneState(tab);
            return;
        }
        if (tab is { } t)
        {
            SidePane.Tab = t;
            SidePane.Visibility = Visibility.Visible;
        }
        else
        {
            SidePane.Visibility = Visibility.Collapsed;
        }
        Bar.SetPaneState(tab);
        LayoutForWidth(ActualWidth);
    }

    public void TogglePane(SidePaneTab tab) => ShowPane((IsNowPlayingOpen ? NowPlaying.Panel : OpenPane) == tab ? null : tab);

    /// <summary>The pane pushes the content aside (pages then lay out for the narrower width); only a window too narrow
    /// to leave a page beside it lays the pane over the content.</summary>
    private void LayoutForWidth(double width)
    {
        var overlay = width < 900;
        Grid.SetColumn(SidePane, overlay ? 0 : 1);
        Grid.SetColumnSpan(SidePane, overlay ? 2 : 1);
        SidePane.HorizontalAlignment = overlay ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        SidePane.IsOverlay = overlay;
        // The search box (and its suggestions, which take its width) is as wide as the title bar allows.
        SearchBox.Width = width >= 1200 ? 440 : width >= 960 ? 360 : 280;
        Bar.LayoutForWidth(width);
    }

    // MARK: Search

    public void ClearSearch()
    {
        SearchBox.Text = "";
        SearchBox.ItemsSource = null;
    }

    public void FocusSearch() => SearchBox.Focus(FocusState.Keyboard);

#if DEBUG
    /// <summary>Debug self-test: types <paramref name="text"/> into the search box and opens its suggestions.</summary>
    public async Task ShowSuggestionsAsync(string text)
    {
        SearchBox.Focus(FocusState.Keyboard);
        SearchBox.Text = text;
        await UpdateSuggestionsAsync(SearchBox, text);
        SearchBox.IsSuggestionListOpen = true;
    }

    public void CloseSuggestions()
    {
        SearchBox.IsSuggestionListOpen = false;
        ClearSearch();
        ContentFrame.Focus(FocusState.Programmatic);
    }

    /// <summary>Debug self-test: shows or hides the Continue InfoBar (screens without it in a --demo-sync run).</summary>
    public void SetContinueBarOpen(bool open)
    {
        if (open && App.Services.Sync is null) ContinueBar.IsOpen = true;
        else if (!open) ContinueBar.IsOpen = false;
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
            suggestions = await App.Services.ProviderFor(Pages.SearchPage.LastService ?? App.Services.Provider.Id).RichSearchSuggestionsAsync(text);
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
        if (args.ChosenSuggestion is SearchSuggestion { Item: { } item })
        {
            Open(item);
            return;
        }
        var query = (args.ChosenSuggestion as SearchSuggestion)?.Text ?? args.QueryText;
        if (string.IsNullOrWhiteSpace(query) || OpenPastedLink(sender, query)) return;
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
