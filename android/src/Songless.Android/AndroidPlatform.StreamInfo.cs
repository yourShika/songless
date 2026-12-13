using Android.Content;
using Android.Media;
using OpenMusic.Core;
using Songless.Droid.Playback;
using Songless.Mobile.App;

namespace Songless.Droid;

public sealed partial class AndroidPlatform
{
    public override StreamFacts? StreamFacts(Track track) => (AppModel.Current.Engine as ExoEngine)?.Facts(track);

    public override string? OutputName => ((MediaRouter?)_context.GetSystemService(Context.MediaRouterService))?.GetSelectedRoute(MediaRouteType.LiveAudio)?.Name;
}
