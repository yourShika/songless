using System.IO.Compression;

namespace OpenMusic.Core.Library;

/// <summary>Reads the files somebody picked for <see cref="ListeningImport"/>: .json and .html as they are, and the
/// listening histories inside a .zip. A file is somebody's download: sizes are limited, and one that can't be read is
/// named instead of stopping the rest. iOS: HistoryFiles.</summary>
public static class ListeningFiles
{
    /// <summary>One file unpacked; Takeout's whole history of years is below that.</summary>
    private const long MaxFileBytes = 1024L * 1024 * 1024;
    /// <summary>Everything together.</summary>
    private const long MaxBytes = 4L * 1024 * 1024 * 1024;

    /// <param name="Name">The files that held a history, for the list of imports.</param>
    /// <param name="Failed">Names of files that couldn't be read or aren't a listening history.</param>
    /// <param name="Unread">Names of histories in a .zip that are damaged or too large.</param>
    /// <param name="Short">Plays under 30 seconds, YouTube's skipped ones with them.</param>
    public sealed record Reading(ListeningImport Import, string Name, IReadOnlyList<string> Failed, IReadOnlyList<string> Unread, int Short);

    /// <summary>Blocking; call it off the UI thread. <paramref name="progress"/> gets 0…1.</summary>
    /// <param name="privateTimes">Songless' own private sessions (<see cref="PrivateSession.Windows"/>), as a copy.</param>
    public static Reading Read(IReadOnlyList<string> paths, IProgress<double>? progress, CancellationToken cancellation,
        IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)>? privateTimes = null)
    {
        var import = new ListeningImport(privateTimes);
        var names = new List<string>();
        var failed = new List<string>();
        var unread = new List<string>();
        var left = MaxBytes;
        for (var i = 0; i < paths.Count && !import.IsFull; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var name = Path.GetFileName(paths[i]);
            var at = i;
            var before = import.Files;
            try
            {
                if (Path.GetExtension(paths[i]).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    using var zip = ZipFile.OpenRead(paths[i]);
                    var entries = ListeningImport.Histories(zip.Entries, e => e.FullName, e => e.Length);
                    for (var j = 0; j < entries.Count && !import.IsFull; j++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        // One that is damaged or too large doesn't cost the others.
                        try
                        {
                            using var stream = entries[j].Open();
                            import.Add(ReadAll(stream, entries[j].Length, ref left));
                        }
                        catch (Exception e) when (IsUnreadable(e))
                        {
                            unread.Add(entries[j].Name);
                        }
                        progress?.Report((at + (j + 1.0) / entries.Count) / paths.Count);
                    }
                }
                else
                {
                    using var stream = File.OpenRead(paths[i]);
                    import.Add(ReadAll(stream, stream.Length, ref left));
                }
            }
            catch (Exception e) when (IsUnreadable(e))
            {
                failed.Add(name);
                continue;
            }
            if (import.Files > before) names.Add(name);
            else failed.Add(name);
            progress?.Report((i + 1.0) / paths.Count);
        }
        // Spotify hands out a dozen files for a dozen years.
        var listed = names.Count <= 2 ? string.Join(", ", names) : $"{names[0]} (+{names.Count - 1})";
        return new Reading(import, listed, failed, unread, import.Short + import.SkippedSoon);
    }

    private static bool IsUnreadable(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException;

    /// <summary>At most the length the file says it has: a zip can claim less than it unpacks to.</summary>
    private static byte[] ReadAll(Stream stream, long length, ref long left)
    {
        if (length > MaxFileBytes || length > left) throw new InvalidDataException("too large");
        left -= length;
        var bytes = new byte[length];
        var read = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        return read == bytes.Length ? bytes : bytes[..read];
    }
}
