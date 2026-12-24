using System.Globalization;

namespace OpenMusic.Core.Support;

// Port of Sources/OpenMusicCore/Support/SafeJSONFile.swift: the same rules on both apps.

/// <summary>What went wrong reading one of the app's own JSON files at launch, for the notice that tells the listener.</summary>
public sealed record JsonFileProblem
{
    /// <summary>The file's name (<c>mixes.json</c>).</summary>
    public required string FileName { get; init; }

    /// <summary>Where the damaged file was put aside (full path), so nothing in it is lost. Null: it couldn't be moved or
    /// copied, or couldn't be opened at all; it is then left where it is and not written over until the next start.</summary>
    public string? BrokenCopy { get; init; }

    /// <summary>The data came from the last good version (<c>&lt;name&gt;.bak</c>) instead.</summary>
    public bool FromBackup { get; init; }

    /// <summary>The file was read, but some entries in it couldn't be and were left out (the rest are there).</summary>
    public bool PartlyRead { get; init; }

    /// <summary>The file was gone but its <c>.bak</c> was there (a save stopped between its steps): the <c>.bak</c> was read
    /// and put back as the file.</summary>
    public bool WasMissing { get; init; }

    /// <summary>Why, for the log.</summary>
    public required string Error { get; init; }

    /// <summary>The file is left alone this run: saves to it are skipped.</summary>
    public bool SavesBlocked => BrokenCopy is null && !WasMissing;
}

/// <summary>
/// One of the app's own JSON files (settings, playlists, the play log, the downloads index, the queue), read and written
/// so that a damaged file is never silently replaced by defaults:
/// <list type="bullet">
/// <item>Saves write a temporary file, flush it to disk and swap it in,
/// keeping the version it replaces as <c>&lt;name&gt;.bak</c>.</item>
/// <item>A file that can't be decoded is renamed to <c>&lt;name&gt;.broken-&lt;yyyyMMdd-HHmmss&gt;.json</c> and kept; the
/// store then starts from the <c>.bak</c> if that reads (and puts it back as the file), else from nothing.</item>
/// <item>A decoder that skips bad entries (<see cref="Lenient"/>) keeps the rest; the file as it was is copied aside.</item>
/// <item>A file that can't be opened at all (no access, another program holds it) may be fine: it is left where it is and
/// not written over until the next start.</item>
/// <item>A missing file with a good <c>.bak</c> beside it (a save stopped between its steps) is put back from the
/// <c>.bak</c>.</item>
/// </list>
/// <see cref="Problem"/> says what happened, for a notice. A missing file without a <c>.bak</c> is no problem (nothing
/// saved yet). A store that reports a partly read file writes what it read back at once, so the next start reads a clean
/// file and doesn't tell again.
/// </summary>
public sealed class JsonFileStore<T> where T : class
{
    private readonly Func<byte[], (T Value, int Skipped)> _decode;
    private readonly Func<DateTimeOffset> _clock;

    /// <param name="decode">Throws when the bytes aren't a valid file.</param>
    /// <param name="clock">Now, for the broken copy's name (tests).</param>
    public JsonFileStore(string path, Func<byte[], T> decode, Func<DateTimeOffset>? clock = null)
        : this(path, (Func<byte[], (T, int)>)(bytes => (decode(bytes), 0)), clock)
    {
    }

