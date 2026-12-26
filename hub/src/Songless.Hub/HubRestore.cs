using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Songless.Hub.Protocol;
using Songless.Hub.Storage;

namespace Songless.Hub;

/// <summary>
/// Puts a backup back while the hub is stopped: to undo what somebody did to the library, or onto a new machine. It never
/// brings a device back: everyone removed since the backup would have a valid token again.
/// </summary>
public static class HubRestore
{
    /// <param name="Everything">Also the account, the hub's secret and its certificate, not only the library. Then every device
    /// signs in again.</param>
    /// <param name="Replaced">Where the files it replaced are now; null when there were none.</param>
    /// <param name="Skipped">How many records of the backup's library were left out, because no device could get them.</param>
    public sealed record Result(bool Everything, string? Replaced, int Skipped = 0);

    /// <param name="all">Everything, also where a hub is already.</param>
    /// <exception cref="HubDataException">It can't be done. Nothing was changed.</exception>
    /// <exception cref="HubFolderInUseException">A hub runs on the folder. Nothing was changed.</exception>
    public static Result Run(string dataDirectory, string backup, bool all, TimeProvider? time = null)
    {
        var data = Path.GetFullPath(dataDirectory);
        backup = Path.GetFullPath(backup);
        if (!File.Exists(backup)) throw new HubDataException(backup, $"there is no backup {backup}");
        using var held = DataFolderLock.Take(data);
        var state = Path.Combine(data, HubStore.StateFile);
        var here = File.Exists(state);
        if (here && !all && ReadState(() => File.OpenRead(state)) is null)
            throw new HubDataException(state, $"{state} can't be read, so there is no hub to put only the library back into. With --all everything comes from the backup.");
        var everything = all || !here;

        var now = (time ?? TimeProvider.System).GetUtcNow();
        var libraryPath = Path.Combine(data, LibraryStore.FileName);
        // Read before the backup's, so only one library is in memory at a time.
        var redate = File.Exists(libraryPath) ? NewTime(data, now.ToUnixTimeMilliseconds()) : (long?)null;

        var staged = new List<(string Name, string Path)>();
        void Stage(string name, Action<Stream> write)
        {
            var path = Path.Combine(data, name + ".restore");
            staged.Add((name, path));
            HubStore.WritePrivateFile(path, write);
        }
        try
        {
            var (stateFile, library, secret, certificate) = Open(backup);
            if (library is null && !everything) throw Damaged(backup, "it has no library");
            if (everything)
            {
                if (secret is null) throw Damaged(backup, $"{HubStore.SecretFile} is missing or damaged");
                Stage(HubStore.SecretFile, stream => stream.Write(secret));
                // The hub wouldn't start with one it can't open.
                if (certificate is not null && !Hosting.TlsCertificates.CanLoad(certificate, HubStore.DeriveCertificatePassword(HubStore.ParseSecret(Encoding.UTF8.GetString(secret))!)))
                    throw Damaged(backup, $"{Hosting.TlsCertificates.SelfSignedFile} is damaged");
                if (certificate is not null) Stage(Hosting.TlsCertificates.SelfSignedFile, stream => stream.Write(certificate));
            }
            if (library is not null)
            {
                // With another id every device reads everything and sends what is missing (PROTOCOL.md 7a). With the old one it
                // could miss changes, once the numbers have grown past the ones it saw.
                library.Id = Guid.NewGuid().ToString("N");
                if (redate is { } at) library.Records = [.. library.Records.Select(r => Redated(r, at))];
                Stage(LibraryStore.FileName, stream => JsonSerializer.Serialize(stream, library, LibraryJsonContext.Default.LibraryFile));
            }
            if (everything)
            {
                stateFile.Devices = [];
                stateFile.SavedBy = Engine.HubEngine.Build;
                Stage(HubStore.StateFile, stream => JsonSerializer.Serialize(stream, stateFile, StoreJsonContext.Default.HubFile));
            }
            return new Result(everything, Swap(data, staged, everything, now), library?.Skipped ?? 0);
        }
        finally
        {
            foreach (var (_, path) in staged) File.Delete(path);
        }
    }

