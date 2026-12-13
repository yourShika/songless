using OpenMusic.Core;
using H = Songless.Hub.Protocol;

namespace Songless.Mobile.Views;

public static partial class Menus
{
    /// <summary>"Play Next on …" and "Add to Queue on …" under this phone's own, while another device is the one controlled
    /// from here and takes them.</summary>
    private static void AddHubLines(List<MenuLine> lines, MediaItem item)
    {
        var hub = Model.Hub;
        if (item is MediaItem.ArtistItem || hub.Remote?.Device is not { } device) return;
        var at = lines.FindIndex(line => line.Text == L.T("Add to Queue")) + 1;
        if (hub.Runs(device, H.CommandKinds.QueueAdd)) lines.Insert(at, new(L.F("Add to Queue on %@", device.Name), "text.line.last.and.arrowtriangle.forward", () => hub.QueueOn(item, next: false, device)));
        if (hub.Runs(device, H.CommandKinds.QueueNext)) lines.Insert(at, new(L.F("Play Next on %@", device.Name), "text.line.first.and.arrowtriangle.forward", () => hub.QueueOn(item, next: true, device)));
    }
}
