using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

/// <summary>
/// Songs that couldn't be saved because of the song itself (no copy, removed, age-restricted). What downloads of its own
/// accord (Download Liked Songs, Keep Downloaded, Smart Downloads) leaves them alone for a day, then three days, then a week
/// each time: asked for again at every start, a few dozen of them used up what YouTube answers in ten minutes. A download the
/// listener asks for never waits. The iPhone's DownloadRests.swift, with the same cases in <c>download-rests.json</c>.
/// Not thread-safe.
/// </summary>
public sealed partial class DownloadRests
{
    /// <summary>How long a song rests after its first, second and every further failure, in seconds.</summary>
    public static readonly double[] Steps = [86_400, 3 * 86_400, 7 * 86_400];
    /// <summary>How long after its rest a song's failures still count.</summary>
    public const double Remembered = 30 * 86_400;

    public sealed class Rest
    {
        /// <summary>Failures in a row.</summary>
        [JsonPropertyName("times")] public int Times { get; set; }
        /// <summary>Unix seconds.</summary>
        [JsonPropertyName("until")] public double Until { get; set; }
        /// <summary>What was said about the song.</summary>
        [JsonPropertyName("why"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Why { get; set; }

        internal double Length => Steps[Math.Clamp(Times, 1, Steps.Length) - 1];
    }

    /// <summary>By <see cref="Key"/>.</summary>
    [JsonPropertyName("songs")] public Dictionary<string, Rest> Songs { get; set; } = [];

    /// <summary>A song with the copy the listener chose for it: another choice is another try, so it doesn't rest.</summary>
    public static string Key(string song, string? version) => version is null ? song : song + "|" + version;

    /// <summary>The song of a <see cref="Key"/>.</summary>
    public static string SongOf(string key) => key.IndexOf('|') is >= 0 and var at ? key[..at] : key;

    /// <summary>It can't be saved now; its rest begins, longer than the last one.</summary>
    public void Failed(string song, string? version, string? why, double now)
    {
        foreach (var old in Songs.Where(s => s.Value.Until + Remembered < now).Select(s => s.Key).ToList()) Songs.Remove(old);
        var rest = new Rest { Times = Math.Clamp(Songs.GetValueOrDefault(Key(song, version))?.Times ?? 0, 0, Steps.Length - 1) + 1, Why = why };
        rest.Until = now + rest.Length;
        Songs[Key(song, version)] = rest;
    }

    /// <summary>It was saved, or the listener asked for it: as if it had never failed. Returns whether that changed anything.</summary>
    public bool Forget(string song)
    {
        var gone = Songs.Keys.Where(k => SongOf(k) == song).ToList();
        foreach (var key in gone) Songs.Remove(key);
        return gone.Count > 0;
    }

    /// <summary>Its rest, while it lasts. One further ahead than it can be (the clock was set back) doesn't count.</summary>
    public Rest? Resting(string song, string? version, double now) =>
        Songs.GetValueOrDefault(Key(song, version)) is { } rest && rest.Until > now && rest.Until <= now + rest.Length ? rest : null;

    /// <summary>Whether what a service said about a song that can't be played (<c>ProviderError.unplayable</c>) will still be
    /// so tomorrow. Songless's own reasons will (no copy, only a preview, only in pieces). YouTube's clients' answers
    /// ("IOS: …") only when they refuse the song: the same failure also carries timeouts and servers in trouble. The app's
    /// sentence before them (iPhone) is in its language and doesn't count, or a song would rest in one language only.</summary>
    public static bool IsLasting(string reason)
    {
        if (YouTubeBotCheck.IsBotCheck(reason) || reason.Contains("try again later", StringComparison.OrdinalIgnoreCase)) return false;
        if (ClientsAnswer().Match(reason) is not { Success: true } clients) return true;
        var said = reason[clients.Index..];
        return YouTubeRefusals.From(said) is not null || said.Contains("in your country", StringComparison.Ordinal);
    }

    public static bool IsLasting(Exception error) =>
        error is ProviderException e && (e.Kind == ProviderErrorKind.NotFound || e.Kind == ProviderErrorKind.Unplayable && IsLasting(e.Detail ?? ""));

    [GeneratedRegex(@"(^|[ (])[A-Z][A-Z_]+: ")]
    private static partial Regex ClientsAnswer();

    public static string Encode(DownloadRests rests) => JsonSerializer.Serialize(rests, DownloadRestsJson.Default.DownloadRests);

    /// <summary>Throws <see cref="JsonException"/> when it can't be read.</summary>
    public static DownloadRests Decode(string json)
    {
        var rests = JsonSerializer.Deserialize(json, DownloadRestsJson.Default.DownloadRests) ?? new DownloadRests();
        rests.Songs = new((rests.Songs ?? []).Where(s => s.Value is not null), StringComparer.Ordinal);
        return rests;
    }
}

[JsonSerializable(typeof(DownloadRests))]
internal sealed partial class DownloadRestsJson : JsonSerializerContext;

/// <summary>The <see cref="DownloadRests"/> of this device, in a file beside the downloads: they outlive the app. For the
/// download centers of Windows and Android. One thread.</summary>
public sealed class DownloadRestStore
{
    public const string FileName = "download-rests.json";

