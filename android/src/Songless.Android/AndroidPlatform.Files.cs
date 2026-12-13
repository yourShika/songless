using Android.Content;
using AndroidX.Core.Content;

namespace Songless.Droid;

public sealed partial class AndroidPlatform
{
    public override void ShareFile(string path, string title, string type)
    {
        var file = FileProvider.GetUriForFile(_context, _context.PackageName + ".files", new Java.IO.File(path))!;
        var send = new Intent(Intent.ActionSend).SetType(type).PutExtra(Intent.ExtraStream, file).PutExtra(Intent.ExtraTitle, title).AddFlags(ActivityFlags.GrantReadUriPermission);
        // The share sheet's own preview reads the file from the clip.
        send.ClipData = ClipData.NewRawUri(title, file);
        Start(Intent.CreateChooser(send, title)!.AddFlags(ActivityFlags.GrantReadUriPermission));
    }
}