    /// <summary>The old files go aside, then the new ones take their places, <c>hub.json</c> last.</summary>
    private static string? Swap(string data, List<(string Name, string Path)> staged, bool everything, DateTimeOffset now)
    {
        // A certificate stays only with the secret that opens it, and a log (of a hub that was killed) with its library.
        var going = (everything ? HubBackups.Files : [LibraryStore.FileName]).Append(LibraryStore.LogFile).Where(name => File.Exists(Path.Combine(data, name))).ToList();
        string? aside = null;
        if (going.Count > 0)
        {
            aside = Path.Combine(data, "before-restore-" + now.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
            while (Directory.Exists(aside)) aside += "-2";
            HubStore.CreatePrivateDirectory(aside);
            foreach (var name in going) File.Move(Path.Combine(data, name), Path.Combine(aside, name));
        }
        foreach (var (name, path) in staged) File.Move(path, Path.Combine(data, name), overwrite: true);
        return aside;
    }

    private static (HubFile State, LibraryFile? Library, byte[]? Secret, byte[]? Certificate) Open(string backup)
    {
        try
        {
            using var zip = ZipFile.OpenRead(backup);
            foreach (var entry in zip.Entries)
                if (!HubBackups.Files.Contains(entry.FullName) || zip.Entries.Count(e => e.FullName == entry.FullName) > 1)
                    throw Damaged(backup, "there is something in it that isn't a hub's");
            byte[]? Bytes(string name)
            {
                if (zip.GetEntry(name) is not { } entry) return null;
                if (entry.Length > 1024 * 1024) throw Damaged(backup, $"{name} is too large");
                using var stream = entry.Open();
                using var bytes = new MemoryStream();
                stream.CopyTo(bytes);
                return bytes.ToArray();
            }
            if (zip.GetEntry(HubStore.StateFile) is not { } stateEntry || ReadState(stateEntry.Open) is not { } state) throw Damaged(backup, $"{HubStore.StateFile} is missing or damaged");
            LibraryFile? library = null;
            if (zip.GetEntry(LibraryStore.FileName) is { } libraryEntry)
            {
                using var stream = libraryEntry.Open();
                library = LibraryStore.Read(stream);
            }
            var secret = Bytes(HubStore.SecretFile);
            return (state, library, secret is not null && HubStore.ParseSecret(Encoding.UTF8.GetString(secret)) is not null ? secret : null, Bytes(Hosting.TlsCertificates.SelfSignedFile));
        }
        catch (Exception e) when (e is InvalidDataException or JsonException)
        {
            throw Damaged(backup, e.Message, e);
        }
    }

    private static HubFile? ReadState(Func<Stream> open)
    {
        try
        {
            using var stream = open();
            return JsonSerializer.Deserialize(stream, StoreJsonContext.Default.HubFile) is { HubId.Length: > 0 } state ? state : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static HubDataException Damaged(string backup, string why, Exception? inner = null) =>
        new(backup, $"{backup} isn't a whole backup of a hub: {why}. Nothing was changed.", inner);

    /// <summary>The time the backup's records get, so that they win over everything done since: the devices send that again.
    /// Now, or a second after the latest change here when that is a little ahead.</summary>
    private static long NewTime(string folder, long now)
    {
        var latest = 0L;
        try
        {
            foreach (var record in LibraryStore.ReadWithLog(folder).Records)
            {
                if (record.Collection == LibraryRecords.Plays) continue;
                // One further ahead is from a hub before the limit (LibraryStore.Apply); nothing later than that gets in.
                if (record.UpdatedAt <= now + LibraryStore.MaxAhead) latest = Math.Max(latest, record.UpdatedAt);
                if (record is { Collection: LibraryRecords.Playlists, Data: { } data } && PlaylistDates.Read(JsonElement.Parse(data), PlaylistDates.Updated) is { } updated
                    && updated <= now + LibraryStore.MaxAhead) latest = Math.Max(latest, (long)updated);
            }
        }
        catch (JsonException)
        {
            // Damaged: nothing in it to win over.
        }
        return Math.Max(now / 1000, (latest + 999) / 1000 + 1) * 1000;
    }

    /// <summary>The record as if it had been changed just now. Removals keep their time (a restore deletes nothing on a device),
    /// and a play's is a part of it.</summary>
    private static StoredRecord Redated(StoredRecord record, long at)
    {
        if (record.Deleted || record.Collection == LibraryRecords.Plays) return record;
        if (record is not { Collection: LibraryRecords.Playlists, Data: { } raw }) return record with { UpdatedAt = at };
        var data = JsonElement.Parse(raw);
        if (data.ValueKind != JsonValueKind.Object) return record with { UpdatedAt = at };
        // The devices go by the date inside, and by the version it was made from: without one it would pass for the copy of an
        // app that knows no parts, and be merged.
        var was = PlaylistDates.Read(data, PlaylistDates.Updated) is { } updated ? (long)updated : record.UpdatedAt;
        return StoredRecord.From(record.ToRecord() with { UpdatedAt = at, Data = PlaylistDates.With(data, (PlaylistDates.Updated, at), (PlaylistDates.Base, was)) });
    }
}
