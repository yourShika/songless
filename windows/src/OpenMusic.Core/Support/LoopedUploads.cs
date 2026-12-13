using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OpenMusic.Core.Support;

/// <summary>Songs that were uploaded several times over in one file. Some artists do that on SoundCloud until the file is
/// longer than ten minutes: the same two-minute song five times. Songless plays and shows it once. Found by the song's
/// waveform, which then repeats itself exactly, and kept by <see cref="Track.Id"/>. Port:
/// Sources/SonglessLogic/LoopedUploads.swift. Any thread.</summary>
public sealed partial class LoopedUploads
{
    /// <summary>The app's; without a file until the app says where.</summary>
    public static LoopedUploads Shared { get; set; } = new(null);

    /// <summary>Shorter files aren't looked at (s): these uploads are made to pass ten minutes.</summary>
    public const double MinLength = 590;
    /// <summary>A song is at least this long (s); anything shorter that repeats is music made of loops.</summary>
    private const double MinPass = 60;
    /// <summary>How alike the waveform and itself one pass later must be. Passes of one song reach 0.96 and more, other
    /// songs stay below 0.65.</summary>
    private const double Alike = 0.93;
    private const int Cap = 2000;

    private readonly Lock _gate = new();
    private readonly string? _file;
    /// <summary>The length of one pass; 0 for a song that was looked at and plays through.</summary>
    private readonly Dictionary<string, double> _songs = new(StringComparer.Ordinal);
    /// <summary>Found in a Private Session: never written.</summary>
    private readonly HashSet<string> _private = new(StringComparer.Ordinal);

    public LoopedUploads(string? file)
    {
        _file = file;
        try
        {
            if (file is null || !File.Exists(file)) return;
            foreach (var (id, seconds) in JsonSerializer.Deserialize(File.ReadAllBytes(file), LoopedJson.Default.DictionaryStringDouble) ?? [])
                if (double.IsFinite(seconds) && seconds >= 0) _songs[id] = seconds;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
    }

    public Func<bool> IsPrivate { get; set; } = () => false;

    /// <summary>A song turned out to be looped: its id and the length of one pass. On the thread that found it.</summary>
    public event Action<string, double>? Found;

    /// <summary>The length of one pass (s); null for a song that plays through, or that nobody looked at.</summary>
    public double? Pass(string id)
    {
        lock (_gate) return _songs.TryGetValue(id, out var seconds) && seconds > 0 ? seconds : null;
    }

    public bool Knows(string id)
    {
        lock (_gate) return _songs.ContainsKey(id);
    }

    /// <summary>Every looped song known.</summary>
    public IReadOnlyList<(string Id, double Seconds)> All
    {
        get { lock (_gate) return [.. _songs.Where(s => s.Value > 0).Select(s => (s.Key, s.Value))]; }
    }

    /// <param name="pass">The length of one pass; null: the song plays through.</param>
    public void Put(string id, double? pass)
    {
        lock (_gate)
        {
            if (_songs.TryGetValue(id, out var known) && Math.Abs(known - (pass ?? 0)) < 0.01) return;
            if (_songs.Count >= Cap && _songs.Where(s => s.Value <= 0).Select(s => s.Key).FirstOrDefault() is { } plain) _songs.Remove(plain);
            _songs[id] = pass ?? 0;
            if (IsPrivate()) _private.Add(id);
            else Save();
        }
        if (pass is { } seconds) Found?.Invoke(id, seconds);
    }

    /// <summary>Whether a song is worth looking at. Who writes "1 hour" or "loop" in the title means the repeats.</summary>
    public static bool MayLoop(double? length, string? title) => length is >= MinLength and < 3 * 3600 && !Meant().IsMatch(title ?? "");

    [GeneratedRegex(@"\b(loop\w*|repeat\w*|extended|hours?|\d+\s*(h|hrs?|hours?|mins?|minutes?|minuten|minut\w*|stunden?|godzin\w*))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Meant();

    /// <summary>The length of one pass of a song whose file holds it several times; null when the waveform doesn't repeat.</summary>
    /// <param name="samples">The loudness over the whole file, evenly spaced (SoundCloud gives 1800).</param>
    public static double? PassOf(IReadOnlyList<int> samples, double length)
    {
        if (samples.Count < 300 || !double.IsFinite(length) || length < MinLength) return null;
        var mean = samples.Average();
        var s = samples.Select(v => v - mean).ToArray();
        // The shortest pass that fits: four passes also repeat after two.
        for (var passes = (int)Math.Min(30, length / MinPass); passes >= 2; passes--)
            if (Likeness(s, (double)s.Length / passes) >= Alike) return length / passes;
        return null;
    }

    /// <summary>Correlation of the waveform with itself <paramref name="lag"/> samples later.</summary>
    private static double Likeness(double[] s, double lag)
    {
        double both = 0, here = 0, there = 0;
        for (var i = 0; i + lag <= s.Length - 1; i++)
        {
            var at = i + lag;
            var low = (int)at;
            var part = at - low;
            var later = part > 0 ? s[low] * (1 - part) + s[low + 1] * part : s[low];
            both += s[i] * later;
            here += s[i] * s[i];
            there += later * later;
        }
        return here > 0 && there > 0 ? both / Math.Sqrt(here * there) : 0;
    }

    private void Save()
    {
        if (_file is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllBytes(_file + ".tmp", JsonSerializer.SerializeToUtf8Bytes(_songs.Where(s => !_private.Contains(s.Key)).ToDictionary(s => s.Key, s => s.Value), LoopedJson.Default.DictionaryStringDouble));
            File.Move(_file + ".tmp", _file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

[JsonSerializable(typeof(Dictionary<string, double>))]
internal sealed partial class LoopedJson : JsonSerializerContext;
