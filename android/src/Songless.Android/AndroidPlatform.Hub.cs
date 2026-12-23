using Android.Content;
using Android.Media;
using Android.Net;
using OpenMusic.Core;
using Songless.Mobile.App;

namespace Songless.Droid;

public sealed partial class AndroidPlatform
{
    private AudioManager Audio => (AudioManager)_context.GetSystemService(Context.AudioService)!;

    public override double? MediaVolume =>
        Audio.GetStreamMaxVolume(Android.Media.Stream.Music) is > 0 and var most ? Math.Clamp(Audio.GetStreamVolume(Android.Media.Stream.Music) / (double)most, 0, 1) : null;

    public override bool SetMediaVolume(double volume)
    {
        if (Audio.IsVolumeFixed) return false;
        try
        {
            Audio.SetStreamVolume(Android.Media.Stream.Music, (int)Math.Round(Math.Clamp(volume, 0, 1) * Audio.GetStreamMaxVolume(Android.Media.Stream.Music)), 0);
            return true;
        }
        catch (Java.Lang.SecurityException e) // "Do not disturb" can forbid it.
        {
            Log.Error("volume", e);
            return false;
        }
    }

    public override bool SoundTaken => Playback.MediaCenter.Current?.SoundTaken == true;

    public override void StayPaused() => Playback.MediaCenter.Current?.StayPaused();
    public override bool PlayAfterCall() => Playback.MediaCenter.Current?.PlayAfterCall() == true;

    public override bool OpenCamera()
    {
        if (MainActivity.Current is not { } activity) return false;
        try
        {
            activity.StartActivity(new Intent(Android.Provider.MediaStore.IntentActionStillImageCamera));
            return true;
        }
        catch (Exception e) when (e is ActivityNotFoundException or Java.Lang.SecurityException) { return false; }
    }
}
