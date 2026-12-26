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
    private const string Prefix = "songless-hub-", Suffix = ".zip", TimeFormat = "yyyyMMdd-HHmmss";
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

    /// <summary>None from the last day. A date in the future (the clock was wrong) doesn't put the next one off for long.</summary>
    public bool IsDue => Newest is not { } newest || (time.GetUtcNow() - newest).Duration() >= Due;

    /// <summary>Whether another hub version wrote the data: an older one drops what it doesn't know, a newer one may change
    /// it. Asked before <see cref="HubStore.Open"/>, which writes the file itself.</summary>
    public bool IsFromAnotherVersion(string version)
    {
        try
        {
            using var stream = File.OpenRead(Path.Combine(dataDirectory, HubStore.StateFile));
            using var file = JsonDocument.Parse(stream);
            return file.RootElement.ValueKind == JsonValueKind.Object
                   && !(file.RootElement.TryGetProperty("savedBy", out var by) && by.ValueKind == JsonValueKind.String && by.GetString() == version);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return false; // none yet, or HubStore.Open says what is wrong with it
        }
    }

    /// <summary>Makes one and lets the oldest go. Every file of the hub is replaced as a whole, so each copy is whole too.</summary>
    public string Make()
    {
        lock (_gate)
        {
            HubStore.CreatePrivateDirectory(directory);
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
            foreach (var (old, _) in Made().Skip(Math.Max(1, keep))) File.Delete(old);
            log.LogInformation("Backed up to {File}", path);
            return path;
        }
    }

    /// <summary>The same, for the hub itself: a failure is logged and changes nothing else.</summary>
    public void TryMake()
    {
        try
        {
            Make();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogError("The backup to {Directory} failed: {Message}", directory, e.Message);
        }
    }

    /// <summary>The backups there are, the newest first. Nothing else in the folder is ever touched.</summary>
    private List<(string Path, DateTimeOffset At)> Made()
    {
        var made = new List<(string, DateTimeOffset)>();
        if (!Directory.Exists(directory)) return made;
        foreach (var path in Directory.EnumerateFiles(directory, Prefix + "*" + Suffix))
        {
            var name = Path.GetFileName(path);
            if (name.StartsWith(Prefix, StringComparison.Ordinal) && name.EndsWith(Suffix, StringComparison.Ordinal)
                && DateTimeOffset.TryParseExact(name[Prefix.Length..^Suffix.Length], TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
                made.Add((path, at));
        }
        return [.. made.OrderByDescending(b => b.Item2)];
    }
}
