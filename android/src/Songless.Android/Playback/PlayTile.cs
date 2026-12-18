using Android.App;
using Android.Content;
using Android.Graphics.Drawables;
using Android.Service.QuickSettings;
using Android.Views;
using Avalonia.Threading;
using OpenMusic.Core.Support;
using Songless.Mobile.App;
using Songless.Mobile.Design;

namespace Songless.Droid.Playback;

/// <summary>A Quick Settings tile: Play and Pause, with the song that plays under its name. With nothing loaded it starts
/// what the widget would (Your Mix, the song heard last, Liked Songs). <see cref="HomeWidget.Refresh"/> redraws it too.</summary>
[Service(Exported = true, Label = "Songless", Icon = "@drawable/ic_play", Permission = "android.permission.BIND_QUICK_SETTINGS_TILE")]
[IntentFilter([ActionQsTile])]
public sealed class PlayTile : TileService
{
    public override void OnStartListening()
    {
        base.OnStartListening();
        Draw();
    }

    public override void OnClick()
    {
        base.OnClick();
        var model = SonglessApp.EnsureModel();
        // The app may not have run yet: its sign-ins and last queue first (as the widget's buttons).
        Dispatcher.UIThread.Post(async () =>
        {
            await model.ReadyAsync();
            WidgetButtons.Press(model, WidgetButtons.Toggle);
            Draw();
        });
    }

    private void Draw()
    {
        if (QsTile is not { } tile) return;
        var player = AppModel.Current?.Player;
        var plays = player?.IsPlaying == true;
        tile.State = plays ? TileState.Active : TileState.Inactive;
        tile.Label = "Songless";
        if (OperatingSystem.IsAndroidVersionAtLeast(29)) tile.Subtitle = player?.Current?.DisplayTitle ?? L.T("Play");
        tile.Icon = Icon.CreateWithResource(this, plays ? Resource.Drawable.ic_pause : Resource.Drawable.ic_play);
        tile.ContentDescription = L.T(plays ? "Pause" : "Play");
        tile.UpdateTile();
    }

    /// <summary>Asks Android to draw the tile anew, where it is placed (the song or Play/Pause changed).</summary>
    public static void Refresh(Context context)
    {
        try
        {
            RequestListeningState(context, new ComponentName(context, Java.Lang.Class.FromType(typeof(PlayTile))));
        }
        catch (Exception e)
        {
            Log.Info($"quick settings tile: {e.GetType().Name}");
        }
    }
}

/// <summary>A headset's or the car's Play button with Songless not running (after a restart): the last queue back, then it
/// goes on. While Songless runs its media session takes the buttons (<see cref="MediaCenter"/>).</summary>
[BroadcastReceiver(Exported = true)]
[IntentFilter([Intent.ActionMediaButton])]
public sealed class MediaButtons : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (intent?.Action != Intent.ActionMediaButton) return;
        var key = OperatingSystem.IsAndroidVersionAtLeast(33)
            ? intent.GetParcelableExtra(Intent.ExtraKeyEvent, Java.Lang.Class.FromType(typeof(KeyEvent))) as KeyEvent
#pragma warning disable CA1422
            : intent.GetParcelableExtra(Intent.ExtraKeyEvent) as KeyEvent;
#pragma warning restore CA1422
        if (key is not { Action: KeyEventActions.Down, RepeatCount: 0 }) return;
        var model = SonglessApp.EnsureModel();
        var pending = GoAsync();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await model.ReadyAsync();
                var player = model.Player;
                Log.Info($"media button: {key.KeyCode}");
                switch (key.KeyCode)
                {
                    case Keycode.MediaPlay or Keycode.MediaPlayPause or Keycode.Headsethook when player.Current is null:
                        CarService.Play(model, CarService.Something(model).MediaId);
                        break;
                    case Keycode.MediaPlay: player.Resume(); break;
                    case Keycode.MediaPlayPause or Keycode.Headsethook: player.TogglePlayPause(); break;
                    case Keycode.MediaPause or Keycode.MediaStop: player.Pause(); break;
                    case Keycode.MediaNext when player.Current is not null: player.Next(); break;
                    case Keycode.MediaPrevious when player.Current is not null: player.Previous(); break;
                }
            }
            finally
            {
                pending?.Finish();
            }
        });
    }
}
