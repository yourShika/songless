using System.ComponentModel;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Providers.SoundCloud;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using VirtualKey = Windows.System.VirtualKey;

namespace OpenMusic.App.Controls;

/// <summary>
/// The first-run setup (docs/onboarding.md): Welcome, Your Music (sign in to YouTube Music, Spotify and SoundCloud, all
/// optional), Your iPhone (the Songless Hub, optional), then Home. It shows once: finishing or skipping any step sets
/// <see cref="AppSettings.Data.WelcomeDone"/>, which no update resets. Nothing here needs an account of Songless's own:
/// sign-ins go to the services themselves, and the hub is the listener's own. UI thread only.
/// </summary>
public sealed partial class OnboardingView : UserControl
{
    public enum Step { Welcome, Services, Devices }

    /// <summary>The listener finished or skipped the setup: the shell shows Home.</summary>
    public event Action? Finished;

    public Step Current { get; private set; }
    public bool CanGoBack => Current is Step.Services or Step.Devices;

    private bool _youTubeChosen;
    private bool _finished;
    private bool _watching;

    public OnboardingView()
    {
        InitializeComponent();
        OpenMusic.App.Services.Strings.Localize(this);
        YouTubeArt.Content = BrandMarks.YouTubeMusic(64);
        SpotifyArt.Content = BrandMarks.Spotify(64);
        SoundCloudArt.Content = BrandMarks.SoundCloud(44);
        YouTubeMark.Content = BrandMarks.YouTubeMusic(40);
        SpotifyMark.Content = BrandMarks.Spotify(40);
        SoundCloudMark.Content = BrandMarks.SoundCloud(40);
        YouTubeGoogleMark.Content = BrandMarks.Google(14);
        WelcomeTitle.Text = ProductInfo.Name;
        Card.Shadow = new ThemeShadow();
        SizeChanged += (_, e) => Layout(e.NewSize);
        AddHandler(KeyDownEvent, new KeyEventHandler(Root_KeyDown), true);
    }

    // MARK: Showing

    /// <summary>Shows the setup at <paramref name="step"/> (Welcome on a first launch).</summary>
    public void Start(Step step)
    {
        _finished = false;
        Watch(true);
        Show(step);
    }

    /// <summary>Follows the services' sign-ins and the hub while the setup is on screen.</summary>
    private void Watch(bool on)
    {
        if (on == _watching) return;
        _watching = on;
        var services = App.Services;
        foreach (var provider in services.Providers)
        {
            provider.PropertyChanged -= Provider_PropertyChanged;
            if (on) provider.PropertyChanged += Provider_PropertyChanged;
        }
        services.Hub.Changed -= Hub_Changed;
        if (on) services.Hub.Changed += Hub_Changed;
    }

