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

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, [GeneratedEnum] Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == AskCode) _asked?.TrySetResult(grantResults.FirstOrDefault(Permission.Denied) == Permission.Granted);
    }
}
