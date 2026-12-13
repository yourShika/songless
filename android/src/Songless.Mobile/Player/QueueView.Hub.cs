using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core;

namespace Songless.Mobile.PlayerViews;

public sealed partial class QueueView
{
    /// <summary>The song's words, and in front of the artist who of the party wished for it. The rows all have one height, so
    /// the badge takes no line of its own.</summary>
    private static Control Words(QueueEntry entry)
    {
        var hub = AppModel.Current.Hub;
        var guest = Ui.Text("", Style.Caption, Brushes.White);
        guest.MaxWidth = 170;
        var badge = new Border
        {
            Background = Look.White(0.16), CornerRadius = new CornerRadius(9), Height = 18, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), IsVisible = false,
            Child = Ui.Row(4, Ui.Icon("person.2.fill", 11, Brushes.White), guest).PadX(7),
        };
        void Now()
        {
            var name = hub.Party.GuestOf(entry.Uid);
            badge.IsVisible = name is not null;
            if (name is not null) guest.Text = L.F("Wish from %@", name);
        }
        return Ui.Column(1, Ui.Text(entry.Track.DisplayTitle, Style.Body, Brushes.White), Ui.Row(0, badge, entry.IsDiscovery ? Parts.DiscoveryBadge(Look.White(0.14), Look.White(0.85)).Pad(0, 0, 6, 0) : null, Ui.Text(entry.Track.ArtistLine, Style.Subheadline, Look.White(0.6)).Grow()))
            .While(() => { hub.Changed += Now; Now(); }, () => hub.Changed -= Now).Grow();
    }
}
