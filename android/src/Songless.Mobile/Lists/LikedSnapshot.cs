using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.Lists;

/// <summary>
/// The liked songs of the signed-in services as last read here, so that smart playlists know them without asking (the
/// iPhone's LikedSongsIndex). Library › Liked Songs and the hearts keep it up to date; it is read from the services only
/// when a smart playlist is opened or edited, and then at most once a day. The file is read when it is first needed.
/// </summary>
public sealed class LikedSnapshot
{
    /// <param name="At">When the whole list was read (Unix seconds). 0: only hearts given here are known.</param>
    private sealed record Entry(string Account, long At, List<Track> Songs);

    private readonly AppModel _model;
    private readonly string? _file;
    private Dictionary<string, Entry> _entries = [];
    /// <summary>When reading a service's list failed last: it isn't asked again at every look.</summary>
    private readonly Dictionary<ProviderId, DateTimeOffset> _failed = [];
    private Task? _loading, _reading;
    private Task _writing = Task.CompletedTask;

    public event Action? Changed;

    public LikedSnapshot(AppModel model, string? file)
    {
        (_model, _file) = (model, file);
        model.SessionChanged += () => Changed?.Invoke();
    }

    /// <summary>The services that have liked songs.</summary>
    private IEnumerable<IMusicProvider> Services => _model.LibraryProviders.Where(p => p.Capabilities.HasFlag(ProviderCapabilities.Like));