    private readonly JsonFileStore<DownloadRests> _file;
    private readonly Func<IReadOnlyDictionary<string, Track>>? _choices;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Action<string>? _log;
    private readonly DownloadRests _rests;
    /// <summary>Songs that count as failed here because they rest, or began to.</summary>
    private readonly HashSet<string> _leftOut = new(StringComparer.Ordinal);

    /// <param name="choices">The copies the listener chose for songs, by the song's id (<see cref="StandInChoices.All"/>).</param>
    public DownloadRestStore(string folder, Func<IReadOnlyDictionary<string, Track>>? choices = null, Func<DateTimeOffset>? clock = null, Action<string>? log = null)
    {
        _file = new JsonFileStore<DownloadRests>(Path.Combine(folder, FileName), bytes => DownloadRests.Decode(Encoding.UTF8.GetString(bytes)));
        _choices = choices;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _log = log;
        DownloadRests? saved = null;
        try { saved = _file.Load(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log?.Invoke($"downloads: couldn't read which songs rest ({e.GetType().Name})"); }
        if (_file.Problem is { } problem) log?.Invoke($"downloads: which songs rest was damaged or couldn't be opened ({(problem.FromBackup ? "the last version counts" : "none do now")})");
        _rests = saved ?? new DownloadRests();
    }

    private double Now => _clock().ToUnixTimeMilliseconds() / 1000.0;

    /// <summary>The copy a song asked for is saved from, when somebody chose one: asked before the download, since the listener
    /// may choose another meanwhile.</summary>
    public string? VersionOf(Track asked) => VersionOf(asked, _choices?.Invoke());

    private static string? VersionOf(Track asked, IReadOnlyDictionary<string, Track>? choices) =>
        DownloadedSong.Parts(asked).Source?.Id ?? choices?.GetValueOrDefault(DownloadStore.SongId(asked))?.Id;

    /// <summary>Of songs a setting asks for, the ones that rest and why, and the ones that rested while the app ran and don't
    /// any more (it is over, or they have another copy now): those are told once, for one more try.</summary>
    public (IReadOnlyList<(Track Song, string Why)> Resting, IReadOnlyList<Track> Over) Look(IEnumerable<Track> asked)
    {
        if (_rests.Songs.Count == 0) return ([], []);
        var known = _rests.Songs.Keys.Select(DownloadRests.SongOf).ToHashSet(StringComparer.Ordinal);
        var songs = asked.Where(t => known.Contains(DownloadStore.SongId(t))).ToList();
        if (songs.Count == 0) return ([], []);
        var (resting, over, choices, now) = (new List<(Track, string)>(), new List<Track>(), _choices?.Invoke(), Now);
        foreach (var song in songs)
        {
            var (id, version) = (DownloadStore.SongId(song), VersionOf(song, choices));
            if (_rests.Resting(id, version, now) is { } rest)
            {
                resting.Add((song, rest.Why ?? ""));
                _leftOut.Add(id);
            }
            else if (_leftOut.Remove(id)) over.Add(song);
        }
        return (resting, over);
    }

    /// <summary>The ids of all songs that rest now.</summary>
    public HashSet<string> RestingIds()
    {
        if (_rests.Songs.Count == 0) return [];
        var (choices, now) = (_choices?.Invoke(), Now);
        return _rests.Songs.Keys.Select(DownloadRests.SongOf).Where(id => _rests.Resting(id, choices?.GetValueOrDefault(id)?.Id, now) is not null)
            .ToHashSet(StringComparer.Ordinal);
    }

    public void Failed(string song, string? version, string why)
    {
        _rests.Failed(song, version, why, Now);
        _leftOut.Add(song);
        Save();
    }

    public void Forget(IEnumerable<string> songs)
    {
        if (_rests.Songs.Count == 0) return;
        var changed = false;
        var known = _rests.Songs.Keys.Select(DownloadRests.SongOf).ToHashSet(StringComparer.Ordinal);
        foreach (var song in songs.Where(known.Contains).ToList())
        {
            _leftOut.Remove(song);
            changed |= _rests.Forget(song);
        }
        if (changed) Save();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file.FilePath)!);
            _file.Save(Encoding.UTF8.GetBytes(DownloadRests.Encode(_rests)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log?.Invoke($"downloads: couldn't save which songs rest ({e.GetType().Name})"); }
    }
}
