#if DEBUG
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Songless.Hub.Client;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Services;

/// <summary>Debug self-test commands for downloads over the hub (needs <c>--hub</c>): this run hosts a hub on loopback, and a
/// made-up iPhone in the same process joins it.</summary>
internal static class SelfTestHub
{
    private static HubClient? _phone;
    private static readonly List<string> _phoneAsked = [];
    /// <summary>The commands the made-up iPhone got (a transfer from it ends with a pause).</summary>
    private static readonly List<string> _phoneGot = [];
    /// <summary>What it plays once it does as it is told ("hub-phone-plays"); null: it only answers.</summary>
    private static H.PlaybackState? _phonePlays;

    public static async Task<bool> RunAsync(string command, string arg)
    {
        var services = App.Services;
        switch (command)
        {
            case "hub-phone":
            {
                // "hub-phone <ms> [file]": hosts the hub and pairs the iPhone, which gives every song (or that file for each), each
                // part after <ms>.
                var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                listener.Start();
                services.Settings.Values.HubPort = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
                listener.Stop();
                await services.Hub.SetHostingAsync(true);
                for (var i = 0; i < 100 && !services.Hub.IsConnected; i++) await Task.Delay(100);
                if (services.Hub.Host is not { } host)
                {
                    Log.Info($"selftest: failed, no hub: {services.Hub.HostError}");
                    return true;
                }
                var words = arg.Split(' ', 2);
                var pause = int.TryParse(words[0], out var ms) ? ms : 0;
                var given = words.Length > 1 ? words[1] : null;
                var audio = new MockAudioResolver();
                var songs = services.Mock!.Catalog.AllTracks.DistinctBy(t => t.Id).ToDictionary(t => t.Id);
                _phoneAsked.Clear();
                var giver = new SongFileGiver(id =>
                {
                    if (id.StartsWith(H.SongPack.AskPrefix, StringComparison.Ordinal))
                    {
                        // Lyrics for every song, so they tell where they are from.
                        var key = id[H.SongPack.AskPrefix.Length..];
                        lock (_phoneAsked) _phoneAsked.Add(key);
                        if (!key.StartsWith("lyrics:", StringComparison.Ordinal)) return null;
                        var lines = new Lyrics([.. Enumerable.Range(0, 40).Select(n => new LyricLine(n * 5, $"Line {n + 1} from the iPhone"))], "iPhone");
                        var pack = new H.SongPack(key, [new(H.PackKinds.Lyrics, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(lines, OpenMusic.Core.Support.OpenMusicJsonContext.Default.Lyrics), null, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())]);
                        var file = Path.Combine(AppServices.DataDirectory, $"selftest-pack-{Guid.NewGuid():N}.slp1");
                        File.WriteAllBytes(file, pack.ToBytes());
                        return new GivenSong(file, H.SongPack.Format, null, null, null);
                    }
                    if (!songs.TryGetValue(id, out var track)) return null;
                    if (given is not null) return new GivenSong(given, Path.GetExtension(given).TrimStart('.'), null, null, -9);
                    var stream = audio.ResolveStreamAsync(track, false, CancellationToken.None).GetAwaiter().GetResult();
                    return new GivenSong(stream.Url.LocalPath, "wav", null, (long)((stream.Duration ?? 0) * 1000), -9);
                }, () => true);
                var device = new H.DeviceInfo { Name = "iPhone", Kind = H.DeviceKinds.IPhone, Model = "iPhone17,1", AppVersion = "0", Commands = [H.SongFiles.Gives, H.SongPack.Gives] };
                var credentials = await HubPairing.PairAsync(host.LocalUrl, host.CreatePairingCode().Code, device, host.Fingerprint);
                _phone = new HubClient(credentials, new HubClientOptions
                {
                    Device = device,
                    CommandHandler = async (command, _) =>
                    {
                        lock (_phoneGot) _phoneGot.Add(command.Command.Kind);
                        if (_phonePlays is { } state) await PhonePlaysAsync(HubService.TestRun(state, command.Command));
                        return new H.CommandResultData { CommandId = command.CommandId, Ok = true };
                    },
                    SongHandler = async (ask, ct) =>
                    {
                        await Task.Delay(pause, ct);
                        return await giver.AnswerAsync(ask, ct);
                    },
                });
                _phone.Start();
                await _phone.WaitUntilConnectedAsync();
                await Task.Delay(500);
                Log.Info($"selftest: the iPhone joined, songs from it: {services.Hub.HasGivers}");
                return true;
            }
            case "hub-phone-state":
            {
                // "hub-phone-state playing|paused <n>": the iPhone has the sample songs from the nth on, at 1:00.
                var says = arg.Split(' ');
                var list = services.Mock!.Catalog.AllTracks.DistinctBy(t => t.Id).Skip(int.Parse(says[1], System.Globalization.CultureInfo.InvariantCulture)).Take(5).Select(HubTracks.ToHub).ToList();
                await _phone!.PublishStateAsync(new H.PlaybackState
                {
                    Track = list[0], PositionMs = 60_000, IsPlaying = says[0] == "playing", PlayedAt = _phone.ServerNow, Queue = new H.QueueSnapshot { Tracks = list, Index = 0 },
                });
                return true;
            }
            case "hub-phone-transfer":
            {
                // "hub-phone-transfer <n>": the iPhone plays the sample songs from the nth on at 0:30 and moves them to this PC
                // (audit 2026-12-20, HUB-1): when the hub answers, whether the iPhone was paused, and what it sees of this PC
                // meanwhile (with "stream-delay" and "streams fail" before it).
                var list = services.Mock!.Catalog.AllTracks.DistinctBy(t => t.Id).Skip(int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)).Take(3).Select(HubTracks.ToHub).ToList();
                await _phone!.PublishStateAsync(new H.PlaybackState
                {
                    Track = list[0], PositionMs = 30_000, IsPlaying = true, PlayedAt = _phone.ServerNow, Queue = new H.QueueSnapshot { Tracks = list, Index = 0, Total = list.Count },
                });
                await Task.Delay(500);
                lock (_phoneGot) _phoneGot.Clear();
                var pc = _phone.Devices.First(d => d.Kind == H.DeviceKinds.Pc).Id;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var seen = new List<string>();
                using var watching = new CancellationTokenSource();
                var watch = Task.Run(async () =>
                {
                    var last = "";
                    while (!watching.IsCancellationRequested)
                    {
                        var now = _phone.States.TryGetValue(pc, out var s) ? $"{s.Track?.Title} playing {s.IsPlaying}" : "nothing";
                        if (now != last) lock (seen) seen.Add($"{clock.ElapsedMilliseconds} ms: {last = now}");
                        try { await Task.Delay(50, watching.Token); } catch (OperationCanceledException) { }
                    }
                });
                string answer;
                try { answer = $"ok, sourcePaused {(await _phone.TransferAsync(_phone.DeviceId, pc)).SourcePaused}"; }
                catch (HubException e) { answer = $"{e.Code} {e.Message}"; }
                var answeredAt = clock.ElapsedMilliseconds;
                await Task.Delay(6000);
                watching.Cancel();
                await watch;
                lock (_phoneGot) Log.Info($"selftest: transfer answered after {answeredAt} ms: {answer}; the iPhone got {(_phoneGot.Count == 0 ? "no command" : string.Join(", ", _phoneGot))}; here {services.Player.State}");
                lock (seen) Log.Info("selftest: the iPhone saw this PC: " + string.Join("; ", seen));
                return true;
            }
            case "hub-phone-plays":
                // From now on the iPhone plays what it is sent, and tells so.
                _phonePlays = new() { Queue = new H.QueueSnapshot { Tracks = [], Index = 0 } };
                return true;
            case "hub-phone-next":
                // It goes on to its next song by itself.
                await PhonePlaysAsync(HubService.TestRun(_phonePlays!, new() { Kind = H.CommandKinds.Next }));
                return true;
            case "hub-phone-got":
                // "hub-phone-got <when>": the commands it got since the last time, and what it plays.
                lock (_phoneGot)
                {
                    Log.Info($"selftest: {arg}: the iPhone got {(_phoneGot.Count == 0 ? "no command" : string.Join(", ", _phoneGot))}; it {(_phonePlays?.IsPlaying == true ? "plays" : "stands at")} \"{_phonePlays?.Track?.Title}\", at {_phonePlays?.Queue?.Index} of {_phonePlays?.Queue?.Tracks.Count}");
                    _phoneGot.Clear();
                }
                return true;
            case "hub-take":
                // The iPhone takes over what plays here, as Devices' Move does.
                Log.Info($"selftest: moved to the iPhone: {await services.Hub.TransferAsync(services.Hub.DeviceId!, _phone!.DeviceId)}, here {services.Player.State}");
                return true;
            case "hub-here":
                Log.Info($"selftest: here {services.Player.Current?.Title} at {services.Player.CurrentTime:0}, {services.Player.State}, {services.Player.Queue.Count} songs; the iPhone sees " +
                         string.Join(", ", _phone!.States.Values.Select(s => $"{s.Track?.Title} at {s.PositionMs / 1000}, playing {s.IsPlaying}, playedAt {s.PlayedAt is not null}")));
                return true;
            case "hub-packs":
            {
                // What the iPhone was asked for, and what it gets from this PC for the song playing.
                lock (_phoneAsked) Log.Info("selftest: the iPhone was asked for " + string.Join(", ", _phoneAsked));
                var pc = _phone!.Devices.First(d => d.Kind == H.DeviceKinds.Pc);
                Log.Info($"selftest: this PC announces {string.Join(", ", pc.Commands ?? [])}");
                var playing = services.Player.Current!.Id;
                foreach (var key in new[] { "lyrics:" + playing, "canvas:" + playing, "playlist:youtubeMusic:nothing" })
                {
                    var path = Path.Combine(AppServices.DataDirectory, "selftest-got.slp1");
                    try
                    {
                        await SongFileFetcher.FetchAsync(_phone.AskSongAsync, pc.Id, H.SongPack.AskPrefix + key, [H.SongPack.Format], path);
                        var pack = H.SongPack.Read(await File.ReadAllBytesAsync(path))!;
                        Log.Info($"selftest: the iPhone got {pack.Key}: {string.Join(", ", pack.Items.Select(i => $"{i.Kind} {i.Bytes.Length} bytes"))}");
                    }
                    catch (SongFileException e)
                    {
                        Log.Info($"selftest: the iPhone didn't get {key}: {e.Reason}");
                    }
                }
                return true;
            }
            case "hub-phone-fetch":
            {
                // What this PC has downloaded, fetched by the iPhone.
                var target = _phone!.Devices.First(d => d.Kind == H.DeviceKinds.Pc);
                foreach (var song in DownloadCenter.Shared.Store.All)
                {
                    var path = Path.Combine(AppPaths.Root, "selftest-fetched");
                    try
                    {
                        var got = await SongFileFetcher.FetchAsync(_phone.AskSongAsync, target.Id, song.Id, ["m4a", "mp3", "wav"], path);
                        Log.Info($"selftest: the iPhone got {got.Bytes} bytes of {song.Bytes}, {got.Format}");
                    }
                    catch (SongFileException e)
                    {
                        Log.Info($"selftest: the iPhone got nothing: {e.Reason}");
                    }
                }
                return true;
            }
            case "hub-downloads":
                Log.Info("selftest: downloads " + string.Join(", ", DownloadCenter.Shared.Store.All.Select(s => $"{s.Track.Title} ({s.Bytes} bytes, from {s.FromDevice ?? "its service"})")));
                return true;
            case "hub-share":
                services.Hub.SetSharesLibrary(arg != "off");
                return true;
            case "hub-songs":
                services.Settings.Values.SongsFromDevices = arg != "off";
                services.Settings.Save();
                return true;
            default:
                return false;
        }
    }

    private static Task PhonePlaysAsync(H.PlaybackState state)
    {
        _phonePlays = state;
        return _phone!.PublishStateAsync(state with { PlayedAt = _phone.ServerNow });
    }
}
#endif
