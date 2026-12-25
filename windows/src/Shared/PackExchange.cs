using System.Security.Cryptography;
using System.Text;
using Songless.Hub.Client;
using H = Songless.Hub.Protocol;

namespace Songless.Devices;

/// <summary>
/// Packs and played songs from device to device (hub/PROTOCOL.md 7e; PackExchange.swift on the iPhone): before a service is
/// asked for a song's lyrics, its clip, its audio, a playlist or an album, the listener's other devices are, and this one
/// gives them what it has. They go the way of downloaded songs: part by part, only at home and only encrypted. Any thread.
/// </summary>
/// <param name="folder">For packs on their way; emptied at the start.</param>
/// <param name="client">The connection, while packs may come and go: switched on, at home, no Private Session. Else null.</param>
/// <param name="find">What this device has under a key, or null.</param>
internal sealed class PackExchange(string folder, Func<HubClient?> client, Func<string, H.SongPack?> find)
{
    /// <summary>A pack is made once for all its parts, and again when it is asked for later.</summary>
    private const long KeepsMs = 60_000;
    /// <summary>A device that didn't answer in time (a phone asleep) isn't waited for again so soon.</summary>
    private const long RestMs = 120_000;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, (string Path, long At)> _given = [];
    private readonly Dictionary<string, long> _rests = [];
    /// <summary>The hub lets a device have four asks open, and downloads need two.</summary>
    private readonly SemaphoreSlim _turns = new(2, 2);
    private bool _emptied;
    private int _number;

    public Action<string>? Log { get; set; }

    public static bool IsPack(string song) => song.StartsWith(H.SongPack.AskPrefix, StringComparison.Ordinal);

    // MARK: Giving

    /// <summary>The file of the pack another device asks for (<see cref="SongFileGiver"/>).</summary>
    public GivenSong? Give(string song)
    {
        if (client() is null) return null;
        var key = song[H.SongPack.AskPrefix.Length..];
        var now = Environment.TickCount64;
        lock (_lock)
        {
            if (_given.TryGetValue(key, out var kept) && now - kept.At < KeepsMs && File.Exists(kept.Path)) return Given(kept.Path);
            if (find(key) is not { } pack) return null;
            var bytes = pack.ToBytes();
            if (bytes.Length > H.SongPack.MaxBytes) return null;
            foreach (var (old, gone) in _given.Where(g => now - g.Value.At >= KeepsMs).ToList())
            {
                _given.Remove(old);
                Delete(gone.Path);
            }
            // The same content is the same file, also for parts asked for later.
            var path = Path.Combine(Folder(), $"give-{Convert.ToHexStringLower(SHA256.HashData(bytes))[..24]}.{H.SongPack.Format}");
            if (!File.Exists(path)) File.WriteAllBytes(path, bytes);
            _given[key] = (path, now);
            return Given(path);
        }
        static GivenSong Given(string path) => new(path, H.SongPack.Format, null, null, null);
    }

    /// <summary>The next ask makes its pack anew (tests).</summary>
    internal void ForgetGiven()
    {
        lock (_lock) _given.Clear();
    }

    // MARK: Taking

    /// <summary>The devices that may have it, computers first: they are awake most of the time.</summary>
    private List<H.DeviceView> Givers(HubClient hub, string gives)
    {
        var now = Environment.TickCount64;
        lock (_lock)
            return [.. hub.Devices.Where(d => d.Online && d.Id != hub.DeviceId && d.Commands?.Contains(gives) == true && !(_rests.TryGetValue(d.Id, out var until) && now < until))
                .OrderBy(d => d.Kind == H.DeviceKinds.Pc ? 0 : 1)];
    }

    public bool HasSongGivers => client() is { State: HubConnectionState.Connected, HasSongFiles: true } hub && Givers(hub, H.SongFiles.Gives).Count > 0;

