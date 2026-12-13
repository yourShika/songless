namespace Songless.Mobile.Pages;

public sealed partial class HomeTop
{
    private void Stats() => Put(_stats, RecapCards.OnHome(Stats));
}
