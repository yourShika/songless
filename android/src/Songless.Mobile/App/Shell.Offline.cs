using Avalonia;

namespace Songless.Mobile.App;

public sealed partial class Shell
{
    private readonly OfflinePill _offline = new();

    /// <summary>What the pages keep free at the edges: the bars of the phone, and the pill while there is no connection.</summary>
    public Thickness PageSafe => _model.IsOffline ? new(_safe.Left, _safe.Top + OfflinePill.Room, _safe.Right, _safe.Bottom) : _safe;

    private void WatchConnection()
    {
        void Place() => _offline.Margin = new Thickness(0, _safe.Top + 2, 0, 0);
        Place();
        SafeAreaChanged += Place;
        _offline.Show(_model.IsOffline, atOnce: true);
        _model.Downloads.OnlineChanged += () =>
        {
            _offline.Show(_model.IsOffline, atOnce: false);
            SafeAreaChanged?.Invoke();
        };
        L.Changed += _offline.Write;
        Look.Changed += _offline.Write;
    }
}