    /// <summary>The pack under <paramref name="key"/> from another device, or null.</summary>
    /// <param name="first">How long a device may take to begin.</param>
    /// <param name="whole">And how long until all of it is here.</param>
    /// <param name="wanted">Whether a pack is of use; the next device is asked otherwise.</param>
    public async Task<H.SongPack?> AskAsync(string key, TimeSpan first, TimeSpan whole, Func<H.SongPack, bool>? wanted = null, CancellationToken ct = default)
    {
        H.SongPack? pack = null;
        await FetchAsync(H.SongPack.Gives, H.SongPack.AskPrefix + key, [H.SongPack.Format], first, whole, async (_, path) =>
        {
            pack = H.SongPack.Read(await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false));
            if (pack is not null && pack.Key == key && wanted?.Invoke(pack) != false) return true;
            pack = null;
            return false;
        }, ct).ConfigureAwait(false);
        return pack;
    }

    /// <summary>The audio of a song from another device, downloaded or played there. <paramref name="take"/> moves the file
    /// where it belongs and says whether it's of use.</summary>
    /// <param name="song">The song's id, <c>provider:trackId</c>.</param>
    public Task<bool> AskSongAsync(string song, IReadOnlyList<string> formats, Func<FetchedSong, string, Task<bool>> take, CancellationToken ct = default) =>
        FetchAsync(H.SongFiles.Gives, song, formats, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(12), take, ct);

    private async Task<bool> FetchAsync(string gives, string song, IReadOnlyList<string> formats, TimeSpan first, TimeSpan whole, Func<FetchedSong, string, Task<bool>> take, CancellationToken ct)
    {
        if (song.Length > 256 || client() is not { State: HubConnectionState.Connected, HasSongFiles: true } hub) return false;
        var givers = Givers(hub, gives);
        if (givers.Count == 0) return false;
        await _turns.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            foreach (var device in givers)
            {
                // A Private Session may have begun while it waited for its turn, or while the device before was asked.
                if (client() is null) return false;
                using var time = CancellationTokenSource.CreateLinkedTokenSource(ct);
                time.CancelAfter(first);
                var answered = false;
                var path = Path.Combine(Folder(), $"take-{Interlocked.Increment(ref _number)}.{H.SongPack.Format}");
                try
                {
                    var got = await SongFileFetcher.FetchAsync(async (ask, token) =>
                    {
                        try { return await hub.AskSongAsync(ask, token).WaitAsync(token).ConfigureAwait(false); }
                        finally
                        {
                            // Also a no is an answer.
                            if (!token.IsCancellationRequested && !answered)
                            {
                                answered = true;
                                time.CancelAfter(whole);
                            }
                        }
                    }, device.Id, song, formats, path, ct: time.Token).ConfigureAwait(false);
                    if (!await take(got, path).ConfigureAwait(false)) continue;
                    Log?.Invoke($"hub: {Kind(song)} came from another device ({device.Kind}, {got.Bytes / 1000} kB)");
                    return true;
                }
                catch (OperationCanceledException)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!answered) lock (_lock) _rests[device.Id] = Environment.TickCount64 + RestMs;
                    Log?.Invoke($"hub: {Kind(song)} took too long on another device ({device.Kind})");
                }
                catch (Exception e) when (e is SongFileException or IOException or UnauthorizedAccessException)
                {
                    // The next device, and in the end the service.
                    if (e is SongFileException { Reason: H.SongFileReasons.NotThere }) continue;
                    Log?.Invoke($"hub: {Kind(song)} didn't come from another device ({(e as SongFileException)?.Reason ?? e.GetType().Name})");
                }
                finally
                {
                    Delete(path);
                }
            }
            return false;
        }
        finally
        {
            _turns.Release();
        }
    }

    /// <summary>For the log: what it is, not which.</summary>
    private static string Kind(string song) => IsPack(song) ? "a pack (" + song[H.SongPack.AskPrefix.Length..].Split(':')[0] + ")" : "a song";

    private string Folder()
    {
        lock (_lock)
        {
            if (_emptied) return folder;
            _emptied = true;
            Directory.CreateDirectory(folder);
            foreach (var old in Directory.EnumerateFiles(folder, "*." + H.SongPack.Format)) Delete(old);
            return folder;
        }
    }

    private static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A file name for a key.</summary>
    internal static string NameOf(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32];
}
