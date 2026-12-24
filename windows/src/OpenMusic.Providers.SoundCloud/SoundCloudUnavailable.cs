using System.Text.Json;
using System.Text.Json.Nodes;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.Providers.SoundCloud;

/// <summary>Why SoundCloud can't play a song at all, not a network hiccup (Swift: <c>SoundCloudUnavailable</c>).</summary>
public enum SoundCloudUnavailableReason
{
    /// <summary>Only DRM-encrypted streams (label uploads): SoundCloud's own apps hold the keys.</summary>
    Protected,
    /// <summary>Policy BLOCK: not available in this country.</summary>
    Blocked,
    /// <summary>Gone (the track answers 404), or none of its streams answer.</summary>
    Missing,
}

/// <summary>SoundCloud has no stream of a song for this device. Remembered per track (<see cref="Memory"/>), so the next play
/// goes straight to the song's copy without asking SoundCloud again.</summary>
public sealed class SoundCloudUnavailable(SoundCloudUnavailableReason reason) : Exception(Describe(reason)), IFinalLoadFailure
{
    public SoundCloudUnavailableReason Reason { get; } = reason;

    /// <summary>What the listener reads when no copy was found either.</summary>
    public string NoCopyMessage => Reason switch
    {
        SoundCloudUnavailableReason.Protected => "Protected on SoundCloud, no copy found elsewhere.",
        SoundCloudUnavailableReason.Blocked => "Not available on SoundCloud in your country, no copy found elsewhere.",
        _ => "SoundCloud can't play this song, no copy found elsewhere.",
    };

    private static string Describe(SoundCloudUnavailableReason reason) => reason switch
    {
        SoundCloudUnavailableReason.Protected => "Protected on SoundCloud.",
        SoundCloudUnavailableReason.Blocked => "Not available on SoundCloud in your country.",
        _ => "SoundCloud can't play this song.",
    };

    /// <summary>The songs SoundCloud can't play, by track id, in a JSON file (null path: in memory only). Thread-safe.</summary>
    public sealed class Memory(string? path, Func<DateTimeOffset>? clock = null)
    {
        public const int MaxEntries = 500;
        private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.UtcNow);
        private readonly Lock _lock = new();
        private Dictionary<string, (SoundCloudUnavailableReason Reason, DateTimeOffset Date)>? _entries;

        /// <summary>A week: labels change their minds. A song whose streams didn't answer is asked for again after a day.</summary>
        public static TimeSpan Lifetime(SoundCloudUnavailableReason reason) =>
            TimeSpan.FromDays(reason == SoundCloudUnavailableReason.Missing ? 1 : 7);

        /// <summary>What is known without asking SoundCloud: from an earlier try, or told by the track's listing (only
        /// encrypted streams, policy BLOCK). Null for other services' songs.</summary>
        public SoundCloudUnavailable? Known(Track track)
        {
            if (track.Provider != ProviderId.SoundCloud) return null;
            if (Remembered(track.ProviderID) is { } known) return known;
            if (track.Extra.GetValueOrDefault("protected") == "1") return new(SoundCloudUnavailableReason.Protected);
            return track.Extra.GetValueOrDefault(SCMap.PolicyKey) == "BLOCK" ? new(SoundCloudUnavailableReason.Blocked) : null;
        }

        public SoundCloudUnavailable? Remembered(string trackId)
        {
            lock (_lock)
                return Load().TryGetValue(trackId, out var e) && IsFresh(e) ? new(e.Reason) : null;
        }

        public void Remember(SoundCloudUnavailableReason reason, string trackId)
        {
            lock (_lock)
            {
                var all = Load();
                all[trackId] = (reason, _now());
                if (all.Count > MaxEntries)
                {
                    foreach (var key in all.Where(p => !IsFresh(p.Value)).Select(p => p.Key).ToList()) all.Remove(key);
                    foreach (var key in all.OrderBy(p => p.Value.Date).Take(all.Count - MaxEntries).Select(p => p.Key).ToList()) all.Remove(key);
                }
                Save(all);
            }
        }

        /// <summary>The listener asks for the song: SoundCloud is asked again.</summary>
        public void Forget(string trackId)
        {
            lock (_lock)
            {
                var all = Load();
                if (all.Remove(trackId)) Save(all);
            }
        }

        private bool IsFresh((SoundCloudUnavailableReason Reason, DateTimeOffset Date) e) => _now() - e.Date < Lifetime(e.Reason);

        private Dictionary<string, (SoundCloudUnavailableReason Reason, DateTimeOffset Date)> Load()
        {
            if (_entries is not null) return _entries;
            _entries = new(StringComparer.Ordinal);
            if (path is null || !File.Exists(path)) return _entries;
            try
            {
                if (JsonNode.Parse(File.ReadAllText(path)) is JsonObject root)
                    foreach (var (key, node) in root)
                        if (node is JsonObject o && Enum.TryParse<SoundCloudUnavailableReason>(o["reason"]?.GetValue<string>(), ignoreCase: true, out var reason)
                            && o["date"]?.GetValue<long>() is { } seconds)
                            _entries[key] = (reason, DateTimeOffset.FromUnixTimeSeconds(seconds));
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException or FormatException or ArgumentOutOfRangeException)
            {
            }
            return _entries;
        }

        private void Save(Dictionary<string, (SoundCloudUnavailableReason Reason, DateTimeOffset Date)> all)
        {
            if (path is null) return;
            var root = new JsonObject();
            foreach (var (key, (reason, date)) in all)
                root[key] = new JsonObject { ["reason"] = reason.ToString().ToLowerInvariant(), ["date"] = date.ToUnixTimeSeconds() };
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temp = path + ".tmp";
                File.WriteAllText(temp, root.ToJsonString());
                File.Move(temp, path, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
