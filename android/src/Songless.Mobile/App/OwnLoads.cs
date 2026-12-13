namespace Songless.Mobile.App;

/// <summary>Whether Songless may load something now that nobody asked for: Your Mix, Release Radar, the daily look at linked
/// playlists. Only online, not on mobile data, without Battery Saver and outside a Private Session. What the listener opens
/// doesn't ask here. UI thread. iOS: OwnLoads.swift, Windows: OwnAccord.cs.</summary>
public sealed class OwnLoads
{
    public enum Hold { Offline, Metered, EnergySaver, Private }

    private readonly AppModel _model;
    private Hold? _hold;

    /// <summary><see cref="Held"/> is something else now.</summary>
    public event Action? Changed;
    /// <summary>What held it back is over.</summary>
    public event Action? Resumed;

    public OwnLoads(AppModel model)
    {
        _model = model;
        _hold = Held;
        Platform.Current.WatchConditions(Look);
        model.Private.Changed += Look;
    }

    /// <summary>Why not now; null: go ahead.</summary>
    public Hold? Held => _model.Private.IsOn ? Hold.Private : !Platform.Current.IsOnline ? Hold.Offline
        : Platform.Current.IsMetered ? Hold.Metered : Platform.Current.SavesEnergy ? Hold.EnergySaver : null;

    public bool MayLoad => Held is null;
    /// <summary>The listener opened it: also on mobile data and with Battery Saver on.</summary>
    public bool MayLoadByHand => Held is null or Hold.Metered or Hold.EnergySaver;

    public void Look()
    {
        var now = Held;
        if (now == _hold) return;
        _hold = now;
        Changed?.Invoke();
        if (now is null) Resumed?.Invoke();
    }
}
