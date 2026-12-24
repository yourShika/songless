using System.ComponentModel;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Providers.SoundCloud;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Settings › Services below YouTube Music: SoundCloud and Spotify, each with its sign-in.</summary>
public sealed partial class SettingsPage
{
    partial void BuildOtherServices()
    {
        var soundcloud = new StackPanel { Spacing = 4 };
        Body.Children.Add(Header("SoundCloud"));
        Body.Children.Add(soundcloud);
        Watch(ProviderId.SoundCloud, () => BuildSoundCloud(soundcloud));
        if (App.Services.Has(ProviderId.SoundCloud)) Body.Children.Add(CantPlayRow(ProviderId.SoundCloud));
        BuildSpotifyServices();
    }

    /// <summary>Spotify's cards (Settings.Spotify.cs).</summary>
    partial void BuildSpotifyServices();

    /// <summary>Calls <paramref name="build"/> now and again whenever the service's sign-in changes, while the page shows.</summary>
    private void Watch(ProviderId id, Action build)
    {
        build();
        if (!App.Services.Has(id)) return;
        var service = App.Services.ProviderFor(id);
        void Changed(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(IMusicProvider.AuthStatus)) DispatcherQueue.TryEnqueue(() => build());
        }
        service.PropertyChanged += Changed;
        Unloaded += (_, _) => service.PropertyChanged -= Changed;
    }

    private void BuildSoundCloud(StackPanel section)
    {
        section.Children.Clear();
        var services = App.Services;
        var mark = BrandMarks.For(ProviderId.SoundCloud, 20);
        if (!services.Has(ProviderId.SoundCloud))
        {
            section.Children.Add(Card(mark, T("Not available"), T("SoundCloud isn't part of this build."), null));
            return;
        }
        var provider = services.ProviderFor(ProviderId.SoundCloud);
        var status = provider.AuthStatus;
        if (status.IsSignedIn && status.Account is { } account)
        {
            var picture = new PersonPicture { Width = 40, Height = 40, DisplayName = account.Name };
            if (account.Avatar is { } avatar) picture.ProfilePicture = new BitmapImage(avatar) { DecodePixelWidth = 80 };
            var signOut = Plain(T("Sign Out…"), "SettingsSignOutSoundCloud", async () =>
            {
                var dialog = new ContentDialog
                {
                    Title = T("Sign out of SoundCloud?"),
                    Content = T("Your likes and playlists stay on SoundCloud. Songless keeps playing SoundCloud songs without an account."),
                    PrimaryButtonText = T("Sign Out"),
                    CloseButtonText = T("Cancel"),
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = XamlRoot,
                };
                if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
                try
                {
                    await provider.TrySignOutAsync();
                }
                catch (Exception e)
                {
                    ShellPage.Current.ShowNotice(Strings.Error(e), InfoBarSeverity.Error);
                }
            });
            section.Children.Add(Card(picture, account.Name, account.Detail ?? T("Signed in"), signOut, "SoundCloudAccountCard"));
            return;
        }
        FrameworkElement? action = null;
        if (provider is SoundCloudProvider real)
        {
            action = Accent(status.State == AuthState.SigningIn ? T("Signing In…") : T("Sign In"), "SettingsSignInSoundCloud", () =>
            {
                SoundCloudSignInWindow.Show(real, ActualTheme);
                return Task.CompletedTask;
            });
        }
        var caption = status.State == AuthState.Failed && status.Message is { } why
            ? why
            : T("Search and play without an account. Sign in for your likes, playlists and the artists you follow.");
        section.Children.Add(Card(mark, T("Not signed in"), caption, action, "SoundCloudAccountCard"));
    }
}
