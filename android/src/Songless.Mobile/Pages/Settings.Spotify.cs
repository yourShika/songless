using Avalonia.Controls;
using Avalonia.VisualTree;
using OpenMusic.Core;
using OpenMusic.Providers.Spotify;

namespace Songless.Mobile.Pages;

public sealed partial class SettingsSheet
{
    private static List<SpotifyConnectEngine.Device>? _spotifyDevices;

    /// <summary>Where the Spotify app plays Spotify's songs through Spotify Connect: on this phone or another device.</summary>
    private void SpotifyDevices(Stack into)
    {
        var s = Model.Settings;
        var devices = _spotifyDevices ?? [];
        var rows = new List<Control?>
        {
            Choice(L.T("Automatic"), s.SpotifyDevice is null, () => Pick(null)),
        };
        rows.AddRange(devices.Select(d => Choice(d.Active ? L.F("%@ (active)", d.Name) : d.Name, s.SpotifyDevice == d.Id, () => Pick(d))));
        // Chosen, and not there now.
        if (s.SpotifyDevice is { } chosen && devices.All(d => d.Id != chosen)) rows.Add(Choice(s.SpotifyDeviceName ?? chosen, true, () => { }));
        rows.Add(Link(L.T("Refresh"), FindSpotifyDevices));
        Section(into, L.T("Play On"), L.T(Platform.Current.HasSpotify || Model.IsDemo
            ? "Automatic is the device that plays Spotify now, else this phone. If Spotify sleeps on this phone, Songless opens it for a moment."
            : "The Spotify app isn't installed on this phone, so songs need another device with Spotify open."), [.. rows]);
        if (_spotifyDevices is null) FindSpotifyDevices();

        void Pick(SpotifyConnectEngine.Device? device)
        {
            (s.SpotifyDevice, s.SpotifyDeviceName) = (device?.Id, device?.Name);
            Keep();
        }
    }

    private async void FindSpotifyDevices()
    {
        await Task.Yield(); // the page is being written
        try
        {
            _spotifyDevices = Model.Spotify is { } spotify ? await spotify.Engine.DevicesAsync()
                : [new("1", Platform.Current.DeviceName, "Smartphone", true), new("2", "Wohnzimmer", "Speaker", false)];
        }
        catch (Exception e)
        {
            _spotifyDevices ??= [];
            Model.Report(e);
        }
        if (this.IsAttachedToVisualTree()) Write();
    }
}
