using OpenMusic.Core;
using Microsoft.UI.Xaml.Controls;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Services;

/// <summary>Play Next and Add to Queue on the device the bar controls (the iPhone, through the hub), beside this PC's own.</summary>
public static partial class MediaMenus
{
    /// <summary>Adds the two entries while another device is the active one and takes songs for its queue.
    /// <paramref name="songs"/> is asked on a click (an album's or playlist's songs may have to be loaded).</summary>
    private static void AddRemoteQueueItems(MenuFlyout menu, Func<Func<IReadOnlyList<Track>, Task>, Task> songs)
    {
        if (Transport.Remote is not { } remote) return;
        var device = remote.Device;
        if (S.Hub.Runs(device, H.CommandKinds.QueueNext))
            menu.Items.Add(Item(Strings.F("Play Next on {0}", device.Name), PlayNextGlyph, "MenuPlayNextRemote",
                () => _ = songs(tracks => S.Hub.QueueOnAsync(device, tracks, next: true))));
        if (S.Hub.Runs(device, H.CommandKinds.QueueAdd))
            menu.Items.Add(Item(Strings.F("Add to Queue on {0}", device.Name), AddToQueueGlyph, "MenuAddToQueueRemote",
                () => _ = songs(tracks => S.Hub.QueueOnAsync(device, tracks, next: false))));
    }

    private static void AddRemoteQueueItems(MenuFlyout menu, IReadOnlyList<Track> tracks) => AddRemoteQueueItems(menu, run => run(tracks));
}
