using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Providers.SoundCloud;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Windows.Graphics;

namespace OpenMusic.App;

/// <summary>
/// Sign in to SoundCloud: soundcloud.com's own sign-in page in WebView2 (email, Google, Apple; Swift:
/// <c>SoundCloudSignInView</c>). Once the page has set its <c>oauth_token</c> cookie, that token is the sign-in: it goes to
/// <see cref="SoundCloudProvider.SignInAsync"/>, which checks it and saves it with DPAPI. Songless never sees the password,
/// and nothing of the cookie is logged.
/// <para>The web view has its own profile (%LOCALAPPDATA%\Songless\WebView2-soundcloud), apart from the YouTube sign-in,
/// so signing out of SoundCloud clears only this one.</para>
/// </summary>
public sealed class SoundCloudSignInWindow : Window
{
    private static readonly string ProfileFolder = Path.Combine(AppServices.DataDirectory, "WebView2-soundcloud");
    private static readonly string ClearMarker = Path.Combine(AppServices.DataDirectory, "WebView2-soundcloud.clear");
    private static readonly Uri SignInUrl = new("https://soundcloud.com/signin");
    private static SoundCloudSignInWindow? _open;

    private readonly SoundCloudProvider _provider;
    private readonly WebView2 _web = new();
    private readonly InfoBar _status = new() { IsClosable = false, Margin = new Thickness(12, 8, 12, 0), VerticalAlignment = VerticalAlignment.Bottom };
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Top };
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _poll;
    private readonly CancellationTokenSource _cts = new();
    private bool _working;
    private bool _closed;

    public static void Show(SoundCloudProvider provider, ElementTheme theme)
    {
        if (_open is { } existing)
        {
            existing.Activate();
            return;
        }
        var window = new SoundCloudSignInWindow(provider, theme);
        _open = window;
        App.MainWindow?.Own(window);
        window.Activate();
    }

    private SoundCloudSignInWindow(SoundCloudProvider provider, ElementTheme theme)
    {
        _provider = provider;
        Title = Strings.T("Sign in to SoundCloud");
        SystemBackdrop = new MicaBackdrop();
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Songless.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);
        var scale = Interop.Native.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        // Wide enough for soundcloud.com's sign-in box without scrolling sideways.
        AppWindow.Resize(new SizeInt32((int)(980 * scale), (int)(820 * scale)));

        var root = new Grid { RequestedTheme = theme };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var header = new StackPanel { Padding = new Thickness(24, 16, 24, 8), Spacing = 2 };
        header.Children.Add(new TextBlock { Text = Strings.Get("SignInSoundCloud", "Sign in to SoundCloud"), Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        header.Children.Add(new TextBlock
        {
            Text = Strings.Format("SoundCloudSignInNote", "Sign in on soundcloud.com. {0} keeps only the session, protected by Windows, never your password.", ProductInfo.Name),
            Style = Ui.Style("OpenMusicSecondaryCaptionStyle"),
            TextWrapping = TextWrapping.Wrap,
        });
        root.Children.Add(header);
        var body = new Grid();
        Grid.SetRow(body, 1);
        body.Children.Add(new Border { Margin = new Thickness(12, 4, 12, 0), Style = Ui.Style("OpenMusicFrameStyle"), Child = _web });
        body.Children.Add(_progress);
        _status.IsOpen = false;
        body.Children.Add(_status);
        root.Children.Add(body);
        var footer = new Grid { Padding = new Thickness(24, 12, 24, 16) };
        var cancel = new Button { Content = Strings.Get("Cancel", "Cancel"), MinWidth = 96, HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetAutomationId(cancel, "SoundCloudSignInCancel");
        cancel.Click += (_, _) => Close();
        footer.Children.Add(cancel);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        Content = root;

        // soundcloud.com finishes signing in with script, not always with a page load: look for the cookie now and then too.
        _poll = DispatcherQueue.CreateTimer();
        _poll.Interval = TimeSpan.FromSeconds(1.5);
        _poll.Tick += async (_, _) => await CheckAsync();
        Closed += (_, _) =>
        {
            _closed = true;
            _poll.Stop();
            _cts.Cancel();
            _open = null;
            _web.Close();
        };
        AutomationProperties.SetAutomationId(_web, "SoundCloudSignInWebView");
        _ = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        try
        {
            Directory.CreateDirectory(ProfileFolder);
            var env = await CoreWebView2Environment.CreateWithOptionsAsync(null, ProfileFolder, new CoreWebView2EnvironmentOptions());
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            // "Continue with Google / Apple" open a new window: load it here instead, in the same session.
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps) core.Navigate(u.AbsoluteUri);
            };
            if (File.Exists(ClearMarker))
            {
                await ClearAsync(core);
                File.Delete(ClearMarker);
            }
            core.NavigationStarting += (_, _) => _progress.Visibility = Visibility.Visible;
            core.NavigationCompleted += async (_, _) =>
            {
                _progress.Visibility = Visibility.Collapsed;
                await CheckAsync();
            };
            _web.Source = SignInUrl;
            _poll.Start();
        }
        catch (Exception e)
        {
            Log.Error("soundcloud sign-in web view", e);
            ShowStatus(Strings.Get("CouldntOpenSignIn", "Couldn't open the sign-in page."), e.Message, InfoBarSeverity.Error);
        }
    }

    /// <summary>The session token, once soundcloud.com has set it: handed to the provider once.</summary>
    private async Task CheckAsync()
    {
        if (_working || _closed || _web.CoreWebView2 is not { } core) return;
        IReadOnlyList<CoreWebView2Cookie> cookies;
        try
        {
            cookies = await core.CookieManager.GetCookiesAsync("https://soundcloud.com");
        }
        catch (Exception)
        {
            return;
        }
        var token = cookies.FirstOrDefault(c => c.Name == "oauth_token" && c.Domain.EndsWith("soundcloud.com", StringComparison.OrdinalIgnoreCase) && c.Value.Length > 0)?.Value;
        if (token is null || _working || _closed) return;
        _working = true;
        _poll.Stop();
        _progress.Visibility = Visibility.Visible;
        ShowStatus(Strings.Get("SigningYouIn", "Signing you in…"), null, InfoBarSeverity.Informational);
        try
        {
            var account = await _provider.SignInAsync(token, _cts.Token);
            Log.Info($"soundcloud: signed in as {account.Name}");
            if (!_closed) Close();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            if (_closed) return;
            _progress.Visibility = Visibility.Collapsed;
            ShowStatus(Strings.Get("SoundCloudRefused", "SoundCloud didn't accept this sign-in. Sign in again."), e.Message, InfoBarSeverity.Error);
            // A token that didn't work: start over with a clean page.
            await ClearAsync(core);
            _web.Source = SignInUrl;
            _working = false;
            _poll.Start();
        }
    }

    private static async Task ClearAsync(CoreWebView2 core)
    {
        core.CookieManager.DeleteAllCookies();
        await core.Profile.ClearBrowsingDataAsync();
    }

    private void ShowStatus(string title, string? message, InfoBarSeverity severity)
    {
        _status.Title = title;
        _status.Message = message ?? "";
        _status.Severity = severity;
        _status.IsOpen = true;
    }

    /// <summary>The provider's sign-out hook: signs the web view out of SoundCloud too, so the next sign-in can pick
    /// another account. With the window closed, the profile is cleared the next time it opens.</summary>
    public static Task ClearWebProfileAsync()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!App.Services.Dispatcher.TryEnqueue(async () =>
            {
                try
                {
                    if (_open?._web.CoreWebView2 is { } core) await ClearAsync(core);
                    else if (Directory.Exists(ProfileFolder)) await File.WriteAllTextAsync(ClearMarker, "");
                }
                catch (Exception e)
                {
                    Log.Error("soundcloud sign-in web view clear", e);
                }
                done.TrySetResult();
            }))
            done.TrySetResult();
        return done.Task;
    }
}
