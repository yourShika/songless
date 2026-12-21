using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using OpenMusic.Core;
using Songless.Droid.Playback;
using Songless.Mobile.App;
using Songless.Mobile.Design;

namespace Songless.Droid;

[Application]
public sealed class SonglessApplication(IntPtr handle, JniHandleOwnership ownership) : AvaloniaAndroidApplication<SonglessApp>(handle, ownership)
{
    public override void OnCreate()
    {
        Diagnostics.Start(CacheDir?.AbsolutePath);
        Log.Sink = text => Android.Util.Log.Info("Songless", text);
        AndroidEnvironment.UnhandledExceptionRaiser += (_, e) => { Android.Util.Log.Error("Songless", e.Exception.ToString()); Log.Error("crash", e.Exception); Diagnostics.Flush(); };
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("unobserved", e.Exception); e.SetObserved(); };
        Platform.Current = new AndroidPlatform(this);
        // YouTube's file servers out of reach, and which one answered after all (HttpRangeStream).
        OpenMusic.Providers.YouTube.Playback.StreamServers.Log = text => Log.Info(text);
        // Made-up music and no network: build with -p:Demo=true.
#if DEMO
        SonglessApp.Demo = true;
        if (Path.Combine(FilesDir!.AbsolutePath, "update-test.json") is var feed && File.Exists(feed)) Updates.TestFeed = feed;
        byte[] secret = [1, 2, 3, 250];
        Log.Info($"key store: {(Platform.Current.Unseal!(Platform.Current.Seal!(secret)).SequenceEqual(secret) ? "works" : "FAILS")}");
#endif
        SonglessApp.Created = model => _ = new MediaCenter(this, model);
        base.OnCreate();
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) => SonglessApp.Configure(base.CustomizeAppBuilder(builder));
}

[Activity(Label = "Songless", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTask, ScreenOrientation = ScreenOrientation.UserPortrait, WindowSoftInputMode = Android.Views.SoftInput.AdjustNothing,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.UiMode
        | ConfigChanges.Density | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.FontScale | ConfigChanges.Locale | ConfigChanges.LayoutDirection)]
[IntentFilter([Intent.ActionSend], Categories = [Intent.CategoryDefault], DataMimeType = "text/plain", Label = "Songless")]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable], DataSchemes = ["songless", "openmusic"], DataHost = "pair", Label = "Songless")]
public sealed partial class MainActivity : AvaloniaMainActivity
{
    public static MainActivity? Current { get; private set; }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Current = this;
        // The system's font size: the text follows it (within what the layouts take).
        Songless.Mobile.Design.Ui.TextScale = Math.Clamp(Resources?.Configuration?.FontScale ?? 1f, 0.85, 1.3);
        base.OnCreate(savedInstanceState);
        CanvasScreen.Prepare(FindViewById<Android.Views.ViewGroup>(Android.Resource.Id.Content)!);
        // Brought back after Android ended the app (from the recent apps, or restored with its state): the intent is the
        // one it was once started with, and its shortcut or link was done then. Only the last queue comes back.
        if (savedInstanceState is null && Intent is { } intent && !intent.Flags.HasFlag(ActivityFlags.LaunchedFromHistory)) Take(intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        Take(intent);
    }

    protected override void OnDestroy()
    {
        if (Current == this) Current = null;
        base.OnDestroy();
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus) (Platform.Current as AndroidPlatform)?.SetBarsAgain();
    }

    protected override void OnStart()
    {
        base.OnStart();
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { AppModel.Current?.Hub.SetVisible(true); AppModel.Current?.Auto.SetInFront(true); });
        IsOnScreen = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => AppModel.Current?.Updates.Opened(), Avalonia.Threading.DispatcherPriority.Background);
        Avalonia.Threading.Dispatcher.UIThread.Post(() => AppModel.Current?.CameBack(), Avalonia.Threading.DispatcherPriority.Background);
        Avalonia.Threading.Dispatcher.UIThread.Post(() => AppModel.Current?.Backups.RunIfDue(), Avalonia.Threading.DispatcherPriority.Background);
    }

    protected override void OnStop()
    {
        base.OnStop();
        AppModel.Current?.Hub.SetVisible(false);
        AppModel.Current?.Auto.SetInFront(false);
        IsOnScreen = false;
        Shell.Current?.NowPlaying.Watch();
        AppModel.Current?.Flush();
        AppModel.Current?.Backups.RunIfDue();
    }

    /// <summary>A Spotify, YouTube or SoundCloud link shared with Songless: it plays or opens.</summary>
    private static void Take(Intent? intent)
    {
#if DEMO
        if (intent?.GetStringExtra("do") is { } said) Avalonia.Threading.Dispatcher.UIThread.Post(() => DemoCommands.Run(said));
#endif
        if (TakeCommand(intent) || TakePlaylist(intent)) return;
        // A pairing link, from a QR code or a message: the app shows where it leads and asks.
        if (intent is { Action: Intent.ActionView, DataString: { } pairing })
        {
            intent.SetAction(null);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => AppModel.Current?.Hub.Open(pairing), Avalonia.Threading.DispatcherPriority.Background);
            return;
        }
        if (intent?.GetStringExtra(Opens) is { } opens)
        {
            intent.RemoveExtra(Opens);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => AppModel.Current?.OpenFrom(opens), Avalonia.Threading.DispatcherPriority.Background);
            return;
        }
        if (intent?.Action != Intent.ActionSend || intent.GetStringExtra(Intent.ExtraText) is not { } text) return;
        intent.SetAction(null);
        var word = text.Split([' ', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(w => w.StartsWith("http", StringComparison.OrdinalIgnoreCase));
        if (word is not null && Uri.TryCreate(word, UriKind.Absolute, out var url) && OpenMusic.Core.Support.ServiceLink.Parse(url) is { } link)
            Avalonia.Threading.Dispatcher.UIThread.Post(() => AppModel.Current?.Open(link), Avalonia.Threading.DispatcherPriority.Background);
    }
}
