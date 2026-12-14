using Avalonia.Controls;
using Avalonia.VisualTree;
using OpenMusic.Core;
using OpenMusic.Providers.Spotify;

namespace Songless.Mobile.Pages;

public sealed partial class SettingsSheet
{
    private static List<SpotifyConnectEngine.Device>? _spotifyDevices;

    /// <summary>Where Spotify's songs play: from YouTube Music, or by the Spotify app through Spotify Connect, on this phone
    /// or another device.</summary>
    private void SpotifySongs(Stack into)
    {
        var s = Model.Settings;
        void Play(string from)
        {
            if (s.SpotifyPlayback == from) return;
            s.SpotifyPlayback = from;
            Keep();
        }
        Section(into, L.T("Spotify Songs"), L.T(Model.SpotifyPlaysItself
                ? "Needs Spotify Premium. Songless starts each song in the Spotify app and shows it here; equalizer and transitions don't reach it. When Spotify can't play, YouTube Music steps in if that is on under Playback."
                : "Each song's match on YouTube Music plays, by title, artist and length. Equalizer and transitions work with it."),
            Choice(L.T("YouTube Music"), !Model.SpotifyPlaysItself, () => Play("youtube")),
            Choice(L.T("Spotify App"), Model.SpotifyPlaysItself, () => Play("connect")));
        if (!Model.SpotifyPlaysItself) return;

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
