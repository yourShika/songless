using Android.App;
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Webkit;
using Android.Widget;
using OpenMusic.Core;
using OpenMusic.Providers.YouTube.Auth;
using Songless.Mobile.App;
using Songless.Mobile.Design;

namespace Songless.Droid;

/// <summary>Google's or SoundCloud's own sign-in page. You sign in there; Songless reads only the session the page
/// leaves, never what is typed, and keeps it sealed with the phone's key store.</summary>
[Activity(Exported = false, Theme = "@style/Songless", WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = Android.Content.PM.ConfigChanges.Orientation | Android.Content.PM.ConfigChanges.ScreenSize | Android.Content.PM.ConfigChanges.UiMode
        | Android.Content.PM.ConfigChanges.Keyboard | Android.Content.PM.ConfigChanges.KeyboardHidden)]
public sealed class SignInActivity : Activity
{
    public const string Service = "service";
    private static readonly Uri SoundCloudPage = new("https://soundcloud.com/signin");

    private readonly CancellationTokenSource _closing = new();
    private WebView _web = null!;
    private ProgressBar _progress = null!;
    private TextView _note = null!;
    private Handler? _poll;
    private bool _youTube, _working, _done;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        if (AppModel.Current is not { IsDemo: false } model) { Finish(); return; }
        // Android 13 on (and always from Android 16, targetSdk 36): Back comes here, not to OnBackPressed.
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
            OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(Android.Window.IOnBackInvokedDispatcher.PriorityDefault, new Back(this));
        _youTube = Intent?.GetStringExtra(Service) == ProviderId.YouTubeMusic.RawValue();
        var density = Resources!.DisplayMetrics!.Density;
        int Px(double dp) => (int)(dp * density);
        var dark = Look.IsDark;
        var (page, ink) = dark ? (Color.ParseColor("#1C1C1E"), Color.White) : (Color.ParseColor("#F2F2F7"), Color.Black);

