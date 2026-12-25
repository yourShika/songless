using Songless.Hub.Client;
using H = Songless.Hub.Protocol;
using Songless.Devices;

namespace Songless.Mobile.Devices;

/// <summary>Downloaded songs from device to device over the hub (hub/PROTOCOL.md 7d; HubSession+Songs.swift): what the
/// downloads plug into. Only at home and only encrypted.</summary>
public sealed partial class HubService
{
    /// <summary>Finds a downloaded song's file by the song's id; null when it isn't downloaded. Any thread. The downloads
    /// set it before the model is made ready; without it this phone gives no songs and doesn't say it does.</summary>
    public static Func<string, GivenSong?>? DownloadedSong { get; set; }

    private SongFileGiver? _giver;

    /// <summary>Lyrics, clips, pages and played songs of the listener's devices.</summary>
    internal PackExchange Packs => field ??= new PackExchange(Path.Combine(App.Platform.Current.CacheDirectory, "packs"), PackClient, key => FindPack?.Invoke(key)) { Log = Log.Info };
    internal Func<string, H.SongPack?>? FindPack { get; set; }
    /// <summary>The audio of a song that was played here, by its id.</summary>
    internal Func<string, GivenSong?>? PlayedSong { get; set; }

    /// <summary>Not in a Private Session: nothing is asked for then, nor given.</summary>
    private HubClient? PackClient() => _model.Settings.SongsFromDevices && !_model.IsPrivateNow && _client is { } client && IsAtHome(client) ? client : null;

    /// <summary>Over the local network and with TLS.</summary>
    private static bool IsAtHome(HubClient client) =>
        client.Address.IsLoopback || client.Address.Scheme == Uri.UriSchemeHttps && LocalNetwork.IsLocal(client.Address);

    /// <summary>Another device asks for a part of a song. On the thread pool.</summary>
    private Task<H.SongPartData> GiveSongAsync(H.SongAskedData ask, CancellationToken ct)
    {
        _giver ??= new SongFileGiver(id => PackExchange.IsPack(id) ? Packs.Give(id) : DownloadedSong?.Invoke(id) ?? (_model.IsPrivateNow ? null : PlayedSong?.Invoke(id)), () => _model.Settings.SongsFromDevices && _client is { } client && IsAtHome(client));
        if (ask.Offset == 0 && !PackExchange.IsPack(ask.Song)) Log.Info("hub: another device asks for a song");
        return _giver.AnswerAsync(ask, ct);
    }

    /// <summary>The devices that can give songs now.</summary>
    private List<H.DeviceView> Givers() =>
        _model.Settings.SongsFromDevices && _client is { State: HubConnectionState.Connected, HasSongFiles: true } client && IsAtHome(client)
            ? [.. client.Devices.Where(d => d.Online && d.Id != client.DeviceId && d.Commands?.Contains(H.SongFiles.Gives) == true)] : [];

    public bool HasGivers => Givers().Count > 0;

    /// <summary>For the downloads: fetches the song's file from another device into <paramref name="path"/>. Null when none
    /// has it.</summary>
    /// <param name="id">The song's id as the listener chose it, <c>provider:trackId</c>.</param>
    /// <param name="progress">The giving device's kind, and how far it is.</param>
    public async Task<(FetchedSong File, OpenMusic.Core.Track? Source, string Device)?> FetchSongAsync(string id, IReadOnlyList<string> formats, string path,
        Action<string, double> progress, CancellationToken ct)
    {
        foreach (var device in Givers())
        {
            if (_client is not { } client) return null;
            try
            {
                var report = new Progress<double>(p => progress(device.Kind, p));
                var file = await SongFileFetcher.FetchAsync(client.AskSongAsync, device.Id, id, formats, path, report, ct: ct);
                var source = file.Source is { } audio ? HubTracks.FromHub(audio) : null;
                // Spotify's own audio is never in a file: without the copy's name it can't be played later.
                if (source is null && id.StartsWith("spotify:", StringComparison.Ordinal)) continue;
                return (file, source, device.Kind);
            }
            catch (SongFileException e)
            {
                if (e.Reason != H.SongFileReasons.NotThere) Log.Info($"hub: a song didn't come from another device ({e.Reason})");
            }
        }
        return null;
    }
}
