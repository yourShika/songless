using Android.App;
using Android.Appwidget;
using Android.Content;
using Android.Graphics;
using Android.Widget;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Songless.Mobile.App;
using Songless.Mobile.Design;

namespace Songless.Droid.Playback;

/// <summary>The Home screen widget: the song with its cover, the sung line instead of the artist where Lyrics on the Lock
/// Screen is on, and Previous, Play/Pause and Next. With nothing loaded, Play starts Your Mix, else the song heard last,
/// else Liked Songs, and the widget names it. A tap anywhere else
/// opens the app. <see cref="MediaCenter"/> redraws it whenever the notification changes.</summary>
[BroadcastReceiver(Exported = true, Label = "Songless")]
[IntentFilter([AppWidgetManager.ActionAppwidgetUpdate])]
[MetaData(AppWidgetManager.MetaDataAppwidgetProvider, Resource = "@xml/home_widget_info")]
public sealed class HomeWidget : AppWidgetProvider
{
    public override void OnUpdate(Context? context, AppWidgetManager? manager, int[]? appWidgetIds)
    {
        if (context is null) return;
        // Placed or Android restarted: the model and the media center come first, then the song.
        SonglessApp.EnsureModel();
        Refresh(context);
    }

    /// <summary>Draws every placed widget anew.</summary>
    public static void Refresh(Context context)
    {
        PlayTile.Refresh(context);
        try
        {
            var manager = AppWidgetManager.GetInstance(context)!;
            var ids = manager.GetAppWidgetIds(new ComponentName(context, Java.Lang.Class.FromType(typeof(HomeWidget))));
            if (ids is not { Length: > 0 }) return;
            manager.UpdateAppWidget(ids, Views(context));
        }
        catch (Exception e)
        {
            Log.Error("home widget", e);
        }
    }

    public static RemoteViews Views(Context context)
    {
        var views = new RemoteViews(context.PackageName, Resource.Layout.home_widget);
        var model = AppModel.Current;
        var track = model?.Player.Current;
        var plays = model?.Player.IsPlaying == true;
        views.SetTextViewText(Resource.Id.widget_title, track?.DisplayTitle ?? "Songless");
        views.SetTextViewText(Resource.Id.widget_subtitle, track is null
            ? (model is null ? "" : CarService.Something(model).Name)
            : model!.LiveLyrics.Line is { } line ? "♪ " + line : track.ArtistLine);
        if (track is not null && MediaCenter.Current?.CoverNow is { } cover) views.SetImageViewBitmap(Resource.Id.widget_cover, Small(cover));
        else views.SetImageViewResource(Resource.Id.widget_cover, Resource.Mipmap.appicon);
        views.SetImageViewResource(Resource.Id.widget_toggle, plays ? Resource.Drawable.ic_pause : Resource.Drawable.ic_play);
        views.SetContentDescription(Resource.Id.widget_toggle, L.T(plays ? "Pause" : "Play"));
        views.SetContentDescription(Resource.Id.widget_previous, L.T("Previous"));
        views.SetContentDescription(Resource.Id.widget_next, L.T("Next"));
        views.SetBoolean(Resource.Id.widget_previous, "setEnabled", track is not null);
        views.SetBoolean(Resource.Id.widget_next, "setEnabled", track is not null);
        views.SetInt(Resource.Id.widget_previous, "setImageAlpha", track is null ? 90 : 255);
        views.SetInt(Resource.Id.widget_next, "setImageAlpha", track is null ? 90 : 255);
        views.SetOnClickPendingIntent(Resource.Id.widget_root, PendingIntent.GetActivity(context, 0,
            new Intent(context, typeof(MainActivity)).SetFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop), PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent));
        views.SetOnClickPendingIntent(Resource.Id.widget_toggle, Button(context, WidgetButtons.Toggle));
        views.SetOnClickPendingIntent(Resource.Id.widget_previous, Button(context, WidgetButtons.Previous));
        views.SetOnClickPendingIntent(Resource.Id.widget_next, Button(context, WidgetButtons.Next));
        return views;
    }

    private static PendingIntent Button(Context context, string action) => PendingIntent.GetBroadcast(context, action.GetHashCode(),
        new Intent(context, typeof(WidgetButtons)).SetAction(action), PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;

    /// <summary>A widget holds little: the cover at the size it is shown, with round corners (launchers don't clip).</summary>
    private static Bitmap Small(Bitmap cover)
    {
        const int size = 168;
        var small = Bitmap.CreateBitmap(size, size, Bitmap.Config.Argb8888!)!;
        using var canvas = new Canvas(small);
        using var paint = new Paint(PaintFlags.AntiAlias | PaintFlags.FilterBitmap);
        paint.SetShader(new BitmapShader(Bitmap.CreateScaledBitmap(cover, size, size, true)!, Shader.TileMode.Clamp!, Shader.TileMode.Clamp!));
        canvas.DrawRoundRect(new RectF(0, 0, size, size), 36, 36, paint);
        return small;
    }
}

/// <summary>The widget's buttons. Not exported: only the widget's own taps reach it.</summary>
[BroadcastReceiver(Exported = false)]
public sealed class WidgetButtons : BroadcastReceiver
{
    public const string Toggle = "songless.widget.toggle", Next = "songless.widget.next", Previous = "songless.widget.previous";

    public override void OnReceive(Context? context, Intent? intent)
    {
        if (intent?.Action is not { } action) return;
        var model = SonglessApp.EnsureModel();
        // The app may not have run yet: its sign-ins and last queue first, or the widget plays Liked Songs and the restore
        // then stops it. Meanwhile Android keeps the app awake for it, as for a headset's button (MediaButtons).
        var pending = GoAsync();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await model.ReadyAsync();
                Press(model, action);
            }
            finally
            {
                pending?.Finish();
            }
        });
    }

    /// <summary>What a button does; the demo's <c>widget</c> command presses them too.</summary>
    public static void Press(AppModel model, string action)
    {
        var player = model.Player;
        Log.Info($"home widget: {action[(action.LastIndexOf('.') + 1)..]}");
        switch (action)
        {
            case Toggle when player.Current is null: CarService.Play(model, CarService.Something(model).MediaId); break;
            case Toggle: player.TogglePlayPause(); break;
            case Next when player.Current is not null: player.Next(); break;
            case Previous when player.Current is not null: player.Previous(); break;
        }
    }
}
