using Android.Content;
using Android.OS;
using Android.Security.Keystore;
using Android.Views;
using AndroidX.Core.View;
using Avalonia.Threading;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using OpenMusic.Core;
using Songless.Droid.Playback;
using Songless.Mobile.App;
using Songless.Mobile.Design;

namespace Songless.Droid;

public sealed partial class AndroidPlatform : Platform
{
    private readonly Context _context;

    public AndroidPlatform(Context context)
    {
        _context = context;
        WatchNetwork();
        Haptics.Play = kind => MainActivity.Current?.Window?.DecorView.PerformHapticFeedback(kind switch
        {
            0 => FeedbackConstants.ClockTick,
            1 => FeedbackConstants.KeyboardTap,
            _ => OperatingSystem.IsAndroidVersionAtLeast(30) ? FeedbackConstants.Confirm : FeedbackConstants.VirtualKey,
        });
    }

    public override string DataDirectory => _context.FilesDir!.AbsolutePath;
    public override string CacheDirectory => _context.CacheDir!.AbsolutePath;
    public override string DeviceName => Build.Model ?? "Android";
    public override string Version => _context.PackageManager?.GetPackageInfo(_context.PackageName!, 0)?.VersionName ?? "";

    public override IPlaybackEngine MakeEngine(IStreamResolver streams) => new ExoEngine(_context, Sources(streams));
    public override Songless.Mobile.Audio.SongDecoder MakeDecoder(IStreamResolver streams) => new(SonglessApp.Demo ? new DemoMeasures(new DemoAudio(DemoFolder, measures: true), streams) : Sources(streams), SongAudio.OpenAsync);
    private IStreamResolver Sources(IStreamResolver streams) =>
        SonglessApp.Demo && streams is Streams all ? all.ForAll(_demo ??= new DemoAudio(DemoFolder)) : streams;
    private string DemoFolder => Path.Combine(CacheDirectory, "demo-audio");
    private DemoAudio? _demo;

    // MARK: Sign-ins, sealed with a key that never leaves the phone's key store

    private const string KeyName = "songless-sign-ins";

