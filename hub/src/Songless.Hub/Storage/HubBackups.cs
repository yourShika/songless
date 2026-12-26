using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Songless.Hub.Hosting;

namespace Songless.Hub.Storage;

/// <summary>The hub's backups: a zip a day with everything it can't make again. Whoever has one can pass as the hub (its
/// secret and its certificate are in it); it has no password in plain text and no device's token.</summary>
internal sealed class HubBackups(string dataDirectory, string directory, int keep, TimeProvider time, ILogger log)
{
    private const string Prefix = "songless-hub-", Suffix = ".zip", Unfinished = Suffix + ".tmp", TimeFormat = "yyyyMMdd-HHmmss";
    private static readonly TimeSpan Due = TimeSpan.FromHours(24);

    /// <summary>What a backup may hold, and all that is ever read out of one.</summary>
    public static readonly IReadOnlyList<string> Files = [HubStore.StateFile, HubStore.SecretFile, LibraryStore.FileName, TlsCertificates.SelfSignedFile];

    private readonly Lock _gate = new();

    /// <summary>When the newest backup was made; null when there is none.</summary>
    public DateTimeOffset? Newest
    {
        get
        {
            try
            {
                return Made().Select(b => (DateTimeOffset?)b.At).FirstOrDefault();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>None from the last day.</summary>
    public bool IsDue => Newest is not { } newest || time.GetUtcNow() - newest >= Due;

    /// <summary>Whether another hub wrote the data (<see cref="Engine.HubEngine.Build"/>): an older one drops what it doesn't know, a
    /// newer one may change it. Asked before <see cref="HubStore.Open"/>, which writes the file itself.</summary>
    public bool IsFromAnother(string build)
    {
        try
        {
            using var stream = File.OpenRead(Path.Combine(dataDirectory, HubStore.StateFile));
            using var file = JsonDocument.Parse(stream);
            return file.RootElement.ValueKind == JsonValueKind.Object
                   && !(file.RootElement.TryGetProperty("savedBy", out var by) && by.ValueKind == JsonValueKind.String && by.GetString() == build);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return false; // none yet, or HubStore.Open says what is wrong with it
        }
    }

    /// <summary>Makes one and lets the oldest go. Every file of the hub is replaced as a whole, so each copy is whole too.</summary>
    public string Make() => Make(rotate: true);

    private string Make(bool rotate)
    {
        lock (_gate)
        {
            HubStore.CreatePrivateDirectory(directory);
            // One that broke off (the power went, the process was killed).
            foreach (var (left, _) in Named(Unfinished)) File.Delete(left);
            var path = Path.Combine(directory, Prefix + time.GetUtcNow().UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture) + Suffix);
            HubStore.WritePrivateFile(path, stream =>
            {
                using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
                foreach (var name in Files)
                {
                    var file = Path.Combine(dataDirectory, name);
                    if (!File.Exists(file)) continue;
                    using var from = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var to = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                    from.CopyTo(to);
                }
            });
            if (rotate)
                foreach (var (old, _) in Made().Skip(Math.Max(1, keep))) File.Delete(old);
            log.LogInformation("Backed up to {File}", path);
            return path;
        }
    }

    /// <summary>The same, for the hub itself: a failure is logged and changes nothing else.</summary>
    public void TryMake() => Try(() => Make());

    /// <summary>The one before <see cref="HubStore.Open"/>. That may fail, and Docker then starts the hub over and over: so none
    /// is made twice of the same files, and none goes for it. The next daily one lets the oldest go.</summary>
    public void TryMakeBeforeOpening() => Try(() =>
    {
        if (!Named(Suffix).Any(b => HoldsWhatIsHere(b.Path))) Make(rotate: false);
    });

    private void Try(Action make)
    {
        try
        {
            make();
        }
        catch (Exception e) // not only IOException: a file that got too large for its disk is an ArgumentOutOfRangeException
        {
            log.LogError("The backup to {Directory} failed: {Message}", directory, e.Message);
        }
    }

    private bool HoldsWhatIsHere(string backup)
    {
        try
        {
            using var zip = ZipFile.OpenRead(backup);
            return Files.All(name =>
            {
                var file = new FileInfo(Path.Combine(dataDirectory, name));
                if (zip.GetEntry(name) is not { } entry) return !file.Exists;
                if (!file.Exists || file.Length != entry.Length) return false;
                using var here = new BufferedStream(file.OpenRead());
                using var there = new BufferedStream(entry.Open());
                int value;
                while ((value = here.ReadByte()) == there.ReadByte())
                    if (value < 0) return true;
                return false;
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>The backups that count, the newest first. One dated in the future (the clock was wrong) doesn't until its time has
    /// come: it would stay the newest for ever, while the real ones go.</summary>
    private List<(string Path, DateTimeOffset At)> Made()
    {
        var now = time.GetUtcNow();
        return [.. Named(Suffix).Where(b => b.At <= now).OrderByDescending(b => b.At)];
    }

    /// <summary>The files here with a backup's name. Nothing else in the folder is ever touched.</summary>
    private List<(string Path, DateTimeOffset At)> Named(string suffix)
    {
        var named = new List<(string, DateTimeOffset)>();
        if (!Directory.Exists(directory)) return named;
        foreach (var path in Directory.EnumerateFiles(directory, Prefix + "*" + suffix))
        {
            var name = Path.GetFileName(path);
            if (name.StartsWith(Prefix, StringComparison.Ordinal) && name.EndsWith(suffix, StringComparison.Ordinal)
                && DateTimeOffset.TryParseExact(name[Prefix.Length..^suffix.Length], TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
                named.Add((path, at));
        }
        return named;
    }
}