    private JsonFileStore(string path, Func<byte[], (T, int)> decode, Func<DateTimeOffset>? clock)
    {
        FilePath = Path.GetFullPath(path);
        _decode = decode;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>A store whose decoder leaves out entries it can't read and says how many it left out.</summary>
    public static JsonFileStore<T> Lenient(string path, Func<byte[], (T Value, int Skipped)> decode, Func<DateTimeOffset>? clock = null) =>
        new(path, (Func<byte[], (T, int)>)(bytes => decode(bytes)), clock);

    public string FilePath { get; }

    public string FileName => Path.GetFileName(FilePath);

    /// <summary>The last good version: what the file held before the last save.</summary>
    public string BackupPath => BackupPathOf(FilePath);

    /// <summary>What went wrong at the last <see cref="Load"/>, or null.</summary>
    public JsonFileProblem? Problem { get; private set; }

    /// <summary>The file couldn't be read and couldn't be set aside: <see cref="Save"/> leaves it alone.</summary>
    public bool SavesBlocked => Problem?.SavesBlocked == true;

    /// <summary>The saved value; null when nothing is saved, or the file is damaged and no good <c>.bak</c> exists
    /// (see <see cref="Problem"/>).</summary>
    public T? Load()
    {
        Problem = null;
        if (!File.Exists(FilePath))
        {
            // Nothing saved yet, unless a .bak is there: then a save stopped between its steps (a crash, the power) and
            // the last good version is put back, so it isn't written over by the next save.
            if (!File.Exists(BackupPath) || !TryBackup(out var kept)) return null;
            try
            {
                File.Copy(BackupPath, FilePath, overwrite: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
            Problem = new JsonFileProblem { FileName = FileName, FromBackup = true, WasMissing = true, Error = "the file was missing; its .bak was read" };
            return kept;
        }
        byte[] bytes;
        try
        {
            bytes = WithoutBom(File.ReadAllBytes(FilePath));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Can't be opened: it may well be fine, so it stays as it is and isn't written over. The .bak, if it reads,
            // shows what was there meanwhile.
            var fromBackup = TryBackup(out var old);
            Problem = new JsonFileProblem { FileName = FileName, FromBackup = fromBackup, Error = e.Message };
            return old;
        }
        string error;
        try
        {
            var (value, skipped) = _decode(bytes);
            if (skipped == 0) return value;
            // The rest reads: keep it, and the file as it was beside it (the next save writes only what was read).
            Problem = new JsonFileProblem
            {
                FileName = FileName,
                BrokenCopy = SetAside(FilePath, keepOriginal: true, _clock()),
                PartlyRead = true,
                Error = skipped == 1 ? "1 entry couldn't be read" : $"{skipped} entries couldn't be read",
            };
            return value;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            error = e.Message;
        }
        var broken = SetAside(FilePath, keepOriginal: false, _clock());
        var restored = TryBackup(out var backup);
        if (restored && broken is not null)
        {
            // Back as the file, so the next start finds it even if nothing is saved before then.
            try
            {
                File.Copy(BackupPath, FilePath, overwrite: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
        Problem = new JsonFileProblem { FileName = FileName, BrokenCopy = broken, FromBackup = restored, Error = error };
        return backup;
    }

    /// <summary>Writes <paramref name="bytes"/> (see <see cref="Write"/>). Returns false, writing nothing, while the file
    /// is left alone (<see cref="SavesBlocked"/>). Throws <see cref="IOException"/> or
    /// <see cref="UnauthorizedAccessException"/> when the disk refuses.</summary>
    /// <param name="alsoAsBackup">Write the <c>.bak</c> with the same bytes: after something was removed on purpose
    /// (History or Stats cleared), so the last version doesn't keep it and bring it back.</param>
    public bool Save(byte[] bytes, bool alsoAsBackup = false)
    {
        if (SavesBlocked) return false;
        Write(FilePath, bytes);
        if (alsoAsBackup) WriteFlushed(BackupPath, bytes);
        return true;
    }

    private bool TryBackup(out T? value)
    {
        value = null;
        try
        {
            if (!File.Exists(BackupPath)) return false;
            value = _decode(WithoutBom(File.ReadAllBytes(BackupPath))).Value;
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return false;
        }
    }

    /// A file saved by an editor (Notepad) may start with a UTF-8 byte order mark; it's still a good file.
    private static byte[] WithoutBom(byte[] bytes) =>
        bytes is [0xEF, 0xBB, 0xBF, ..] ? bytes[3..] : bytes;

    // MARK: The file rules, for stores that keep their own format

    public static string BackupPathOf(string path) => path + ".bak";

    /// <summary>Writes <paramref name="bytes"/> to <paramref name="path"/> atomically: a temporary file next to it, flushed
    /// to disk, then swapped in, the old file kept as <c>&lt;name&gt;.bak</c>. Never leaves a half-written file. Without room
    /// for the <c>.bak</c> it is saved all the same, and one that couldn't be saved leaves nothing behind that takes space.</summary>
    public static void Write(string path, byte[] bytes)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temp = full + ".tmp";
        WriteTemp(temp, bytes);
        if (File.Exists(full))
        {
            // Elsewhere it deletes the last .bak before it knows that a new one fits (Android allows no hard links).
            if (OperatingSystem.IsWindows() && TryReplace(temp, full)) return;
            KeepAsBackup(full);
        }
        try
        {
            File.Move(temp, full, overwrite: true);
        }
        catch (Exception)
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <summary>False where a plain move may still work (a scanner holding the old file a moment, some file systems). The old
    /// file may be the .bak already then.</summary>
    private static bool TryReplace(string temp, string full)
    {
        try
        {
            File.Replace(temp, full, BackupPathOf(full), ignoreMetadataErrors: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Copied beside it first, so the last .bak stays until the new one is complete. When that doesn't work there is
    /// no new one this time, and the save itself goes on.</summary>
    private static void KeepAsBackup(string full)
    {
        var copy = BackupPathOf(full) + ".tmp";
        try
        {
            if (!File.Exists(full)) return;
            File.Copy(full, copy, overwrite: true);
            File.Move(copy, BackupPathOf(full), overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDelete(copy);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void WriteTemp(string temp, byte[] bytes)
    {
        // Unbuffered: a refused write is over then, and isn't tried again while the file is closed.
        using var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 0);
        try
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
        catch (Exception)
        {
            // The disk is full: the part that fitted gives its space back, so a smaller file still does.
            try
            {
                stream.SetLength(0);
            }
            catch (Exception)
            {
            }
            throw;
        }
    }

    /// <summary>Writes <paramref name="path"/> through a flushed temporary file, without keeping what it replaces.</summary>
    private static void WriteFlushed(string path, byte[] bytes)
    {
        var temp = path + ".tmp";
        WriteTemp(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }

    // MARK: What an older version put aside

    /// <summary>The files <see cref="SetAside"/> put beside <paramref name="path"/> that weren't looked into yet, oldest first.
    /// An older version puts a file aside that has something it doesn't know, and a newer one can read it.</summary>
    public static IReadOnlyList<string> UnreadCopies(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var read = ReadNames(full).ToHashSet(StringComparer.Ordinal);
            return [.. Directory.EnumerateFiles(Path.GetDirectoryName(full)!, $"{Path.GetFileNameWithoutExtension(full)}.broken-*")
                .Where(f => !read.Contains(Path.GetFileName(f))).Order(StringComparer.Ordinal)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>They needn't be looked into again (<c>&lt;name&gt;.copies-read.json</c> keeps their names). They stay where they
    /// are.</summary>
    public static void MarkRead(IReadOnlyList<string> copies, string path)
    {
        if (copies.Count == 0) return;
        try
        {
            var full = Path.GetFullPath(path);
            var names = new System.Text.Json.Nodes.JsonArray([.. ReadNames(full).Union(copies.Select(c => Path.GetFileName(c)!)).Order(StringComparer.Ordinal)
                .Select(n => (System.Text.Json.Nodes.JsonNode?)System.Text.Json.Nodes.JsonValue.Create(n))]);
            WriteFlushed(ReadList(full), System.Text.Encoding.UTF8.GetBytes(names.ToJsonString()));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string ReadList(string full) => Path.Combine(Path.GetDirectoryName(full)!, Path.GetFileNameWithoutExtension(full) + ".copies-read.json");

    private static List<string> ReadNames(string full)
    {
        try
        {
            return File.Exists(ReadList(full)) && System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(ReadList(full))) is System.Text.Json.Nodes.JsonArray list
                ? [.. list.Select(n => n?.ToString()).OfType<string>()] : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return [];
        }
    }

    /// <summary>Moves (or copies) a damaged file to <c>&lt;name&gt;.broken-&lt;yyyyMMdd-HHmmss&gt;.json</c> beside it.
    /// Returns the new path, or null when that failed.</summary>
    public static string? SetAside(string path, bool keepOriginal, DateTimeOffset now)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var folder = Path.GetDirectoryName(full)!;
            var stem = Path.GetFileNameWithoutExtension(full);
            var extension = Path.GetExtension(full) is { Length: > 0 } ext ? ext : ".json";
            var stamp = now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var target = Path.Combine(folder, $"{stem}.broken-{stamp}{extension}");
            for (var n = 2; File.Exists(target); n++) target = Path.Combine(folder, $"{stem}.broken-{stamp}-{n}{extension}");
            if (keepOriginal) File.Copy(full, target);
            else File.Move(full, target);
            return target;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
