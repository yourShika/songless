using System.Collections.Concurrent;
using System.Security.Cryptography;
using Songless.Hub.Protocol;

namespace Songless.Hub.Client;

// Port of Sources/SonglessHubKit/SongFiles.swift: both ends of a song file's way from device to device (PROTOCOL.md 7b).

/// <summary>A downloaded song another device may have.</summary>
public sealed record GivenSong(string Path, string Format, Track? Source, long? DurationMs, double? LoudnessDb);

/// <summary>Gives downloaded songs to the listener's other devices, part by part. Any thread.</summary>
/// <param name="find">The song's file, by the song's id (<c>provider:trackId</c>); null when it isn't downloaded.</param>
/// <param name="isOn">The listener allows it, and this device reaches the hub over the local network and encrypted.</param>
/// <param name="now">A clock in ms (tests move it).</param>
public sealed class SongFileGiver(Func<string, GivenSong?> find, Func<bool> isOn, Func<long>? now = null)
{
    /// <summary>At most so many parts a second (5 MB), so playing and everything else on the hub go on beside it; a few more
    /// at the start.</summary>
    public const double PartsPerSecond = 13, Burst = 26;

    private readonly Func<long> _now = now ?? (() => Environment.TickCount64);
    private readonly Lock _lock = new();
    private double _tokens = Burst;
    private long? _refilled;
    /// <summary>Hashes of the last files, by path, size and time of change: each part says it.</summary>
    private readonly ConcurrentDictionary<(string Path, long Size, DateTime Changed), string> _hashes = [];

    public async Task<SongPartData> AnswerAsync(SongAskedData ask, CancellationToken ct = default)
    {
        static SongPartData No(string reason) => new() { Reason = reason };
        if (!isOn()) return No(SongFileReasons.Off);
        if (!Take()) return No(SongFileReasons.Busy);
        try
        {
            if (find(ask.Song) is not { } song || new FileInfo(song.Path) is not { Exists: true, Length: > 0 } file) return No(SongFileReasons.NotThere);
            if (!ask.Formats.Contains(song.Format, StringComparer.OrdinalIgnoreCase)) return No(SongFileReasons.Format);
            if (file.Length > SongFiles.MaxBytes) return No(SongFileReasons.TooLarge);
            var stream = new FileStream(song.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16, useAsync: true);
            await using (stream.ConfigureAwait(false))
            {
                var key = (song.Path, file.Length, file.LastWriteTimeUtc);
                if (!_hashes.TryGetValue(key, out var hash))
                {
                    if (_hashes.Count > 50) _hashes.Clear();
                    _hashes[key] = hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
                }
                if (ask.Hash is { } wanted && wanted != hash || ask.Offset < 0 || ask.Offset >= file.Length) return No(SongFileReasons.Changed);
                stream.Position = ask.Offset;
                var bytes = new byte[Math.Min(SongFiles.PartBytes, file.Length - ask.Offset)];
                await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
                var first = ask.Offset == 0;
                return new SongPartData
                {
                    Offset = ask.Offset, Size = file.Length, Hash = hash, Format = song.Format.ToLowerInvariant(), Data = Convert.ToBase64String(bytes),
                    Source = first ? song.Source : null, DurationMs = first ? song.DurationMs : null, LoudnessDb = first ? song.LoudnessDb : null,
                };
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return No(SongFileReasons.Failed);
        }
    }

    private bool Take()
    {
        lock (_lock)
        {
            var now = _now();
            _tokens = Math.Min(Burst, _tokens + Math.Max(0, now - (_refilled ?? now)) * PartsPerSecond / 1000);
            _refilled = now;
            if (_tokens < 1) return false;
            _tokens -= 1;
            return true;
        }
    }
}

/// <summary>A song file that came from another device, whole and checked.</summary>
public sealed record FetchedSong(string Format, long Bytes, Track? Source, long? DurationMs, double? LoudnessDb);

/// <summary>The song didn't come from the other device; the caller goes the usual way.</summary>
public sealed class SongFileException(string reason, string message) : Exception(message)
{
    /// <summary><see cref="SongFileReasons"/>, or the hub's error code.</summary>
    public string Reason { get; } = reason;
}

/// <summary>Fetches a song from another device into a file: one part after the other, each checked to be the next one of the
/// same file. A lost connection is waited for a moment and the file goes on where it stopped; at the end its hash has to be
/// right.</summary>
public static class SongFileFetcher
{
    private const int MaxTries = 5, MaxBusy = 40;

