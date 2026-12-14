using OpenMusic.Core;
using Songless.Mobile.Devices;

namespace Songless.Mobile.App;

public sealed partial class AppModel
{
    /// <summary>The listener's own hub: the other devices, what they play, and the library they share.</summary>
    public HubService Hub { get; private set; } = null!;

    /// <summary>Once the rest of the model is there.</summary>
    private void OpenHub(string data)
    {
        Hub = new HubService(this, data);
        StartPacks(data);
    }

    /// <summary>A pairing link was opened: the sheet shows where it leads and asks.</summary>
    public void AskToPair(Songless.Hub.Protocol.PairingUri link) => ShowSheet(Pages.SettingsSheet.Pairing(link));

    public void Show(Toast toast) => ToastShown?.Invoke(toast);

    /// <summary>The song a stand-in plays for.</summary>
    internal static Track OriginalOf(Track track) => Original(track);

    /// <summary>The heart, set by another device. False when the service didn't take it.</summary>
    public async Task<bool> SetLikedAsync(Track track, bool liked)
    {
        if (!CanLike(track)) return false;
        var key = LikeKey(track);
        var was = _likes.TryGetValue(key, out var known) ? known : (bool?)null;
        if (was == liked) return true;
        _likes[key] = liked;
        LikeChanged?.Invoke(track.Id);
        try
        {
            await ProviderOfLike(track)!.SetLikedAsync(Original(track), liked);
            Forget("library:");
            return true;
        }
        catch (Exception e)
        {
            if (was is { } before) _likes[key] = before;
            else _likes.Remove(key);
            LikeChanged?.Invoke(track.Id);
            Log.Error("like from another device", e);
            return false;
        }
    }
}
