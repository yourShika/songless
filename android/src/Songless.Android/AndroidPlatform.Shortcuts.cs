using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Graphics.Drawables;
using Songless.Mobile.App;

namespace Songless.Droid;

public sealed partial class AndroidPlatform
{
    public override void SetShortcuts(IReadOnlyList<Shortcut> shortcuts)
    {
        if (_context.GetSystemService(Context.ShortcutService) is not ShortcutManager manager) return;
        try
        {
            manager.SetDynamicShortcuts([.. shortcuts.Select((s, i) =>
            {
                var intent = new Intent(_context, typeof(MainActivity));
                if (s.Opens.Contains("://", StringComparison.Ordinal)) intent.SetAction(Intent.ActionView)!.SetData(Android.Net.Uri.Parse(s.Opens));
                else intent.SetAction(Intent.ActionMain)!.PutExtra(MainActivity.Opens, s.Opens);
                using var picture = BitmapFactory.DecodeByteArray(s.Picture, 0, s.Picture.Length)!;
                return new ShortcutInfo.Builder(_context, s.Id).SetShortLabel(s.Title)!.SetRank(i)!.SetIcon(Icon.CreateWithAdaptiveBitmap(picture))!.SetIntent(intent)!.Build()!;
            })]);
        }
        // Android counts how often an app changes them in the background.
        catch (Java.Lang.IllegalStateException e) { Log.Info("shortcuts: " + e.GetType().Name); }
    }
}
