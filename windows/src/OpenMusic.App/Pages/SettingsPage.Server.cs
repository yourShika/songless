using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Shapes;
using OpenMusic.App.Services;
using Songless.Hub.Client;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Settings › Devices &amp; Hub › Songless Server: signing in to the listener's own server, and how it stands.</summary>
public sealed partial class SettingsPage
{
    private static string ServerName => T("Songless Server");

    private void BuildServerPage()
    {
        var hub = S.Hub;
        if (!hub.IsAllowed)
        {
            Body.Children.Add(Card("\uE753", ServerName, hub.StatusText, null));
            return;
        }
        var panel = new StackPanel { Spacing = 4 };
        Body.Children.Add(panel);
        bool? signedIn = null;
        Action update = () => { };
        void Refresh()
        {
            // The form stays as it is while somebody types.
            if (signedIn != hub.IsSignedIn)
            {
                // What had the focus goes away: it stays on this page.
                var had = IsInside(Focused(), panel);
                signedIn = hub.IsSignedIn;
                panel.Children.Clear();
                update = hub.IsSignedIn ? AddServer(panel) : AddSignIn(panel);
                if (had) DispatcherQueue.TryEnqueue(() => (FocusManager.FindFirstFocusableElement(panel) as UIElement)?.Focus(FocusState.Programmatic));
            }
            update();
        }
        Refresh();
        hub.Changed += Refresh;
        Unloaded += (_, _) => hub.Changed -= Refresh;
    }

    private DependencyObject? Focused() => XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as DependencyObject : null;

