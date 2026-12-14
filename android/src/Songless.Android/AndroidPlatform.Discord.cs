using OpenMusic.Core.Discord;

namespace Songless.Droid;

public sealed partial class AndroidPlatform
{
#if DISCORD
    private HostActivity? _host;

    public override bool HasDiscord => true;

    public override string? DiscordNotices
    {
        get
        {
            using var file = new StreamReader(_context.Assets!.Open("discord-notices.txt"));
            return file.ReadToEnd().Replace("\r", "");
        }
    }

    /// <summary>Discord's library asks for the app's activity, and binds to the Discord app with it. The real one goes when
    /// the listener closes the app while the music plays on, so it gets one that is never on the screen and stands on the app
    /// itself.</summary>
    public override IDiscordStatus OpenDiscord()
    {
        if (_host is null)
        {
            _host = new HostActivity(_context.ApplicationContext!);
            var start = Android.Runtime.JNIEnv.FindClass("com/discord/socialsdk/DiscordSocialSdkInit");
            try
            {
                var set = Android.Runtime.JNIEnv.GetStaticMethodID(start, "setEngineActivity", "(Landroid/app/Activity;)V");
                Android.Runtime.JNIEnv.CallStaticVoidMethod(start, set, new Android.Runtime.JValue(_host));
            }
            finally
            {
                Android.Runtime.JNIEnv.DeleteGlobalRef(start);
            }
        }
        return new DiscordSdk();
    }

    private sealed class HostActivity : Android.App.Activity
    {
        public HostActivity(Android.Content.Context app) => AttachBaseContext(app);
        public HostActivity(nint handle, Android.Runtime.JniHandleOwnership transfer) : base(handle, transfer) { }
    }
#endif
}
