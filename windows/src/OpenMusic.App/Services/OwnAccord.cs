using Windows.Networking.Connectivity;
using Windows.System.Power;

namespace OpenMusic.App.Services;

/// <summary>
/// Whether Songless may load something now that nobody asked for: Your Mix, Release Radar, the daily look at linked
/// playlists. Only online, on a connection that isn't metered, without Energy Saver, outside a Private Session (also one of
/// a device this PC plays in sync with) and not while a full-screen game runs (<see cref="GameMode"/>). The playlists and
/// albums on a service that are kept downloaded wait only for the connection and a game's end (<see cref="MayLoadKept"/>).
/// What the listener opens or asks for doesn't ask here. UI thread.
/// </summary>
internal static class OwnAccord
{
    public enum Hold { Offline, Metered, EnergySaver, Private, Game }

    private static AppServices? _services;
    private static Hold? _hold, _line;

    /// <summary><see cref="Held"/> is something else now (not told for a game).</summary>
    public static event Action? Changed;

    /// <summary>What held it back is over (a game's end: <see cref="MayLoad"/> calls then).</summary>
    public static event Action? Resumed;

    /// <summary>Online again on a connection that isn't metered, whatever else holds back.</summary>
    public static event Action? Connected;

    /// <summary>Called once at launch, after <see cref="DownloadCenter.Start"/>.</summary>
    public static void Start(AppServices services)
    {
        _services = services;
        (_hold, _line) = (Find(), Line());
        DownloadCenter.Shared.OnlineChanged += Look;
        services.Private.Changed += Look;
        var isPrivate = services.IsPrivateNow;
        services.Sync.Changed += () =>
        {
            if (services.IsPrivateNow == isPrivate) return;
            isPrivate = services.IsPrivateNow;
            Look();
        };
        void Later() => services.Dispatcher.TryEnqueue(Look);
        try
        {
            NetworkInformation.NetworkStatusChanged += _ => Later();
            PowerManager.EnergySaverStatusChanged += (_, _) => Later();
        }
        catch (Exception e)
        {
            Log.Info($"can't watch the connection and the battery ({e.GetType().Name})");
        }
    }

    /// <summary>Why not now; null: go ahead.</summary>
    public static Hold? Held => Find() ?? (GameMode.Active ? Hold.Game : null);

    /// <summary>False: not now. <paramref name="goOn"/> is called when the game that is running is over; for everything else
    /// there is <see cref="Resumed"/>.</summary>
    public static bool MayLoad(Action goOn) => Find() is null && !GameMode.HoldsBack(goOn);

    /// <summary>For the new songs of what is kept downloaded, which the listener asked for with Keep Downloaded: a Private
    /// Session and Energy Saver don't hold them back. Afterwards there is <see cref="Connected"/>.</summary>
    public static bool MayLoadKept(Action goOn) => Line() is null && !GameMode.HoldsBack(goOn);

    private static Hold? Find()
    {
        if (_services is not { } services) return Hold.Offline; // not started
        if (services.IsPrivateNow) return Hold.Private;
        return Line() ?? (SavesEnergy() ? Hold.EnergySaver : null);
    }

    /// <summary>What the connection says.</summary>
    private static Hold? Line() => _services is null || !DownloadCenter.Shared.IsOnline ? Hold.Offline : IsMetered() ? Hold.Metered : null;

    private static void Look()
    {
        var wasConnected = _line is null;
        _line = Line();
        if (_line is null && !wasConnected) Connected?.Invoke();
        var before = _hold;
        _hold = Find();
        if (_hold == before) return;
        Changed?.Invoke();
        if (_hold is null) Resumed?.Invoke();
    }

    /// <summary>A hotspot, a connection Windows was told is metered, one over its data limit. Can't tell: not.</summary>
    public static bool IsMetered()
    {
#if DEBUG
        if (_forcedMetered is { } forced) return forced;
#endif
        try
        {
            return NetworkInformation.GetInternetConnectionProfile()?.GetConnectionCost() is { } cost
                && (cost.NetworkCostType is NetworkCostType.Fixed or NetworkCostType.Variable || cost.Roaming || cost.OverDataLimit);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Windows' Energy Saver is on.</summary>
    public static bool SavesEnergy()
    {
        try
        {
            return PowerManager.EnergySaverStatus == EnergySaverStatus.On;
        }
        catch (Exception)
        {
            return false;
        }
    }

#if DEBUG
    private static bool? _forcedMetered;

    /// <summary>Debug self-test: as if the connection were metered (or not), null as it is.</summary>
    internal static void ForceMetered(bool? metered)
    {
        _forcedMetered = metered;
        Look();
    }
#endif
}