    private static string Account(IMusicProvider service) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(service.Session.Identity.AccountId ?? "")))[..12];

    private Entry? Of(IMusicProvider service) =>
        _entries.TryGetValue(service.Id.RawValue(), out var entry) && entry.Account == Account(service) ? entry : null;

    // The rest of the class needs the file: LoadedAsync first.

    /// <summary>The liked songs by account, as far as they are known. Without a name while only hearts given here are: the
    /// rest isn't new when it comes.</summary>
    public IEnumerable<(string? List, List<Track> Songs)> Songs =>
        Services.Select(s => (Service: s, Entry: Of(s))).Where(e => e.Entry is not null)
            .Select(e => (e.Entry!.At > 0 ? $"{e.Service.Id.RawValue()}:{e.Entry.Account}" : null, e.Entry.Songs));

    /// <summary>How well the liked songs are known.</summary>
    public SmartLibrary.Liked Known
    {
        get
        {
            var services = Services.ToList();
            var signedIn = services.Select(s => s.Id.RawValue()).ToHashSet(StringComparer.Ordinal);
            return SmartLibrary.LikedKnown([.. services.Select(s => Of(s) is { At: > 0 })], _entries.Where(e => !signedIn.Contains(e.Key) && e.Value.At > 0).Select(e => e.Value.At),
                DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        }
    }

    /// <summary>Services whose list was never read in full.</summary>
    public IReadOnlyList<ProviderId> Unread => [.. Services.Where(s => Of(s) is not { At: > 0 }).Select(s => s.Id)];

    /// <summary>Some list was never read, or not for a day, and can be.</summary>
    public bool IsStale => Missing.Count > 0;

    private List<IMusicProvider> Missing
    {
        get
        {
            var now = DateTimeOffset.UtcNow;
            return [.. Services.Where(s => (Of(s)?.At ?? 0) <= now.AddDays(-1).ToUnixTimeSeconds()
                && !(_failed.TryGetValue(s.Id, out var at) && now - at < TimeSpan.FromMinutes(10)) && !(s.Id == ProviderId.YouTubeMusic && YouTubeBotCheck.IsPaused))];
        }
    }

    /// <summary>Reads what was never read, or not for a day. What can't be read stays as it was.</summary>
    public async Task ReadAsync()
    {
        await _model.ReadyAsync();
        await LoadedAsync();
        if (_reading is null && Missing is { Count: > 0 } missing) _reading = Read(missing);
        if (_reading is { } reading) await reading;

        async Task Read(List<IMusicProvider> missing)
        {
            await Task.Yield();
            foreach (var service in missing)
            {
                try
                {
                    var identity = service.Session.Identity;
                    var songs = await _model.WholeLikedSongsAsync(service);
                    if (service.Session.Identity == identity) await TakeAsync(service.Id, songs);
                }
                catch (Exception e)
                {
                    _failed[service.Id] = DateTimeOffset.UtcNow;
                    Log.Info($"smart playlists: liked songs on {service.Id.DisplayName()}: {e.GetType().Name}");
                }
            }
            _reading = null;
        }
    }

    /// <summary>A service's whole Liked Songs, as they were loaded just now.</summary>
    public async Task TakeAsync(ProviderId service, IReadOnlyList<Track> songs)
    {
        await LoadedAsync();
        _failed.Remove(service);
        _entries[service.RawValue()] = new Entry(Account(_model.Provider(service)!), DateTimeOffset.UtcNow.ToUnixTimeSeconds(), [.. songs]);
        Save();
        Changed?.Invoke();
    }

    /// <summary>One song was liked here, or not anymore.</summary>
    public async Task NoteAsync(Track track, bool liked)
    {
        var key = track.Provider.RawValue();
        var account = Account(_model.Provider(track.Provider)!);
        await LoadedAsync();
        // A heart counts before the list was ever read.
        if (!_entries.TryGetValue(key, out var entry) || entry.Account != account) entry = new Entry(account, 0, []);
        if (entry.Songs.Any(t => t.Id == track.Id) == liked) return;
        _entries[key] = entry with { Songs = liked ? [track, .. entry.Songs] : [.. entry.Songs.Where(t => t.Id != track.Id)] };
        Save();
        Changed?.Invoke();
    }

    /// <summary>The file was read: in the background, when something first needs it.</summary>
    public Task LoadedAsync()
    {
        return _loading ??= Load();
        async Task Load()
        {
            if (_file is { } file) _entries = await Task.Run(() => ReadFile(file));
        }
    }

    private static Dictionary<string, Entry> ReadFile(string file)
    {
        var entries = new Dictionary<string, Entry>();
        try
        {
            if (!File.Exists(file)) return entries;
            using var stream = File.OpenRead(file);
            using var all = JsonDocument.Parse(stream);
            foreach (var service in all.RootElement.EnumerateObject())
                if (service.Value.TryGetProperty("songs", out var songs) && songs.Deserialize(OpenMusicJsonContext.Default.ListTrack) is { } tracks)
                    entries[service.Name] = new Entry(service.Value.TryGetProperty("account", out var account) ? account.GetString() ?? "" : "",
                        service.Value.TryGetProperty("at", out var at) ? at.GetInt64() : 0, tracks);
            return entries;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or IOException or UnauthorizedAccessException)
        {
            Log.Info($"couldn't read {Path.GetFileName(file)}: {e.GetType().Name}");
            return [];
        }
    }

    private void Save()
    {
        if (_file is not { } file) return;
        var entries = _entries.ToDictionary();
        _writing = _writing.ContinueWith(_ =>
        {
            var all = new System.Text.Json.Nodes.JsonObject();
            foreach (var (key, entry) in entries)
                all[key] = new System.Text.Json.Nodes.JsonObject
                {
                    ["account"] = entry.Account, ["at"] = entry.At, ["songs"] = JsonSerializer.SerializeToNode(entry.Songs, OpenMusicJsonContext.Default.ListTrack),
                };
            SmallFile.Write(file, all.ToJsonString());
        }, TaskScheduler.Default);
    }
}

/// <summary>A small file of this phone's that can be made again: written whole, in the background.</summary>
internal static class SmallFile
{
    public static string? Read(string? path)
    {
        try
        {
            return path is not null && File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Info($"couldn't read {Path.GetFileName(path)}: {e.GetType().Name}");
            return null;
        }
    }

    /// <summary>Times by playlist; a damaged file has none.</summary>
    public static Dictionary<string, long> Times(string? path)
    {
        try
        {
            return Read(path) is { } json ? JsonSerializer.Deserialize(json, ListsJson.Default.DictionaryStringInt64) ?? [] : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static string Text(Dictionary<string, long> times) => JsonSerializer.Serialize(times, ListsJson.Default.DictionaryStringInt64);

    public static void Write(string path, string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".new", text);
            File.Move(path + ".new", path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Info($"couldn't write {Path.GetFileName(path)}: {e.GetType().Name}");
        }
    }
}

[JsonSerializable(typeof(Dictionary<string, long>))]
internal sealed partial class ListsJson : JsonSerializerContext;