    /// <param name="ask">One <c>song.ask</c> (<see cref="HubClient.AskSongAsync"/>).</param>
    /// <param name="path">Where the bytes go. Deleted again when it doesn't work out.</param>
    /// <param name="wait">Between tries (tests don't wait).</param>
    public static async Task<FetchedSong> FetchAsync(Func<SongAskData, CancellationToken, Task<SongPartData>> ask, string target, string song,
        IReadOnlyList<string> formats, string path, IProgress<double>? progress = null, Func<TimeSpan, CancellationToken, Task>? wait = null, CancellationToken ct = default)
    {
        wait ??= Task.Delay;
        static SongFileException Wrong(string what) => new(SongFileReasons.Failed, what);
        var finished = false;
        try
        {
            SongPartData? first = null;
            long offset = 0;
            int failed = 0, busy = 0, changed = 0;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
            await using (file.ConfigureAwait(false))
            {
                while (first is null || offset < first.Size)
                {
                    SongPartData part;
                    try
                    {
                        part = await ask(new SongAskData { Target = target, Song = song, Formats = [.. formats], Offset = offset, Hash = first?.Hash }, ct).ConfigureAwait(false);
                    }
                    catch (HubException e) when (e.Reason == SongFileReasons.Busy && ++busy <= MaxBusy)
                    {
                        await wait(TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false);
                        continue;
                    }
                    catch (HubException e) when (e.Reason == SongFileReasons.Changed && ++changed <= 1)
                    {
                        // Downloaded again there meanwhile: the new file from the start.
                        (first, offset) = (null, 0);
                        file.SetLength(0);
                        _ = hash.GetHashAndReset();
                        continue;
                    }
                    // Only a file that has begun is worth waiting for.
                    catch (HubException e) when (first is not null && e.Code is (HubException.Disconnected or ErrorCodes.Timeout or ErrorCodes.TargetOffline) && ++failed < MaxTries)
                    {
                        await wait(TimeSpan.FromSeconds(failed * 2), ct).ConfigureAwait(false);
                        continue;
                    }
                    catch (HubException e)
                    {
                        throw new SongFileException(e.Reason ?? e.Code, e.Message);
                    }
                    var bytes = new byte[SongFiles.PartBytes];
                    if (part.Data.Length > SongFiles.PartBytes / 3 * 4 + 4 || !Convert.TryFromBase64String(part.Data, bytes, out var count) || count == 0) throw Wrong("a part can't be read");
                    if (part.Offset != offset) throw Wrong("a part is out of order");
                    if (first is null)
                    {
                        if (part.Size is <= 0 or > SongFiles.MaxBytes) throw new SongFileException(SongFileReasons.TooLarge, "the file is too large");
                        if (!formats.Contains(part.Format, StringComparer.Ordinal)) throw new SongFileException(SongFileReasons.Format, "the file has another format");
                        if (part.Hash.Length != 64) throw Wrong("the file has no hash");
                        first = part;
                    }
                    else if (part.Size != first.Size || part.Hash != first.Hash) throw Wrong("a part is from another file");
                    if (offset + count > first.Size) throw Wrong("there is more than the whole file");
                    await file.WriteAsync(bytes.AsMemory(0, count), ct).ConfigureAwait(false);
                    hash.AppendData(bytes, 0, count);
                    offset += count;
                    (failed, busy) = (0, 0);
                    progress?.Report((double)offset / first.Size);
                }
            }
            if (Convert.ToHexStringLower(hash.GetHashAndReset()) != first.Hash) throw Wrong("the file isn't what it should be");
            finished = true;
            return new FetchedSong(first.Format, first.Size, first.Source, first.DurationMs, first.LoudnessDb);
        }
        finally
        {
            if (!finished)
            {
                try { File.Delete(path); } catch (IOException) { }
            }
        }
    }
}
