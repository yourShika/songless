using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Providers.SoundCloud;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace OpenMusic.App;

// The account button and its menu know all three services, and the hint that goes on with a setup left for Settings.

public sealed partial class ShellPage
{
    /// <summary>The services that are signed in, YouTube Music first.</summary>
    private static List<(IMusicProvider Service, AccountInfo Account)> SignedInServices()
    {
        var main = App.Services.Provider;
        var list = new List<(IMusicProvider, AccountInfo)>();
        foreach (var service in App.Services.Providers.OrderBy(p => ReferenceEquals(p, main) ? 0 : 1))
            if (service.AuthStatus.Account is { } account) list.Add((service, account));
        return list;
    }

    private void UpdateAccount()
    {
        var accounts = SignedInServices();
        // The picture of the first service that has an account.
        var first = accounts.Select(a => a.Account).FirstOrDefault();
        AccountPicture.DisplayName = first?.Name ?? "";
        AccountPicture.ProfilePicture = first?.Avatar is { } avatar ? new BitmapImage(avatar) { DecodePixelWidth = 56 } : null;
        var tip = accounts.Count == 0
            ? Strings.T("Sign in")
            : string.Join('\n', accounts.Select(a => $"{a.Service.Id.DisplayName()}: {a.Account.Name}{(a.Account.Detail is { } d ? " · " + d : "")}"));
        ToolTipService.SetToolTip(AccountButton, tip);
        // What the button is, then who is signed in: the XAML's English name stayed otherwise (win-2).
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(AccountButton, Strings.T("Account and help"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(AccountButton, tip.Replace("\n", "; ", StringComparison.Ordinal));
    }

    /// <summary>The account menu's top: each service with its account or "not signed in", and its sign-in or sign-out.</summary>
    private void AddAccountItems(MenuFlyout menu)
    {
        var services = App.Services;
        menu.Items.Add(AccountHeader(services.Provider));
        if (services.YouTube is not null)
        {
            if (services.Provider.AuthStatus.IsSignedIn)
            {
                menu.Items.Add(Item(Strings.T("Switch Account…"), "\uE8AB", () => _ = SwitchYouTubeAccountAsync(), "MenuSwitchYouTube"));
                menu.Items.Add(Item(Strings.F("Sign Out of {0}…", "YouTube Music"), "\uF3B1", () => _ = SignOutOfYouTubeAsync(), "MenuSignOutYouTube"));
            }
            else
            {
                menu.Items.Add(Item(Strings.F("Sign In to {0}…", "YouTube Music"), "\uE77B", SignInToYouTube, "MenuSignInYouTube"));
            }
        }
        foreach (var service in services.Providers.Where(p => p.Id is ProviderId.Spotify or ProviderId.SoundCloud))
        {
            var name = service.Id.DisplayName();
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(AccountHeader(service));
            menu.Items.Add(service.AuthStatus.IsSignedIn
                ? Item(Strings.F("Sign Out of {0}…", name), "\uF3B1", () => _ = SignOutOfAsync(service), $"MenuSignOut{service.Id}")
                : Item(Strings.F("Sign In to {0}…", name), "\uE77B", () => SignInTo(service), $"MenuSignIn{service.Id}"));
        }
    }

    private static MenuFlyoutItem AccountHeader(IMusicProvider service)
    {
        var name = service.Id.DisplayName();
        var header = new MenuFlyoutItem
        {
            Text = service.AuthStatus.Account is { } account ? $"{name}: {account.Name}" : Strings.F("{0}: not signed in", name),
            IsEnabled = false,
            Icon = new FontIcon { Glyph = "\uE8D6" },
        };
        AutomationProperties.SetAutomationId(header, $"MenuAccount{service.Id}");
        return header;
    }

    /// <summary>SoundCloud signs in in a window of its own; Spotify needs the listener's Client ID, which Settings ›
    /// Services asks for.</summary>
    private void SignInTo(IMusicProvider service)
    {
        if (service is SoundCloudProvider soundCloud) SoundCloudSignInWindow.Show(soundCloud, ActualTheme);
        else Navigate("settings", "services");
    }

    private async Task SignOutOfAsync(IMusicProvider service)
    {
        var spotify = service.Id == ProviderId.Spotify;
        var dialog = new ContentDialog
        {
            Title = spotify ? Strings.T("Sign out of Spotify?") : Strings.T("Sign out of SoundCloud?"),
            Content = spotify
                ? Strings.T("Your likes and playlists stay on Spotify. Spotify songs in your Songless playlists play from YouTube Music until you sign in again.")
                : Strings.T("Your likes and playlists stay on SoundCloud. Songless keeps playing SoundCloud songs without an account."),
            PrimaryButtonText = Strings.T("Sign Out"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        try
        {
            await service.TrySignOutAsync();
            ShowNotice(Strings.F("Signed out of {0}", service.Id.DisplayName()), InfoBarSeverity.Informational);
        }
        catch (Exception e)
        {
            ShowNotice(Strings.F("Couldn't remove the saved sign-in. {0}", e.Message), InfoBarSeverity.Error);
        }
    }

    // MARK: A setup left for Settings

    private InfoBar? _setupBar;

    /// <summary>The setup was left for Spotify's steps in Settings: this bar goes on with it. Closing the bar ends the
    /// setup.</summary>
    public void OfferToContinueSetup()
    {
        if (_setupBar is null)
        {
            var go = new Button { Content = Strings.T("Continue Setup") };
            AutomationProperties.SetAutomationId(go, "ContinueSetup");
            go.Click += (_, _) =>
            {
                _setupBar!.IsOpen = false;
                ShowOnboarding(Onboarding.NextUnfinishedStep);
            };
            _setupBar = new InfoBar
            {
                Title = Strings.T("The setup isn't finished"),
                Message = Strings.T("When you're done with Spotify, go on from here."),
                Severity = InfoBarSeverity.Informational,
                ActionButton = go,
            };
            AutomationProperties.SetAutomationId(_setupBar, "SetupBar");
            _setupBar.CloseButtonClick += (_, _) => Onboarding.Skip();
            _setupBar.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (_, _) => UpdateInfoBars());
            InfoBars.Children.Insert(0, _setupBar);
        }
        _setupBar.IsOpen = true;
    }
}