    private void Show(Step step)
    {
        Current = step;
        WelcomeStep.Visibility = Visible(step == Step.Welcome);
        MusicStep.Visibility = Visible(step == Step.Services);
        DevicesStep.Visibility = Visible(step == Step.Devices);
        WelcomeArt.Visibility = Visible(step == Step.Welcome);
        MusicArt.Visibility = Visible(step == Step.Services);
        DevicesArt.Visibility = Visible(step == Step.Devices);
        StepHost.VerticalAlignment = step == Step.Welcome ? VerticalAlignment.Center : VerticalAlignment.Top;
        StepHeader.Visibility = Visible(step != Step.Welcome);
        (StepTitle.Text, StepBody.Text) = step switch
        {
            Step.Services => (Strings.T("Your music"), Strings.T("Choose where your music comes from. You can change this later in Settings.")),
            Step.Devices => (Strings.T("Connect to your phone"), Strings.T("With a Songless Hub, this PC and your phone (iPhone or Android) see what the other plays, control it, and move playback between them.")),
            _ => ("", ""),
        };
        LayoutPadding();
        StepScroller.ChangeView(null, 0, null, true);
        switch (step)
        {
            case Step.Welcome:
                SetFooter(Strings.T("Get Started"), accent: true);
                break;
            case Step.Services:
                UpdateServices();
                break;
            case Step.Devices:
                UpdateHub();
                break;
        }
        UpdatePips();
        ShellPage.Current.OnboardingStepChanged();
        Animate();
        // Focus the step's main button, quietly (pointer focus draws no focus box until the keyboard moves it).
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => PrimaryButton.Focus(FocusState.Pointer));
    }

    private void Animate()
    {
        var transform = new TranslateTransform { X = 28 };
        StepHost.RenderTransform = transform;
        StepHost.Opacity = 0;
        var ease = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6 };
        var board = new Storyboard();
        var slide = new DoubleAnimation { To = 0, Duration = TimeSpan.FromMilliseconds(360), EasingFunction = ease };
        Storyboard.SetTarget(slide, transform);
        Storyboard.SetTargetProperty(slide, "X");
        var fade = new DoubleAnimation { To = 1, Duration = TimeSpan.FromMilliseconds(200) };
        Storyboard.SetTarget(fade, StepHost);
        Storyboard.SetTargetProperty(fade, "Opacity");
        board.Children.Add(slide);
        board.Children.Add(fade);
        board.Begin();
    }

    private static Visibility Visible(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    private void SetFooter(string text, bool accent)
    {
        PrimaryButton.Content = text;
        PrimaryButton.Style = (Style)Resources[accent ? "FooterAccentButtonStyle" : "FooterButtonStyle"];
        PrimaryButton.IsEnabled = true;
    }

    /// <summary>Where you are: Your music, then Your iPhone. Welcome shows none.</summary>
    private void UpdatePips()
    {
        Pips.Children.Clear();
        if (Current == Step.Welcome)
        {
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Pips, "");
            return;
        }
        const int count = 2;
        var index = Current == Step.Services ? 0 : 1;
        for (var i = 0; i < count; i++)
        {
            Pips.Children.Add(new Rectangle { Style = (Style)Resources[i == index ? "PipOnStyle" : "PipOffStyle"] });
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Pips, Strings.F("Step {0} of {1}", index + 1, count));
    }

    private void Layout(Windows.Foundation.Size size)
    {
        var narrow = size.Width < 860;
        ArtColumn.Width = narrow ? new GridLength(0) : new GridLength(5, GridUnitType.Star);
        ArtPane.Visibility = Visible(!narrow);
        WelcomeSmallIcon.Visibility = Visible(narrow);
        var shortWindow = size.Height < 600;
        Root.Padding = narrow || shortWindow ? new Thickness(16, 0, 16, 16) : new Thickness(32, 4, 32, 32);
        LayoutPadding();
        Footer.Padding = narrow ? new Thickness(28, 12, 28, 20) : new Thickness(44, 12, 44, 28);
    }

    /// <summary>Welcome has no header (its content is centered); other steps' rows start just under their heading.</summary>
    private void LayoutPadding()
    {
        var narrow = ActualWidth > 0 && ActualWidth < 860;
        var side = narrow ? 28 : 44;
        StepHeader.Padding = new Thickness(side, narrow ? 32 : 48, side, 0);
        StepHost.Padding = new Thickness(side, Current == Step.Welcome ? (narrow ? 32 : 48) : 12, side, narrow ? 16 : 20);
        HeaderDivider.Margin = new Thickness(side, 0, side, 0);
    }

    private void StepScroller_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e) =>
        HeaderDivider.Visibility = Visible(Current != Step.Welcome && StepScroller.VerticalOffset > 1);

    // MARK: Footer, Back (the title bar's), Esc

    private void Primary_Click(object sender, RoutedEventArgs e)
    {
        switch (Current)
        {
            case Step.Welcome: Show(Step.Services); break;
            case Step.Services when !App.Services.Provider.AuthStatus.IsSignedIn && !_youTubeChosen: UseYouTubeSignedOut(); break;
            case Step.Services: Show(Step.Devices); break;
            case Step.Devices: Finish(App.Services.Hub.IsPaired ? "done" : "not now"); break;
        }
    }

    public void GoBack()
    {
        if (!CanGoBack) return;
        Show(Current == Step.Devices ? Step.Services : Step.Welcome);
    }

    private void Root_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape || !CanGoBack) return;
        GoBack();
        e.Handled = true;
    }

    /// <summary>The setup is over without its last step (its Continue Setup bar was closed).</summary>
    public void Skip() => MarkDone("closed");

    /// <summary>Where Continue Setup goes on: the music step while YouTube Music is undecided, else the iPhone step.</summary>
    public Step NextUnfinishedStep => _youTubeChosen || App.Services.Provider.AuthStatus.IsSignedIn ? Step.Devices : Step.Services;

    private void Finish(string how)
    {
        if (_finished) return;
        _finished = true;
        Watch(false);
        MarkDone(how);
        Finished?.Invoke();
    }

    private void MarkDone(string how)
    {
        var settings = App.Services.Settings;
        settings.Values.WelcomeDone = true;
        settings.Values.FirstRunPending = false;
        settings.Values.SetupPaused = false;
        settings.SaveNow();
        Log.Info($"onboarding: finished at {Current} ({how})");
    }

    /// <summary>Leaves the setup for a page of Settings without finishing it: a bar over the page goes on with it, at
    /// the next launch too (until it is finished, or the bar closed).</summary>
    private void PauseThenOpen(string why, string settingsSection)
    {
        if (_finished) return;
        _finished = true;
        Watch(false);
        App.Services.Settings.Values.SetupPaused = true;
        App.Services.Settings.SaveNow();
        Log.Info($"onboarding: left at {Current} ({why})");
        Finished?.Invoke();
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            ShellPage.Current.Navigate("settings", settingsSection);
            ShellPage.Current.OfferToContinueSetup();
        });
    }

    /// <summary>Leaves the setup for a page of Settings that finishes its last step (the hub's pairing).</summary>
    private void FinishThenOpen(string how, string settingsSection)
    {
        Finish(how);
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => ShellPage.Current.Navigate("settings", settingsSection));
    }

    // MARK: Your music

    private void Provider_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IMusicProvider.AuthStatus)) DispatcherQueue.TryEnqueue(UpdateServices);
    }

    private void UpdateServices()
    {
        UpdateYouTube();
        UpdateSpotify();
        UpdateSoundCloud();
    }

    private void UpdateYouTube()
    {
        var status = App.Services.Provider.AuthStatus;
        var signedIn = status.IsSignedIn;
        var ready = signedIn || _youTubeChosen;
        YouTubeDoneIcon.Visibility = Visible(ready);
        YouTubeStatus.Text = signedIn
            ? Strings.F("Signed in as {0}", status.Account?.Name ?? Strings.T("your Google account"))
            : _youTubeChosen
                ? Strings.T("Ready to play without an account. You can sign in any time.")
                : Strings.T("Works without an account. Sign in to bring your library, likes and playlists.");
        YouTubeButtons.Visibility = Visible(!signedIn);
        // Signed-out YouTube Music counts as ready, so the step never blocks: its footer goes on without an account.
        if (Current == Step.Services) SetFooter(ready ? Strings.T("Continue") : Strings.T("Use without an account"), accent: true);
    }

    /// <summary>Spotify's sign-in needs the listener's own Spotify app (Settings › Services walks through it); signed in,
    /// the row says so.</summary>
    private void UpdateSpotify()
    {
        var services = App.Services;
        SpotifyRow.Visibility = Visible(services.Has(ProviderId.Spotify));
        if (!services.Has(ProviderId.Spotify)) return;
        var status = services.ProviderFor(ProviderId.Spotify).AuthStatus;
        SpotifySetUpButton.Visibility = Visible(!status.IsSignedIn);
        SpotifyDoneIcon.Visibility = Visible(status.IsSignedIn);
        if (status.IsSignedIn) SpotifyStatus.Text = Strings.F("Signed in as {0}", status.Account?.Name ?? "Spotify");
    }

    private void UpdateSoundCloud()
    {
        var services = App.Services;
        SoundCloudRow.Visibility = Visible(services.Has(ProviderId.SoundCloud));
        if (!services.Has(ProviderId.SoundCloud)) return;
        var provider = services.ProviderFor(ProviderId.SoundCloud);
        var status = provider.AuthStatus;
        SoundCloudDoneIcon.Visibility = Visible(status.IsSignedIn);
        SoundCloudStatus.Text = status.IsSignedIn
            ? Strings.F("Signed in as {0}", status.Account?.Name ?? "SoundCloud")
            : status.State == AuthState.Failed && status.Message is { } why
                ? why
                : Strings.T("Search and play without an account. Sign in for your likes, playlists and the artists you follow.");
        // The demo's SoundCloud is the mock catalog: nothing to sign in to.
        SoundCloudSignInButton.Visibility = Visible(!status.IsSignedIn && provider is SoundCloudProvider);
        SoundCloudSignInButton.Content = status.State == AuthState.SigningIn ? Strings.T("Signing In…") : Strings.T("Sign In");
    }

    /// <summary>The two buttons sit side by side while they fit (large text sizes stack them).</summary>
    private void YouTubeButtons_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var available = YouTubeStatus.ActualWidth;
        if (available <= 0) return;
        YouTubeSignInButton.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var orientation = YouTubeSignInButton.DesiredSize.Width > available + 1 ? Orientation.Vertical : Orientation.Horizontal;
        if (YouTubeButtons.Orientation != orientation) YouTubeButtons.Orientation = orientation;
    }

    private void YouTubeSignIn_Click(object sender, RoutedEventArgs e)
    {
        Log.Info("onboarding: YouTube Music sign-in");
        ShellPage.Current.SignInToYouTube();
    }

    /// <summary>YouTube Music without an account: ready, and on to the next step in the same tap.</summary>
    private void UseYouTubeSignedOut()
    {
        _youTubeChosen = true;
        Log.Info("onboarding: YouTube Music without an account");
        UpdateYouTube();
        Show(Step.Devices);
    }

    /// <summary>Spotify signs in through the listener's own Spotify app, a few steps that Settings › Services shows: leave
    /// the setup for them, with a way back to it (YouTube Music and SoundCloud work meanwhile).</summary>
    private void SpotifySetUp_Click(object sender, RoutedEventArgs e) => PauseThenOpen("spotify setup", "services");

    /// <summary>SoundCloud signs in on soundcloud.com in a window of its own; the row follows the provider's status.</summary>
    private void SoundCloudSignIn_Click(object sender, RoutedEventArgs e)
    {
        if (App.Services.SoundCloud is not { } soundCloud) return;
        Log.Info("onboarding: SoundCloud sign-in");
        SoundCloudSignInWindow.Show(soundCloud, ActualTheme);
    }

    // MARK: Your iPhone (the Songless Hub)

    private void Hub_Changed()
    {
        if (Current == Step.Devices) UpdateHub();
    }

    private void UpdateHub()
    {
        var hub = App.Services.Hub;
        HubDoneIcon.Visibility = Visible(hub.IsPaired);
        HubStatus.Text = hub.IsPaired
            ? hub.StatusText
            : hub.IsAllowed
                ? Strings.T("A small relay you run yourself, on this PC or another computer at home. Nothing goes through a cloud.")
                : hub.StatusText;
        HubSetUpButton.Visibility = Visible(hub.IsAllowed && !hub.IsPaired);
        SetFooter(hub.IsPaired ? Strings.T("Done") : Strings.T("Not Now"), accent: hub.IsPaired);
    }

    /// <summary>Pairing is in Settings › Devices (run the hub here, or enter another hub's code): leave the setup for it.</summary>
    private void HubSetUp_Click(object sender, RoutedEventArgs e) => FinishThenOpen("hub setup", "devices");
}
