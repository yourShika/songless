using Android.Content;
using Android.Net;

namespace Songless.Droid;

public sealed partial class AndroidPlatform
{
    /// <summary>Nothing is loaded by itself over a connection that is paid by what it carries.</summary>
    public override bool MayLoadByItself => IsOnline
        && _context.GetSystemService(Context.ConnectivityService) is ConnectivityManager { IsActiveNetworkMetered: false };
}
