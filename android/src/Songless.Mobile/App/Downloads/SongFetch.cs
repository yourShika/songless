using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube.Playback;

namespace Songless.Mobile.App;

/// <summary>Saves one song's audio as one file: a file is read in ranges (googlevideo serves whole files slowly, ranges at
/// full speed), and a song SoundCloud only has in pieces is put together, as the iPhone's DownloadCenter does. Written
/// beside its place first, so a broken transfer never leaves half a song.</summary>
internal static class SongFetch
{
    private const long Chunk = 4 * 1024 * 1024;
    /// <summary>How often a dropped connection is taken up again where it broke.</summary>
    private const int Again = 2;
    public const string PartEnding = ".part";

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.None, PooledConnectionLifetime = TimeSpan.FromMinutes(5), ConnectTimeout = TimeSpan.FromSeconds(15),
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    /// <param name="mayJoin">A stream in pieces may be put together: SoundCloud's. YouTube's isn't made for that.</param>
    public static async Task<(string File, long Bytes)> SaveAsync(PlayableStream stream, string folder, string songId, bool mayJoin, IProgress<double> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var part = Path.Combine(folder, Guid.NewGuid().ToString("N") + PartEnding);
        try
        {
            string extension;
            await using (var output = new FileStream(part, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16, useAsync: true))
            {
                if (stream.Url.IsFile) extension = await CopyAsync(stream.Url.LocalPath, output, progress, ct).ConfigureAwait(false);
                else if (IsInPieces(stream))
                    extension = mayJoin ? await JoinAsync(stream, output, progress, ct).ConfigureAwait(false)
                        : throw ProviderException.Unplayable(L.T("This song only streams in pieces (HLS) and can't be downloaded."));
                else extension = await ReadAsync(stream, output, progress, ct).ConfigureAwait(false);
                if (output.Length == 0) throw ProviderException.Unplayable(L.T("The download came back empty."));
            }
            var file = DownloadStore.FileName(songId, extension);
            var bytes = new FileInfo(part).Length;
            File.Move(part, Path.Combine(folder, file), true);
            return (file, bytes);
        }
        catch
        {
            try { File.Delete(part); } catch (IOException) { }
            throw;
        }
    }

