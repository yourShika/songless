using System.Net;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Providers.Spotify;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Settings › Services › Spotify: sign in with your own Spotify app (Client ID, PKCE, loopback redirect), the
/// account, and how Spotify songs play (Spotify Connect, or always from YouTube Music).</summary>
public sealed partial class SettingsPage
{
    partial void BuildSpotifyServices()
    {
        var spotify = new StackPanel { Spacing = 4 };
        Body.Children.Add(Header("Spotify"));
        Body.Children.Add(spotify);
        Watch(ProviderId.Spotify, () => BuildSpotify(spotify));
    }

    private void BuildSpotify(StackPanel section)
    {
        section.Children.Clear();
        var services = App.Services;
        var mark = BrandMarks.For(ProviderId.Spotify, 20);
        if (!services.Has(ProviderId.Spotify))
        {
            section.Children.Add(Card(mark, T("Not available"), T("Spotify isn't part of this build."), null));
            return;
        }
        var provider = services.ProviderFor(ProviderId.Spotify);
        var status = provider.AuthStatus;
        var values = services.Settings.Values;
        if (status.IsSignedIn && status.Account is { } account)
        {
            var picture = new PersonPicture { Width = 40, Height = 40, DisplayName = account.Name };
            if (account.Avatar is { } avatar) picture.ProfilePicture = new BitmapImage(avatar) { DecodePixelWidth = 80 };
            var signOut = Plain(T("Sign Out…"), "SettingsSignOutSpotify", async () =>
            {
                var dialog = new ContentDialog
                {
                    Title = T("Sign out of Spotify?"),
                    Content = T("Your likes and playlists stay on Spotify. Spotify songs in your Songless playlists play from YouTube Music until you sign in again."),
                    PrimaryButtonText = T("Sign Out"),
                    CloseButtonText = T("Cancel"),
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = XamlRoot,
                };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
                try
                {
                    await provider.TrySignOutAsync();
                }
                catch (Exception e)
                {
                    ShellPage.Current.ShowNotice(e.Message, InfoBarSeverity.Error);
                }
            });
            section.Children.Add(Card(picture, account.Name, account.Detail is { } plan ? F("Spotify {0}", plan) : T("Signed in"), signOut, "SpotifyAccountCard"));
        }
        else section.Children.Add(SignInCard(provider, status, mark));

        // How Spotify songs play. Connect needs Premium and the Spotify app open on a device.
        var route = Combo(
            [("connect", T("Spotify Connect")), ("youtube", T("YouTube Music"))],
            values.SpotifyPlayback,
            tag =>
            {
                values.SpotifyPlayback = tag;
                services.Settings.Save();
            },
            "SpotifyPlaybackRoute");
        section.Children.Add(Card("", T("Play Spotify Songs With"),
            T("Spotify Connect plays them in the Spotify app on this PC (Premium, Spotify open). YouTube Music plays each song's match there instead, without Spotify."),
            route));
    }

    /// <summary>Spotify has no sign-in for apps like this one: each listener makes a free Spotify app and pastes its Client
    /// ID here, with the redirect address shown below added to that app.</summary>
    private FrameworkElement SignInCard(IMusicProvider provider, AuthStatus status, FrameworkElement mark)
    {
        var values = App.Services.Settings.Values;
        var redirect = SpotifyAuth.RedirectUri;
        var clientId = new TextBox
        {
            PlaceholderText = T("Client ID"),
            Text = values.SpotifyClientId ?? "",
            MinWidth = 300,
            HorizontalAlignment = HorizontalAlignment.Left,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"),
        };
        AutomationProperties.SetAutomationId(clientId, "SpotifyClientId");
        AutomationProperties.SetName(clientId, T("Client ID"));
        clientId.TextChanged += (_, _) =>
        {
            var text = clientId.Text.Trim();
            values.SpotifyClientId = text.Length == 0 ? null : text;
            App.Services.Settings.Save();
        };

        var steps = new StackPanel { Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
        steps.Children.Add(Caption(T("1. At developer.spotify.com/dashboard, create an app (any name) with the Web API.")));
        steps.Children.Add(Caption(T("2. Add this Redirect URI to it, exactly:")));
        var copy = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, Padding = new Thickness(8, 4, 8, 4) };
        AutomationProperties.SetName(copy, T("Copy"));
        ToolTipService.SetToolTip(copy, T("Copy"));
        copy.Click += (_, _) =>
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(redirect);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            ShellPage.Current.ShowNotice(T("Copied"), InfoBarSeverity.Success);
        };
        var uri = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        uri.Children.Add(new TextBlock
        {
            Text = redirect,
            IsTextSelectionEnabled = true,
            VerticalAlignment = VerticalAlignment.Center,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"),
        });
        uri.Children.Add(copy);
        AutomationProperties.SetAutomationId(uri, "SpotifyRedirectUri");
        steps.Children.Add(uri);
        steps.Children.Add(Caption(T("3. Under User Management, add the email of your Spotify account. Then paste the app's Client ID here and sign in.")));
        steps.Children.Add(clientId);

        FrameworkElement? action = null;
        if (provider is SpotifyProvider real)
        {
            action = status.State == AuthState.SigningIn
                ? Plain(T("Cancel"), "SettingsSignInSpotify", () =>
                {
                    real.CancelSignIn();
                    return Task.CompletedTask;
                })
                : Accent(T("Sign In"), "SettingsSignInSpotify", async () =>
                {
                    var id = (values.SpotifyClientId ?? "").Trim();
                    if (id.Length == 0)
                    {
                        ShellPage.Current.ShowNotice(T("Paste your Spotify app's Client ID first."), InfoBarSeverity.Warning);
                        return;
                    }
                    try
                    {
                        await real.SignInAsync(id, async url => await Windows.System.Launcher.LaunchUriAsync(url), DonePage());
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (Exception e)
                    {
                        ShellPage.Current.ShowNotice(e.Message, InfoBarSeverity.Error);
                    }
                });
        }
        var caption = new StackPanel { Spacing = 2 };
        caption.Children.Add(Caption(status.State switch
        {
            AuthState.Failed when status.Message is { } why => why,
            AuthState.SigningIn => T("Allow Songless in your browser. This page updates when you're back."),
            _ => T("Spotify only lets apps like Songless in through an app of your own. It takes two minutes, once."),
        }));
        caption.Children.Add(steps);
        return Card(mark, T("Not signed in"), caption, action, "SpotifyAccountCard");
    }

    /// <summary>What the browser shows once Spotify sent the sign-in back.</summary>
    private static string DonePage()
    {
        var title = WebUtility.HtmlEncode(T("Signed in to Spotify"));
        var body = WebUtility.HtmlEncode(F("You can close this tab and go back to {0}.", ProductInfo.Name));
        return $"<!doctype html><html><head><meta charset=\"utf-8\"><title>{title}</title><style>body{{font-family:'Segoe UI',sans-serif;background:#121212;color:#fff;display:grid;place-items:center;height:100vh;margin:0}}main{{text-align:center}}h1{{font-weight:600;font-size:24px}}p{{color:#b3b3b3}}</style></head><body><main><h1>{title}</h1><p>{body}</p></main></body></html>";
    }
}
