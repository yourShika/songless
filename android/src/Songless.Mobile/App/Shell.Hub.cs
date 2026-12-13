namespace Songless.Mobile.App;

public sealed partial class Shell
{
    private double _hubRoomThen;

    /// <summary>What another device takes over the tab bar: its song where this phone has none, and the banner.</summary>
    private double HubRoom => (_model.Player.Current is null && _model.Hub.Remote is not null ? 56 : 0) + (_model.Hub.Remote is not null || _model.Hub.Offer is not null ? 52 : 0);

    private void FollowHub() => _model.Hub.Changed += () =>
    {
        if (HubRoom == _hubRoomThen) return;
        _hubRoomThen = HubRoom;
        SafeAreaChanged?.Invoke();
    };
}
