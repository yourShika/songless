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
        Log.Sink = text => Android.Util.Log.Info("Songless", text);
        AndroidEnvironment.UnhandledExceptionRaiser += (_, e) => Android.Util.Log.Error("Songless", e.Exception.ToString());
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("unobserved", e.Exception); e.SetObserved(); };
        Platform.Current = new AndroidPlatform(this);
        // Made-up music and no network: build with -p:Demo=true.
#if DEMO
        SonglessApp.Demo = true;
#endif
        SonglessApp.Created = model => _ = new MediaCenter(this, model);
        base.OnCreate();
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) => SonglessApp.Configure(base.CustomizeAppBuilder(builder));
}

[Activity(Label = "Songless", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTask, WindowSoftInputMode = Android.Views.SoftInput.AdjustNothing,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.UiMode
        | ConfigChanges.Density | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.FontScale | ConfigChanges.Locale | ConfigChanges.LayoutDirection)]
[IntentFilter([Intent.ActionSend], Categories = [Intent.CategoryDefault], DataMimeType = "text/plain", Label = "Songless")]
public sealed class MainActivity : AvaloniaMainActivity
{
    public static MainActivity? Current { get; private set; }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Current = this;
        base.OnCreate(savedInstanceState);
        Take(Intent);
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

    protected override void OnStop()
    {
        base.OnStop();
        AppModel.Current?.Flush();
    }

    /// <summary>A Spotify, YouTube or SoundCloud link shared with Songless: it plays or opens.</summary>
    private static void Take(Intent? intent)
    {
        if (intent?.Action != Intent.ActionSend || intent.GetStringExtra(Intent.ExtraText) is not { } text) return;
        intent.SetAction(null);
        var word = text.Split([' ', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(w => w.StartsWith("http", StringComparison.OrdinalIgnoreCase));
        if (word is not null && Uri.TryCreate(word, UriKind.Absolute, out var url) && OpenMusic.Core.Support.ServiceLink.Parse(url) is { } link)
            Avalonia.Threading.Dispatcher.UIThread.Post(() => AppModel.Current?.Open(link), Avalonia.Threading.DispatcherPriority.Background);
    }
}