    /// <summary>What a transfer left that ended with the app.</summary>
    public static void CleanUp(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var left in Directory.GetFiles(folder, "*" + PartEnding)) File.Delete(left);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static bool IsInPieces(PlayableStream stream) =>
        stream.MimeType?.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) == true || stream.Url.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);

    private static async Task<string> CopyAsync(string path, Stream output, IProgress<double> progress, CancellationToken ct)
    {
        await using var source = File.OpenRead(path);
        await source.CopyToAsync(output, ct).ConfigureAwait(false);
        progress.Report(1);
        return Path.GetExtension(path) is { Length: > 1 } ending ? ending[1..] : "m4a";
    }

    // MARK: One file

    private static async Task<string> ReadAsync(PlayableStream stream, Stream output, IProgress<double> progress, CancellationToken ct)
    {
        long done = 0;
        long? length = null;
        string? type = null;
        var buffer = new byte[1 << 17];
        while (length is null || done < length)
        {
            for (var tries = 0; ; tries++)
            {
                try
                {
                    using var response = await AskAsync(stream.Url, stream.HttpHeaders, done, done + Chunk - 1, ct).ConfigureAwait(false);
                    type ??= response.Content.Headers.ContentType?.MediaType;
                    var ranged = response.StatusCode == HttpStatusCode.PartialContent;
                    // A server that doesn't know ranges sends it all, from the start.
                    if (!ranged && done > 0) { output.SetLength(done = 0); }
                    length = ranged ? response.Content.Headers.ContentRange?.Length : response.Content.Headers.ContentLength;
                    await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    var before = done;
                    int read;
                    while ((read = await StallLimit.RunAsync(t => body.ReadAsync(buffer, t).AsTask(), ct).ConfigureAwait(false)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        done += read;
                        if (length > 0) progress.Report(Math.Min(1, (double)done / length.Value));
                    }
                    // Without a length the end is where nothing more comes.
                    if (length is null && (!ranged || done - before < Chunk)) length = done;
                    if (done == before && done < length) throw new HttpIOException(HttpRequestError.ResponseEnded, "The server sent nothing more.");
                    break;
                }
                catch (Exception e) when (tries < Again && !ct.IsCancellationRequested && e is HttpIOException or IOException { HResult: not (DiskFull or DiskFullHere) } or HttpRequestException { StatusCode: null })
                {
                    await Task.Delay(TimeSpan.FromSeconds(1 + tries * 2), ct).ConfigureAwait(false);
                }
            }
        }
        return Ending(type ?? stream.MimeType ?? "", stream.Url);
    }

    public const int DiskFull = unchecked((int)0x80070070), DiskFullHere = 28; // Windows, and ENOSPC

    private static async Task<HttpResponseMessage> AskAsync(Uri url, IReadOnlyDictionary<string, string> headers, long? from, long? to, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        if (from is not null) request.Headers.Range = new RangeHeaderValue(from, to);
        var response = await StallLimit.RunAsync(t => Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, t), ct).ConfigureAwait(false);
        if (response.IsSuccessStatusCode) return response;
        using (response) throw new HttpRequestException($"The server answered {(int)response.StatusCode}.", null, response.StatusCode);
    }

    private static string Ending(string type, Uri url) => type.Split(';')[0].Trim().ToLowerInvariant() switch
    {
        "audio/mpeg" or "audio/mp3" => "mp3",
        "audio/mp4" or "audio/m4a" or "audio/aac" or "audio/x-m4a" or "video/mp4" => "m4a",
        "audio/webm" => "webm",
        "audio/ogg" or "audio/opus" => "ogg",
        "audio/wav" or "audio/x-wav" => "wav",
        _ => Path.GetExtension(url.AbsolutePath).TrimStart('.') is { Length: > 0 and <= 4 } ending && ending.All(char.IsAsciiLetterOrDigit) ? ending : "m4a",
    };

    public static string MimeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp3" => "audio/mpeg", ".wav" => "audio/wav", ".webm" => "audio/webm", ".ogg" => "audio/ogg", ".flac" => "audio/flac", ".aac" => "audio/aac", _ => "audio/mp4",
    };

    // MARK: Pieces (HLS)

    internal sealed record Piece(Uri Url, long? From = null, long? Length = null);

    private static async Task<string> JoinAsync(PlayableStream stream, Stream output, IProgress<double> progress, CancellationToken ct)
    {
        string text;
        using (var response = await AskAsync(stream.Url, stream.HttpHeaders, null, null, ct).ConfigureAwait(false))
            text = await StallLimit.RunAsync(response.Content.ReadAsStringAsync, ct).ConfigureAwait(false);
        var (map, pieces) = Pieces(text, stream.Url);
        var all = map is null ? pieces : [map, .. pieces];
        var joined = new MemoryStream();
        var got = new byte[all.Count][];
        var done = 0;
        using var gate = new SemaphoreSlim(4);
        await Task.WhenAll(all.Select(async (piece, i) =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                got[i] = await PieceAsync(piece, stream.HttpHeaders, ct).ConfigureAwait(false);
                progress.Report((double)Interlocked.Increment(ref done) / all.Count);
            }
            finally { gate.Release(); }
        })).ConfigureAwait(false);
        foreach (var bytes in got) joined.Write(bytes);
        // MP3 in pieces is plain MP3 frames, one after the other.
        var whole = joined.ToArray();
        await output.WriteAsync(map is null ? whole : Flat(whole), ct).ConfigureAwait(false);
        return map is null ? "mp3" : "m4a";
    }

    private static async Task<byte[]> PieceAsync(Piece piece, IReadOnlyDictionary<string, string> headers, CancellationToken ct)
    {
        for (var tries = 0; ; tries++)
        {
            try
            {
                using var response = await AskAsync(piece.Url, headers, piece.From, piece.From + piece.Length - 1, ct).ConfigureAwait(false);
                await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                return await StallLimit.ReadAllAsync(body, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (tries < Again && !ct.IsCancellationRequested && e is IOException or HttpRequestException { StatusCode: null })
            {
                await Task.Delay(TimeSpan.FromSeconds(1 + tries * 2), ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The pieces a playlist lists, and the one that goes before them all (MP4). A protected song stays online.</summary>
    internal static (Piece? Map, IReadOnlyList<Piece> Pieces) Pieces(string text, Uri from)
    {
        Piece? map = null;
        var pieces = new List<Piece>();
        (long Length, long? From)? range = null;
        long after = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("#EXT-X-KEY:", StringComparison.Ordinal) && !line.Contains("METHOD=NONE", StringComparison.Ordinal) || line.StartsWith("#EXT-X-STREAM-INF", StringComparison.Ordinal))
                throw ProviderException.Unplayable(L.T("This song only streams in pieces (HLS) and can't be downloaded."));
            if (line.StartsWith("#EXT-X-MAP:", StringComparison.Ordinal))
            {
                if (Quoted(line, "URI") is not { } address) continue;
                var part = Quoted(line, "BYTERANGE") is { } bytes ? Range(bytes) : null;
                map = new Piece(new Uri(from, address), part is null ? null : part.Value.From ?? 0, part?.Length);
            }
            else if (line.StartsWith("#EXT-X-BYTERANGE:", StringComparison.Ordinal)) range = Range(line["#EXT-X-BYTERANGE:".Length..]);
            else if (line.Length > 0 && line[0] != '#')
            {
                if (range is { } r)
                {
                    var start = r.From ?? after;
                    pieces.Add(new Piece(new Uri(from, line), start, r.Length));
                    after = start + r.Length;
                }
                else pieces.Add(new Piece(new Uri(from, line)));
                range = null;
            }
        }
        // Pieces that aren't MP4 or MP3 (transport streams) have no player here as one file.
        if (pieces.Count == 0 || map is null && pieces[0].Url.AbsolutePath.EndsWith(".ts", StringComparison.OrdinalIgnoreCase))
            throw ProviderException.Unplayable(L.T("This song only streams in pieces (HLS) and can't be downloaded."));
        return (map, pieces);

        static (long Length, long? From)? Range(string text)
        {
            var parts = text.Trim().Split('@');
            if (!long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var length)) return null;
            return (length, parts.Length > 1 && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var at) ? at : null);
        }
        static string? Quoted(string line, string name)
        {
            var at = line.IndexOf(name + "=\"", StringComparison.Ordinal);
            if (at < 0) return null;
            at += name.Length + 2;
            var end = line.IndexOf('"', at);
            return end < 0 ? null : line[at..end];
        }
    }

    /// <summary>The joined pieces as an ordinary MP4, so the song can be moved through: every piece has its own index, and
    /// a player only reads one. What isn't as expected stays as it was joined, which still plays.</summary>
    internal static byte[] Flat(byte[] joined)
    {
        try
        {
            byte[]? ftyp = null, moov = null;
            var fragments = new List<FragmentedMp4.Fragment>();
            FragmentedMp4.TrackDefaults defaults = default;
            FragmentedMp4.Head? head = null;
            for (long at = 0; at + 8 <= joined.Length;)
            {
                var (size, type) = Box(joined, at);
                if (size < 8 || at + size > joined.Length) return joined;
                var box = joined.AsSpan((int)at, (int)size);
                switch (type)
                {
                    case "ftyp": ftyp ??= box.ToArray(); break;
                    case "moov":
                        moov ??= box.ToArray();
                        head = new FragmentedMp4.Head(ftyp ?? [], moov, 0, []);
                        defaults = FragmentedMp4.Defaults(head);
                        break;
                    case "moof":
                        var fragment = head is null ? null : FragmentedMp4.ParseMoof(box, at, defaults, out _);
                        // Its data must be exactly the box after it: only then is what was read of it everything.
                        if (fragment is null || at + size + 8 > joined.Length) return joined;
                        var (data, next) = Box(joined, at + size);
                        if (next != "mdat" || fragment.DataOffset != at + size + 8 || fragment.DataLength != data - 8) return joined;
                        fragments.Add(fragment);
                        break;
                }
                at += size;
            }
            if (head is null || fragments.Count == 0) return joined;
            // An edit of no length means "all of it" in pieces, but "nothing" in one file: it is taken out.
            if (moov.AsSpan().IndexOf("edts"u8) is > 0 and var edit) "free"u8.CopyTo(moov.AsSpan(edit));
            var layout = FragmentedMp4.Build(head, fragments);
            var flat = new byte[layout.Length];
            layout.Header.CopyTo(flat, 0);
            foreach (var s in layout.Segments) Array.Copy(joined, s.SourceOffset, flat, s.FlatOffset, s.Length);
            return flat;
        }
        catch (Exception e) when (e is FormatException or ArgumentException or IndexOutOfRangeException or InvalidOperationException or OverflowException)
        {
            return joined;
        }

        static (long Size, string Type) Box(byte[] bytes, long at)
        {
            long size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan((int)at));
            return (size, System.Text.Encoding.ASCII.GetString(bytes, (int)at + 4, 4));
        }
    }
}