    /// <summary>The form. The password goes out only to a place that is a hub's; one with its own certificate shows it first, and
    /// the next click sends it. Returns what brings it up to date.</summary>
    private Action AddSignIn(StackPanel panel)
    {
        var hub = S.Hub;
        var address = new TextBox { Header = T("Address"), PlaceholderText = "songless.example.org", MaxLength = 256, IsSpellCheckEnabled = false };
        var name = new TextBox { Header = T("Username"), MaxLength = 128, IsSpellCheckEnabled = false };
        var password = new PasswordBox { Header = T("Password"), MaxLength = 128 };
        AutomationProperties.SetAutomationId(address, "ServerAddress");
        AutomationProperties.SetAutomationId(name, "ServerUsername");
        AutomationProperties.SetAutomationId(password, "ServerPassword");

        var pin = new TextBlock { FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"), FontSize = 18, IsTextSelectionEnabled = true };
        AutomationProperties.SetAutomationId(pin, "ServerFingerprint");
        var fingerprint = new StackPanel { Spacing = 4, Visibility = Visibility.Collapsed };
        fingerprint.Children.Add(new TextBlock { Text = T("Fingerprint"), Style = Ui.Style("BodyStrongTextBlockStyle") });
        fingerprint.Children.Add(pin);
        fingerprint.Children.Add(Caption(T("Check that the hub shows the same fingerprint. If it doesn't, don't pair: something else answered at this address.")));

        var replaces = Caption("");
        var error = new TextBlock { Style = Ui.Style("OpenMusicErrorTextStyle"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, IsTextSelectionEnabled = true };
        AutomationProperties.SetAutomationId(error, "ServerError");
        AutomationProperties.SetLiveSetting(error, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        // It keeps the focus while the server is asked: Windows would give it to the player otherwise.
        var signIn = new Button { Style = Ui.Style("AccentButtonStyle"), MinWidth = 120, AllowFocusWhenDisabled = true };
        AutomationProperties.SetAutomationId(signIn, "ServerSignIn");

        var form = new StackPanel { Spacing = 12, MaxWidth = 480, HorizontalAlignment = HorizontalAlignment.Left };

        // A place whose certificate the listener has on the screen now.
        HubSignIn.Place? shown = null;
        var looking = false;
        var left = new CancellationTokenSource();
        Unloaded += (_, _) => left.Cancel();

        void Update()
        {
            var busy = looking || hub.IsSigningIn;
            // Also of a sign-in begun on this page before it was left.
            if (!busy && hub.TakeSignInProblem() is { } problem)
            {
                error.Visibility = Visibility.Visible;
                error.Text = problem;
            }
            address.IsEnabled = name.IsEnabled = password.IsEnabled = !busy;
            signIn.IsEnabled = !busy && address.Text.Trim().Length > 0 && name.Text.Trim().Length > 0 && password.Password.Length > 0;
            signIn.Content = busy ? T("Signing In…") : shown is null ? T("Sign In") : T("Fingerprint Matches, Sign In");
            AutomationProperties.SetHelpText(signIn, shown is null ? "" : pin.Text);
            fingerprint.Visibility = shown is null ? Visibility.Collapsed : Visibility.Visible;
            replaces.Visibility = hub.IsPaired ? Visibility.Visible : Visibility.Collapsed;
            replaces.Text = hub.IsPaired ? F("This replaces the pairing with {0}.", hub.HubName.Length > 0 ? hub.HubName : T("Songless Hub")) : "";
        }

        async Task SignInAsync()
        {
            looking = true;
            error.Visibility = Visibility.Collapsed;
            // Before the fields go dim, or the focus leaves the form.
            if (IsInside(Focused(), form)) signIn.Focus(FocusState.Programmatic);
            Update();
            try
            {
                var place = shown;
                if (place is null)
                {
                    if (S.Settings.Values.HubHost && !await EndsHubHereAsync()) return;
                    var typed = address.Text;
                    place = await Task.Run(() => HubSignIn.FindAsync(typed, left.Token));
                    if (place.Pin is { } found)
                    {
                        pin.Text = FormatFingerprint(found);
                        shown = place;
                        // The button says something else now: a screen reader hears why.
                        FrameworkElementAutomationPeer.CreatePeerForElement(signIn)?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted,
                            AutomationNotificationProcessing.MostRecent, $"{T("Fingerprint")}: {pin.Text}", "ServerFingerprint");
                        return;
                    }
                }
                left.Token.ThrowIfCancellationRequested();
                var secret = password.Password;
                password.Password = "";
                await hub.SignInAsync(place, name.Text, secret);
            }
            catch (OperationCanceledException) when (left.IsCancellationRequested)
            {
            }
            catch (Exception e)
            {
                hub.NoteSignIn(e);
            }
            finally
            {
                looking = false;
                // The page that is open now tells how it ended.
                if (!left.IsCancellationRequested)
                {
                    Update();
                    // Not away from somewhere the listener went meanwhile.
                    if (error.Visibility == Visibility.Visible && ReferenceEquals(Focused(), signIn))
                        (password.Password.Length == 0 ? (Control)password : address).Focus(FocusState.Programmatic);
                }
            }
        }

        address.TextChanged += (_, _) =>
        {
            shown = null;
            Update();
        };
        name.TextChanged += (_, _) => Update();
        password.PasswordChanged += (_, _) => Update();
        signIn.Click += async (_, _) => await SignInAsync();
        // The Enter that began it, still held down, doesn't confirm the fingerprint that came meanwhile.
        signIn.PreviewKeyDown += (_, e) => e.Handled |= e.Key == Windows.System.VirtualKey.Enter && e.KeyStatus.WasKeyDown;
        void Enter(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != Windows.System.VirtualKey.Enter || !signIn.IsEnabled) return;
            e.Handled = true;
            // The password goes to a place with its own certificate only by the button.
            if (shown is not null) signIn.Focus(FocusState.Programmatic);
            else _ = SignInAsync();
        }
        foreach (var field in new Control[] { address, name, password }) field.KeyDown += Enter;

        panel.Children.Add(new TextBlock
        {
            Text = T("Keeps your playlists the same on all devices, even with your PC off."),
            Style = Ui.Style("OpenMusicSecondaryTextStyle"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        });
        foreach (var part in new FrameworkElement[] { address, name, password, fingerprint, replaces, signIn, error }) form.Children.Add(part);
        foreach (var field in new FrameworkElement[] { address, name, password })
        {
            field.Width = 320;
            field.HorizontalAlignment = HorizontalAlignment.Left;
        }
        panel.Children.Add(new Border { Style = Ui.Style("OpenMusicCardStyle"), Padding = new Thickness(16), Child = form });
        var foot = Caption(T("Playlists, folders, listening, transitions and song settings are synced. Song files and your other sign-ins stay on this device."));
        foot.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(foot);
        return Update;
    }

    /// <summary>This PC runs the hub: signing in ends that, so it asks before anything goes out.</summary>
    private static async Task<bool> EndsHubHereAsync() => await Dialogs.ShowAsync(new ContentDialog
    {
        Title = ServerName,
        Content = new TextBlock { Text = T("This PC stops running the hub. Sign in on your other devices too. Nothing on them is lost."), TextWrapping = TextWrapping.Wrap },
        PrimaryButtonText = T("Sign In"),
        CloseButtonText = T("Cancel"),
        DefaultButton = ContentDialogButton.Primary,
    }) == ContentDialogResult.Primary;

    /// <summary>Signed in: how it stands. Returns what brings it up to date.</summary>
    private static Action AddServer(StackPanel panel)
    {
        var hub = S.Hub;
        var dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
        var status = Value("ServerStatus");
        var state = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        state.Children.Add(dot);
        state.Children.Add(status);
        var address = Value("ServerHost");
        var name = Value("ServerAccount");
        var synced = Value("ServerLastSynced");
        var devices = Caption("");
        AutomationProperties.SetAutomationId(devices, "ServerDevices");
        panel.Children.Add(Card("\uE753", T("Status"), "", state));
        panel.Children.Add(Card("\uE774", T("Address"), "", address));
        panel.Children.Add(Card("\uE77B", T("Username"), "", name));
        panel.Children.Add(Card("\uE895", T("Last Synced"), "", synced));
        var list = Card("\uE772", T("Devices"), devices, null);
        panel.Children.Add(list);
        var signOut = Plain(T("Sign Out"), "ServerSignOut", async () =>
        {
            var dialog = new ContentDialog
            {
                Title = F("Sign out of {0}?", ServerName),
                Content = new TextBlock { Text = T("Everything on this device stays here. It syncs again once you sign in."), TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = T("Sign Out"),
                CloseButtonText = T("Cancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            if (await Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary) await hub.SignOutAsync();
        });
        signOut.Margin = new Thickness(0, 12, 0, 0);
        // It is off while the server is asked; the focus then goes to the form that takes its place.
        signOut.AllowFocusWhenDisabled = true;
        panel.Children.Add(signOut);

        void Update()
        {
            var (text, color) = hub.ServerStatus;
            status.Text = text;
            dot.Fill = Appearance.ThemeBrush(color);
            address.Text = hub.ServerHost;
            name.Text = hub.Account ?? "";
            synced.Text = hub.LastSynced is { } at ? at.LocalDateTime.ToString("g") : T("Not yet");
            devices.Text = string.Join("\n", hub.Devices.OrderByDescending(d => d.Id == hub.DeviceId).ThenBy(d => d.Name).Select(d => d.Id == hub.DeviceId ? T("This PC") : d.Name));
            list.Visibility = devices.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        return Update;

        static TextBlock Value(string id)
        {
            var text = new TextBlock { Style = Ui.Style("OpenMusicSecondaryTextStyle"), IsTextSelectionEnabled = true };
            AutomationProperties.SetAutomationId(text, id);
            return text;
        }
    }
}