    private static IKey Key()
    {
        var store = KeyStore.GetInstance("AndroidKeyStore")!;
        store.Load(null);
        if (store.GetKey(KeyName, null) is { } key) return key;
        var maker = KeyGenerator.GetInstance("AES", "AndroidKeyStore")!;
        maker.Init(new KeyGenParameterSpec.Builder(KeyName, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
            .SetBlockModes("GCM")!.SetEncryptionPaddings("NoPadding")!.SetKeySize(256)!.Build());
        return maker.GenerateKey()!;
    }

    public override Func<byte[], byte[]> Seal => plain =>
    {
        var cipher = Cipher.GetInstance("AES/GCM/NoPadding")!;
        cipher.Init(Javax.Crypto.CipherMode.EncryptMode, Key());
        return [.. cipher.GetIV()!, .. cipher.DoFinal(plain)!];
    };

    public override Func<byte[], byte[]> Unseal => sealedBytes =>
    {
        var cipher = Cipher.GetInstance("AES/GCM/NoPadding")!;
        cipher.Init(Javax.Crypto.CipherMode.DecryptMode, Key(), new GCMParameterSpec(128, sealedBytes, 0, 12));
        return cipher.DoFinal(sealedBytes, 12, sealedBytes.Length - 12)!;
    };

    public override void ShowSignIn(ProviderId id, AppModel model)
    {
        if (id == ProviderId.Spotify) { SignInToSpotify(model); return; }
        Start(new Intent(_context, typeof(SignInActivity)).PutExtra(SignInActivity.Service, id.RawValue()));
    }

    /// <summary>In the phone's browser, with the listener's own Client ID; the browser hands the answer back to a port
    /// of this phone.</summary>
    private async void SignInToSpotify(AppModel model)
    {
        if (model.Spotify is not { } spotify) return;
        if (model.Settings.SpotifyClientId is not { Length: > 0 } client)
        {
            model.Show(L.T("Paste your Client ID first."), "info.circle");
            return;
        }
        try
        {
            var account = await spotify.SignInAsync(client, url => { OpenLink(url); return Task.CompletedTask; }, SpotifyDone);
            model.Show(L.F("Signed in as %@", account.Name), "checkmark");
        }
        catch (System.OperationCanceledException) { }
        catch (Exception e) { model.Report(e); }
    }

    private static string SpotifyDone => $"""
        <!doctype html><meta name="viewport" content="width=device-width"><meta charset="utf-8"><title>Songless</title>
        <body style="background:#000;color:#fff;font:17px sans-serif;display:grid;place-items:center;height:90vh;text-align:center">
        <p>{System.Net.WebUtility.HtmlEncode(L.T("You're signed in. Go back to Songless."))}</p>
        """;

    public override Task ClearWebSignInAsync(ProviderId id)
    {
        if (id == ProviderId.Spotify || SonglessApp.Demo) return Task.CompletedTask;
        Dispatcher.UIThread.Post(() =>
        {
            // One jar for both services' pages. Who stays signed in is kept sealed on its own, so nobody else is signed out.
            Android.Webkit.CookieManager.Instance?.RemoveAllCookies(null);
            Android.Webkit.WebStorage.Instance?.DeleteAllData();
        });
        return Task.CompletedTask;
    }

    // MARK: The phone

    private void Start(Intent intent)
    {
        try
        {
            if (MainActivity.Current is { } activity) activity.StartActivity(intent);
            else _context.StartActivity(intent.AddFlags(ActivityFlags.NewTask));
        }
        catch (ActivityNotFoundException e) { Log.Error("nothing opens this", e); }
    }

    public override void Leave() => MainActivity.Current?.MoveTaskToBack(true);

    public override void OpenLink(Uri url) => Start(new Intent(Intent.ActionView, Android.Net.Uri.Parse(url.AbsoluteUri)));

    public override void Share(string text, string title) =>
        Start(Intent.CreateChooser(new Intent(Intent.ActionSend).SetType("text/plain").PutExtra(Intent.ExtraText, text).PutExtra(Intent.ExtraTitle, title), title)!);

    public override void Copy(string text) =>
        ((ClipboardManager)_context.GetSystemService(Context.ClipboardService)!).PrimaryClip = ClipData.NewPlainText("Songless", text);

    public override void KeepScreenOn(bool on)
    {
        if (on) MainActivity.Current?.Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        else MainActivity.Current?.Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
    }

    public override void AllowLandscape(bool on)
    {
        if (MainActivity.Current is { } activity)
            activity.RequestedOrientation = on ? Android.Content.PM.ScreenOrientation.User : Android.Content.PM.ScreenOrientation.UserPortrait;
    }

    public override bool RemovesAnimations => !Android.Animation.ValueAnimator.AreAnimatorsEnabled();

    public override void KeepFromBack(Avalonia.PixelRect? place)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(29) || MainActivity.Current?.Window?.DecorView is not { } view) return;
        view.SystemGestureExclusionRects = place is { } p ? [new Android.Graphics.Rect(p.X, p.Y, p.Right, p.Bottom)] : [];
    }

    private bool _darkPage = true;

    /// <summary>Again for a new window, and after Avalonia set its own.</summary>
    public void SetBarsAgain() => SetBars(_darkPage);

    public override void SetBars(bool darkPage)
    {
        _darkPage = darkPage;
        if (MainActivity.Current?.Window is not { } window || WindowCompat.GetInsetsController(window, window.DecorView) is not { } bars) return;
        bars.AppearanceLightStatusBars = bars.AppearanceLightNavigationBars = !darkPage;
        if (OperatingSystem.IsAndroidVersionAtLeast(29)) window.NavigationBarContrastEnforced = false;
    }

    public override void ShowOutputs()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(34) && Android.Media.MediaRouter2.GetInstance(_context).ShowSystemOutputSwitcher()) return;
        if (OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            _context.SendBroadcast(new Intent("com.android.systemui.action.LAUNCH_MEDIA_OUTPUT_DIALOG").SetPackage("com.android.systemui").PutExtra("package_name", _context.PackageName));
            return;
        }
        Start(OperatingSystem.IsAndroidVersionAtLeast(29) ? new Intent(Android.Provider.Settings.Panel.ActionVolume) : new Intent(Android.Provider.Settings.ActionBluetoothSettings));
    }

    public override void InstallUpdate(string path)
    {
        Check(path);
        var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(_context, _context.PackageName + ".files", new Java.IO.File(path));
        Start(new Intent(Intent.ActionView).SetDataAndType(uri, "application/vnd.android.package-archive").AddFlags(ActivityFlags.GrantReadUriPermission));
    }

    /// <summary>Android refuses another app's or another signer's file too, but only after asking; better not to ask.</summary>
    private void Check(string path)
    {
        var packages = _context.PackageManager!;
        static HashSet<string> Signers(Android.Content.PM.PackageInfo? info) =>
            [.. (info?.SigningInfo?.GetApkContentsSigners() ?? []).Select(s => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s.ToByteArray()!)))];
#pragma warning disable CA1422, CS0618
        var update = packages.GetPackageArchiveInfo(path, Android.Content.PM.PackageInfoFlags.SigningCertificates);
        var own = packages.GetPackageInfo(_context.PackageName!, Android.Content.PM.PackageInfoFlags.SigningCertificates);
#pragma warning restore CA1422, CS0618
        if (update?.PackageName != _context.PackageName || Signers(update) is not { Count: > 0 } signers || !signers.SetEquals(Signers(own)))
            throw new OpenMusic.Core.Support.UpdateException("The update isn't signed by Songless.");
    }

    public override bool IsOnline
    {
        get
        {
            var net = (Android.Net.ConnectivityManager)_context.GetSystemService(Context.ConnectivityService)!;
            return net.GetNetworkCapabilities(net.ActiveNetwork)?.HasCapability(Android.Net.NetCapability.Internet) == true;
        }
    }
}