        var column = new LinearLayout(this) { Orientation = Orientation.Vertical };
        column.SetBackgroundColor(page);
        column.SetOnApplyWindowInsetsListener(new Insets());
        var bar = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        bar.SetPadding(Px(20), Px(12), Px(8), Px(4));
        bar.SetGravity(GravityFlags.CenterVertical);
        var title = new TextView(this) { Text = L.T(_youTube ? "Sign In with Google" : "Sign In to SoundCloud"), TextSize = 17 };
        title.SetTextColor(ink);
        title.SetTypeface(null, TypefaceStyle.Bold);
        bar.AddView(title, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        var close = new Button(this, null, Android.Resource.Attribute.BorderlessButtonStyle) { Text = L.T("Cancel") };
        close.SetAllCaps(false);
        close.SetTextColor(ink);
        close.Click += (_, _) => Finish();
        bar.AddView(close);
        column.AddView(bar);
        _note = new TextView(this) { Text = L.F("Songless keeps only the session, protected by your phone, never your password. You're on %@.", _youTube ? "accounts.google.com" : "soundcloud.com"), TextSize = 13 };
        _note.SetTextColor(ink);
        _note.Alpha = 0.65f;
        _note.SetPadding(Px(20), 0, Px(20), Px(10));
        column.AddView(_note);
        _progress = new ProgressBar(this, null, Android.Resource.Attribute.ProgressBarStyleHorizontal) { Indeterminate = true };
        column.AddView(_progress, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Px(4)));
        _web = new WebView(this);
        _web.Settings.JavaScriptEnabled = true;
        _web.Settings.DomStorageEnabled = true;
        _web.Settings.SaveFormData = false;
        _web.Settings.AllowFileAccess = false;
        _web.SetWebViewClient(new Client(this));
        column.AddView(_web, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));
        SetContentView(column);
        if (AndroidX.Core.View.WindowCompat.GetInsetsController(Window!, Window!.DecorView) is { } bars) bars.AppearanceLightStatusBars = bars.AppearanceLightNavigationBars = !dark;
        CookieManager.Instance!.SetAcceptCookie(true);
        _web.LoadUrl((_youTube ? WebSignIn.StartUrl : SoundCloudPage).AbsoluteUri);
        if (_youTube) return;
        // soundcloud.com finishes with script, not always with a page: look for the session now and then too.
        _poll = new Handler(Looper.MainLooper!);
        void Look_()
        {
            if (_done) return;
            CheckSoundCloud(model);
            _poll!.PostDelayed(Look_, 1500);
        }
        _poll.PostDelayed(Look_, 1500);
    }

    private static List<(string Name, string Value)> Cookies(string url) =>
        [.. (CookieManager.Instance!.GetCookie(url) ?? "").Split("; ", StringSplitOptions.RemoveEmptyEntries).Select(c => c.Split('=', 2)).Where(c => c.Length == 2).Select(c => (c[0], c[1]))];

    private void Landed(string? url)
    {
        _progress.Visibility = ViewStates.Invisible;
        if (Uri.TryCreate(url, UriKind.Absolute, out var at)) _note.Text = L.F("Songless keeps only the session, protected by your phone, never your password. You're on %@.", at.Host);
        if (AppModel.Current is not { } model) return;
        if (_youTube) CheckYouTube(model, at);
        else CheckSoundCloud(model);
    }

    private async void CheckYouTube(AppModel model, Uri? at)
    {
        if (_working || _done || !WebSignIn.IsLanding(at) || model.YouTube is not { } youtube) return;
        var cookies = Cookies(WebSignIn.CookieUrl.AbsoluteUri).Select(c => new WebCookie(c.Name, c.Value, "." + WebSignIn.CookieDomainSuffix)).ToList();
        // On YouTube Music without having signed in: the page stays.
        if (WebSignIn.CredentialsFromCookies(cookies) is null) return;
        Busy(true);
        try
        {
            var choices = await youtube.SignInWithWebCookiesAsync(cookies);
            if (_done || IsFinishing) { youtube.DiscardPreparedSignIn(); return; }
            if (choices is null) { Finished(model, youtube); return; }
            new AlertDialog.Builder(this).SetTitle(L.T("Choose an Account"))!
                .SetItems([.. choices.Accounts.Select(a => a.Info.Detail is { } detail ? $"{a.Info.Name} ({detail})" : a.Info.Name)], async (_, e) =>
                {
                    try
                    {
                        await youtube.CommitSignInAsync(choices.Accounts[e.Which]);
                        Finished(model, youtube);
                    }
                    catch (Exception error) { Failed(error); }
                })!
                .SetOnCancelListener(new Cancelled(() => { youtube.DiscardPreparedSignIn(); Finish(); }))!
                .Show();
        }
        catch (System.OperationCanceledException) { Busy(false); }
        catch (Exception e) { Failed(e); }
    }

    private async void CheckSoundCloud(AppModel model)
    {
        if (_working || _done || model.SoundCloud is not { } soundcloud) return;
        if (Cookies("https://soundcloud.com").FirstOrDefault(c => c.Name == "oauth_token").Value is not { Length: > 0 } token) return;
        Busy(true);
        try
        {
            await soundcloud.SignInAsync(token, _closing.Token);
            Finished(model, soundcloud);
        }
        catch (System.OperationCanceledException) { }
        catch (Exception e)
        {
            CookieManager.Instance!.RemoveAllCookies(null);
            Failed(e);
            _web.LoadUrl(SoundCloudPage.AbsoluteUri);
        }
    }

    private void Busy(bool on)
    {
        _working = on;
        _progress.Visibility = on ? ViewStates.Visible : ViewStates.Invisible;
    }

    private void Finished(AppModel model, IMusicProvider provider)
    {
        _done = true;
        if (provider.AuthStatus.Account is { } account) model.Show(L.F("Signed in as %@", account.Name), "checkmark");
        Finish();
    }

    private void Failed(Exception e)
    {
        Log.Info($"sign-in: {e.GetType().Name}");
        Busy(false);
        // In the app's language, as elsewhere ("You're offline…" instead of "Network error: …").
        if (!IsFinishing) new AlertDialog.Builder(this).SetTitle(L.T("Couldn't sign in"))!.SetMessage(AppModel.Describe(e))!.SetPositiveButton(L.T("OK"), (_, _) => { })!.Show();
    }

    protected override void OnDestroy()
    {
        if (!_done && _youTube && AppModel.Current?.YouTube is { } youtube)
        {
            youtube.DiscardPreparedSignIn();
            youtube.CancelSignIn();
        }
        _done = true;
        _closing.Cancel();
        _web?.Destroy();
        CookieManager.Instance?.Flush();
        base.OnDestroy();
    }

    /// <summary>Back: the page before, else the sign-in ends.</summary>
    private void GoBack()
    {
        if (_web.CanGoBack()) _web.GoBack();
        else Finish();
    }

#pragma warning disable CS0672, CA1422
    public override void OnBackPressed() => GoBack();
#pragma warning restore CS0672, CA1422

    private sealed class Back(SignInActivity owner) : Java.Lang.Object, Android.Window.IOnBackInvokedCallback
    {
        public void OnBackInvoked() => owner.GoBack();
    }

    private sealed class Client(SignInActivity owner) : WebViewClient
    {
        public override void OnPageStarted(WebView? view, string? url, Bitmap? favicon) => owner._progress.Visibility = ViewStates.Visible;
        public override void OnPageFinished(WebView? view, string? url) => owner.Landed(url);
        // Only web pages; a page can't open other apps from here.
        public override bool ShouldOverrideUrlLoading(WebView? view, IWebResourceRequest? request) => request?.Url?.Scheme is not "https";
    }

    private sealed class Cancelled(Action act) : Java.Lang.Object, IDialogInterfaceOnCancelListener
    {
        public void OnCancel(IDialogInterface? dialog) => act();
    }

    private sealed class Insets : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                var i = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.Ime() | WindowInsets.Type.DisplayCutout());
                v.SetPadding(i.Left, i.Top, i.Right, i.Bottom);
            }
#pragma warning disable CA1422
            else v.SetPadding(insets.SystemWindowInsetLeft, insets.SystemWindowInsetTop, insets.SystemWindowInsetRight, insets.SystemWindowInsetBottom);
#pragma warning restore CA1422
            return insets;
        }
    }
}
