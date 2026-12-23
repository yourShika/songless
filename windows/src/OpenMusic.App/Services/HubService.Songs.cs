using OpenMusic.Core;
using OpenMusic.Core.Library;
using Songless.Hub.Client;
using H = Songless.Hub.Protocol;
using Songless.Devices;

namespace OpenMusic.App.Services;

/// <summary>Downloaded songs from device to device over the hub (hub/PROTOCOL.md 7d; HubSession+Songs.swift on the iPhone):
/// this PC gives its downloads to the listener's iPhone and takes the iPhone's. Only at home and only encrypted.</summary>
public sealed partial class HubService
{
    /// <summary>What the player plays from a file.</summary>
    internal static readonly string[] SongFormats = ["m4a", "mp3", "wav"];

    private SongFileGiver? _giver;

    /// <summary>Lyrics, clips, pages and played songs of the listener's devices.</summary>
    internal PackExchange Packs => field ??= new PackExchange(Path.Combine(AppServices.DataDirectory, "cache", "packs"), PackClient, key => FindPack?.Invoke(key)) { Log = text => Log.Info(text) };
    internal Func<string, H.SongPack?>? FindPack { get; set; }
    /// <summary>False in a Private Session: nothing is asked for then, nor given.</summary>
    internal Func<bool> PacksAllowed { get; set; } = () => true;
    /// <summary>The audio of a song that was played here, by its id.</summary>
    internal Func<string, GivenSong?>? PlayedSong { get; set; }

    private HubClient? PackClient() => _settings.Values.SongsFromDevices && PacksAllowed() && _client is { } client && IsAtHome(client) ? client : null;

    /// <summary>Over the local network and with TLS (a hub on this PC is both).</summary>
    private static bool IsAtHome(HubClient client) =>
        client.Address.IsLoopback || client.Address.Scheme == Uri.UriSchemeHttps && LocalNetwork.IsLocal(client.Address);

    /// <summary>Another device asks for a part of a song. On the thread pool.</summary>
    private Task<H.SongPartData> GiveSongAsync(H.SongAskedData ask, CancellationToken ct)
    {
        _giver ??= new SongFileGiver(id => PackExchange.IsPack(id) ? Packs.Give(id) : FindSong(id) ?? (PacksAllowed() ? PlayedSong?.Invoke(id) : null), () => _settings.Values.SongsFromDevices && _client is { } client && IsAtHome(client));
        if (ask.Offset == 0 && !PackExchange.IsPack(ask.Song)) Log.Info("hub: another device asks for a song");
        return _giver.AnswerAsync(ask, ct);
    }

    private static GivenSong? FindSong(string id) => DownloadCenter.Shared.Giving(id) is not { } found ? null
        : new GivenSong(found.Path, Path.GetExtension(found.Path).TrimStart('.').ToLowerInvariant(), found.Audio is { } audio ? HubTracks.ToHub(audio) : null,
            found.Song.Duration is { } seconds ? (long)(seconds * 1000) : null, found.Song.LoudnessDb);

    /// <summary>The devices that can give songs now.</summary>
    private List<H.DeviceView> Givers() =>
        _settings.Values.SongsFromDevices && _client is { State: HubConnectionState.Connected, HasSongFiles: true } client && IsAtHome(client)
            ? [.. client.Devices.Where(d => d.Online && d.Id != client.DeviceId && d.Commands?.Contains(H.SongFiles.Gives) == true)] : [];

#if DEBUG
    /// <summary>Self-test: gives songs as another device would.</summary>
    internal static Func<Track, string, Action<string, double>, Task<(FetchedSong File, Track? Source, string Device)?>>? DebugGiver { get; set; }
    public bool HasGivers => DebugGiver is not null || Givers().Count > 0;
#else
    public bool HasGivers => Givers().Count > 0;
#endif

    /// <summary>Fetches the song's file from another device into <paramref name="path"/>. Null when none has it; the reason is
    /// in the log.</summary>
    public async Task<(FetchedSong File, Track? Source, string Device)?> FetchSongAsync(Track track, string path, Action<string, double> progress, CancellationToken ct)
    {
#if DEBUG
        if (DebugGiver is { } pretended) return await pretended(track, path, progress);
#endif
        foreach (var device in Givers())
        {
            if (_client is not { } client) return null;
            try
            {
                var report = new Progress<double>(p => progress(device.Kind, p));
                var file = await SongFileFetcher.FetchAsync(client.AskSongAsync, device.Id, DownloadStore.SongId(track), SongFormats, path, report, ct: ct);
                var source = file.Source is { } audio ? HubTracks.FromHub(audio) : null;
                // Spotify's own audio is never in a file: without the copy's name it can't be played later.
                if (source is null && track.Provider == ProviderId.Spotify) continue;
                return (file, source, device.Kind);
            }
            catch (SongFileException e)
            {
                if (e.Reason != H.SongFileReasons.NotThere) Log.Info($"hub: a song didn't come from another device ({e.Reason}): {e.Message}");
            }
        }
        return null;
    }
}
