using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Runtime;

namespace Songless.Droid;

public sealed partial class MainActivity
{
    /// <summary>What a notification or a shortcut on the app's icon opens (AppModel.OpenFrom).</summary>
    public const string Opens = "songless.open";

    public static bool IsOnScreen { get; private set; }

    private const int AskCode = 4100;
    private TaskCompletionSource<bool>? _asked;

    /// <summary>Android asks the listener for a permission.</summary>
    public Task<bool> AskAsync(string permission)
    {
        _asked?.TrySetResult(false);
        _asked = new TaskCompletionSource<bool>();
        RequestPermissions([permission], AskCode);
        return _asked.Task;
    }

    private const int PickCode = 4200;
    private TaskCompletionSource<Intent?>? _picked;

    /// <summary>One of Android's pickers; null: the listener went back.</summary>
    public Task<Intent?> PickAsync(Intent ask)
    {
        _picked?.TrySetResult(null);
        _picked = new TaskCompletionSource<Intent?>();
        try { StartActivityForResult(ask, PickCode); }
        catch (ActivityNotFoundException) { _picked.TrySetResult(null); }
        return _picked.Task;
    }

    protected override void OnActivityResult(int requestCode, [GeneratedEnum] Result resultCode, Intent? data)
    {
        if (requestCode == PickCode) _picked?.TrySetResult(resultCode == Result.Ok ? data : null);
        else base.OnActivityResult(requestCode, resultCode, data);
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, [GeneratedEnum] Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == AskCode) _asked?.TrySetResult(grantResults.FirstOrDefault(Permission.Denied) == Permission.Granted);
    }
}
