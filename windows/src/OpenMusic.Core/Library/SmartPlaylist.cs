using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessLogic/SmartPlaylist.swift; both run Fixtures/smart-playlists.json. Smart playlists: a Songless
// playlist that fills itself by rules (collection "rule", hub/PROTOCOL.md 7a). What the rules find, worked out from what
// Songless knows; nothing is asked anywhere.

/// <summary>What a rule looks at. The names in JSON are the members' in camelCase.</summary>
public enum SmartKind
{
    /// <summary>Played at least <see cref="SmartRule.Count"/> times in the last <see cref="SmartRule.Days"/> days
    /// (<see cref="SmartRule.Not"/>: fewer times).</summary>
    Played,
    /// <summary>Not played in the last days (or never).</summary>
    Unheard,
    /// <summary>Played around this day a year (365 days) ago: at most <see cref="SmartRule.Days"/> days before or after it.</summary>
    YearAgo,
    Liked,
    Artist,
    Service,
    /// <summary>Seconds, from … to.</summary>
    Length,
    /// <summary>Beats per minute, from … to. Only songs that were measured.</summary>
    Tempo,
    /// <summary>New to Songless in the last days (<see cref="SmartRule.Not"/>: longer ago).</summary>
    Added,
    Downloaded,
    Title,
    /// <summary>The key on the Camelot wheel, <see cref="SmartRule.Text"/> as "8A" (<see cref="SmartRule.Count"/> 1: and the
    /// keys that go with it). Only songs that were measured (<see cref="SongTraits"/>).</summary>
    Key,
    /// <summary>Energy 0…100 (<see cref="SongTraits.Energy"/>), from … to. Only songs that were measured.</summary>
    Energy,
}

public enum SmartOrder
{
    MostPlayed,
    Newest,
    /// <summary>The song not heard the longest first.</summary>
    LongestUnheard,
    /// <summary>Mixed up anew each day, and the same all day on every device.</summary>
    Random,
    Tempo,
}

public sealed record SmartRule
{
    /// <summary>A <see cref="SmartKind"/>'s name, or one of a later version of Songless.</summary>
    public required string Kind { get; init; }
    [JsonConverter(typeof(WholeDays))] public int? Days { get; init; }
    [JsonConverter(typeof(WholeCount))] public int? Count { get; init; }
    [JsonConverter(typeof(TextOrNull))] public string? Text { get; init; }
    [JsonConverter(typeof(SharedNumber))] public double? From { get; init; }
    [JsonConverter(typeof(SharedNumber))] public double? To { get; init; }
    /// <summary>The opposite.</summary>
    [JsonConverter(typeof(YesNo))] public bool? Not { get; init; }

    public static SmartRule Of(SmartKind kind) => new() { Kind = kind.Name() };

    [JsonIgnore] public SmartKind? Known => SmartNames.Kind(Kind);

    /// <summary>Filled in so far that it says something. The others are left out.</summary>
    [JsonIgnore]
    public bool IsComplete => Known switch
    {
        SmartKind.Unheard or SmartKind.Added or SmartKind.YearAgo => Days > 0,
        SmartKind.Artist or SmartKind.Service or SmartKind.Title => !string.IsNullOrWhiteSpace(Text),
        SmartKind.Length or SmartKind.Tempo or SmartKind.Energy => From is not null || To is not null,
        SmartKind.Key => SongTraits.KeyOfCamelot(Text) is not null,
        SmartKind.Played or SmartKind.Liked or SmartKind.Downloaded => true,
        _ => false,
    };
}

/// <summary>The rules of one smart playlist, as the hub and the backup carry them. The id is the playlist's.</summary>
public sealed record SmartRules : IJsonOnDeserialized
{
    /// <summary>Every rule has to fit, or any one of them.</summary>
    public bool All { get; init; } = true;
    public required IReadOnlyList<SmartRule> Rules { get; init; }
    /// <summary>A <see cref="SmartOrder"/>'s name, or one of a later version.</summary>
    public string Order { get; init; } = "mostPlayed";
    /// <summary>At most so many songs, or minutes (<see cref="Unit"/>). Null: <see cref="SmartPlaylist.MostSongs"/>
    /// songs.</summary>
    [JsonConverter(typeof(WholeCount))] public int? Limit { get; init; }
    /// <summary>"minutes", else songs.</summary>
    public string? Unit { get; init; }
    /// <summary>Songs the listener took out: they don't come back.</summary>
    [JsonConverter(typeof(IdsOrNull))] public IReadOnlyList<string>? Without { get; init; }
    /// <summary>When the songs were last found, Unix ms: whoever wrote that keeps the playlist up to date in the
    /// background.</summary>
    [JsonConverter(typeof(SharedTimeOrNull))] public long? Filled { get; init; }

    public static SmartRules Of(SmartOrder order, int? limit, params SmartRule[] rules) => new() { Rules = rules, Order = order.Name(), Limit = limit };

    /// <summary>The collection; its ids are the playlists'.</summary>
    [JsonIgnore] public static SharedSpec<SmartRules> Shared { get; } = new("rule", PlaylistRecordsJson.Default.SmartRules, Cap: 500, WhenFull.Refuse);

    [JsonIgnore] public bool IsInMinutes => Unit == "minutes";

    /// <summary>What is on this device decides what is in it: keeping it downloaded would change it, again and again.</summary>
    [JsonIgnore] public bool AsksForDownloads => Rules.Any(r => r.Known is SmartKind.Downloaded);
    [JsonIgnore] public SmartOrder? KnownOrder => SmartNames.Order(Order);

    /// <summary>False: a later version of Songless wrote rules this one doesn't know. The songs stay as that one found
    /// them.</summary>
    [JsonIgnore] public bool IsUnderstood => KnownOrder is not null && Rules.All(r => r.Known is not null);

    /// <summary>Whether <paramref name="other"/> finds the same songs: the same rules, whenever they were filled.</summary>
    public bool AsksTheSame(SmartRules other) =>
        (this with { Rules = [], Without = null, Filled = null }).Equals(other with { Rules = [], Without = null, Filled = null }) && Same(other);

    private bool Same(SmartRules other) => Rules.SequenceEqual(other.Rules) && (Without ?? []).SequenceEqual(other.Without ?? []);

    public bool Equals(SmartRules? other) =>
        other is not null && All == other.All && Order == other.Order && Limit == other.Limit && Unit == other.Unit && Filled == other.Filled && Same(other);

    public override int GetHashCode() => HashCode.Combine(All, Order, Limit, Unit, Filled, Rules.Count);

    /// <summary>A list with something else than rules in it isn't one (as the iPhone reads it).</summary>
    void IJsonOnDeserialized.OnDeserialized()
    {
        if (Rules.Any(r => r is null)) throw new JsonException("a rule that isn't one");
    }

    /// <summary>Songs taken out by hand stay out, at most so many (the first ones are forgotten).</summary>
    public const int MostLeftOut = 1000;

    public SmartRules LeaveOut(IEnumerable<string> ids)
    {
        var list = (Without ?? []).Concat(ids).Distinct().ToList();
        return this with { Without = list.Count == 0 ? null : [.. list.TakeLast(MostLeftOut)] };
    }

    /// <summary>Undo of <see cref="LeaveOut"/>.</summary>
    public SmartRules TakeBack(IEnumerable<string> ids)
    {
        var list = (Without ?? []).Except(ids).ToList();
        return this with { Without = list.Count == 0 ? null : list };
    }
}

public static class SmartNames
{
    private static readonly Dictionary<string, SmartKind> Kinds = Enum.GetValues<SmartKind>().ToDictionary(Name, StringComparer.Ordinal);
    private static readonly Dictionary<string, SmartOrder> Orders = Enum.GetValues<SmartOrder>().ToDictionary(Name, StringComparer.Ordinal);

    public static string Name(this SmartKind kind) => Camel(kind.ToString());
    public static string Name(this SmartOrder order) => Camel(order.ToString());
    public static SmartKind? Kind(string name) => Kinds.TryGetValue(name, out var kind) ? kind : null;
    public static SmartOrder? Order(string name) => Orders.TryGetValue(name, out var order) ? order : null;
    private static string Camel(string name) => char.ToLowerInvariant(name[0]) + name[1..];
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(SmartRules))]
[JsonSerializable(typeof(PlaylistLink))]
[JsonSerializable(typeof(SongDates))]
internal sealed partial class PlaylistRecordsJson : JsonSerializerContext;

/// <summary>A whole number from another app or an edited backup, kept within what can be counted with.</summary>
internal class WholeNumber(int most) : JsonConverter<int?>
{
    private readonly SharedNumber _number = new();

    public override int? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        _number.Read(ref reader, typeof(double?), options) is { } value ? (int)Math.Clamp(value, 0, most) : null;

    public override void Write(Utf8JsonWriter writer, int? value, JsonSerializerOptions options)
    {
        if (value is { } number) writer.WriteNumberValue(number);
        else writer.WriteNullValue();
    }
}

internal sealed class WholeDays() : WholeNumber(36_500);
internal sealed class WholeCount() : WholeNumber(1_000_000);

/// <summary>Something else than a text counts as none.</summary>
internal sealed class TextOrNull : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String) return reader.GetString();
        reader.Skip();
        return null;
    }

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}

/// <summary>A list of texts; anything else counts as none, also with one entry that isn't a text.</summary>
internal sealed class IdsOrNull : JsonConverter<IReadOnlyList<string>?>
{
    public override IReadOnlyList<string>? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            reader.Skip();
            return null;
        }
        var ids = new List<string>();
        var isWhole = true;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType == JsonTokenType.String) ids.Add(reader.GetString()!);
            else
            {
                isWhole = false;
                reader.Skip();
            }
        }
        return isWhole ? ids : null;
    }

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<string>? value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var id in value ?? []) writer.WriteStringValue(id);
        writer.WriteEndArray();
    }
}

internal sealed class YesNo : JsonConverter<bool?>
{
    public override bool? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType is JsonTokenType.True or JsonTokenType.False) return reader.GetBoolean();
        reader.Skip();
        return null;
    }

    public override void Write(Utf8JsonWriter writer, bool? value, JsonSerializerOptions options)
    {
        if (value is { } yes) writer.WriteBooleanValue(yes);
        else writer.WriteNullValue();
    }
}

/// <summary>What Songless knows about one song, for the rules.</summary>
/// <param name="Plays">When it played, Unix seconds, oldest first.</param>
/// <param name="Added">When it was new to Songless (Unix seconds), when that is known.</param>
/// <param name="Bpm">Its tempo, once measured.</param>
/// <param name="Key">Its key and energy, once measured (<see cref="SongTraits"/>).</param>
public sealed record SmartSong(Track Track, IReadOnlyList<long> Plays, bool IsLiked = false, bool IsDownloaded = false, long? Added = null, double? Bpm = null,
    int? Key = null, double? Energy = null);

/// <summary>Every song the rules choose from. Built once (it compares all songs), then asked as often as the rules
/// change. Immutable: any thread.</summary>
public sealed class SmartPool
{
    /// <summary>One recording: what is known about it from all its copies, and the copies.</summary>
    internal sealed record Entry(SmartSong Facts, IReadOnlyList<Copy> Copies);

    /// <param name="Worth">Which copy is taken when the rules leave the choice: a downloaded one, a liked one, the one played
    /// most.</param>
    internal sealed record Copy(Track Track, string Id, int Worth, string Title, IReadOnlyList<string> Artists);

    internal IReadOnlyList<Entry> Entries { get; }
    public int Count => Entries.Count;

    /// <summary>Every artist there is a song of, the one with the most songs first.</summary>
    public IReadOnlyList<string> Artists => [.. Entries.SelectMany(e => e.Facts.Track.Artists.Select(a => a.Name)).Where(n => n.Length > 0)
        .CountBy(n => n).OrderByDescending(n => n.Value).ThenBy(n => n.Key, StringComparer.Ordinal).Select(n => n.Key)];

    public SmartPool(IEnumerable<SmartSong> songs)
    {
        var playable = songs.Where(s => s.Track.IsPlayable && !s.Track.IsNameOnly).ToList();
        Entries = [.. SameSongs.Recordings([.. playable.Select(s => s.Track)]).Select(places => Make([.. places.Select(p => playable[p])]))];
    }

    private static Entry Make(List<SmartSong> same)
    {
        var facts = same.Count == 1 ? same[0] : same[0] with
        {
            Plays = [.. same.SelectMany(s => s.Plays).Order()],
            IsLiked = same.Any(s => s.IsLiked),
            IsDownloaded = same.Any(s => s.IsDownloaded),
            Added = same.Min(s => s.Added),
            Bpm = same.Select(s => s.Bpm).FirstOrDefault(b => b is not null),
            Key = same.Select(s => s.Key).FirstOrDefault(k => k is not null),
            Energy = same.Select(s => s.Energy).FirstOrDefault(e => e is not null),
        };
        return new Entry(facts, [.. same.DistinctBy(s => s.Track.Id).Select(s => new Copy(s.Track, s.Track.Id,
            (s.IsDownloaded ? 2_000_000 : 0) + (s.IsLiked ? 1_000_000 : 0) + Math.Min(999_999, s.Plays.Count),
            SmartPlaylist.Fold(s.Track.Title), [.. s.Track.Artists.Select(a => SmartPlaylist.Fold(a.Name))]))]);
    }
}

public static class SmartPlaylist
{
    /// <summary>More than that a playlist that fills itself doesn't hold.</summary>
    public const int MostSongs = 1000;

    /// <summary>The songs the rules find, in their order.</summary>
    /// <param name="now">Unix seconds.</param>
    /// <param name="day"><see cref="Day"/>, for the random order.</param>
    /// <param name="seed">The playlist's id, so that two playlists aren't mixed alike.</param>
    public static IReadOnlyList<Track> Find(SmartRules rules, SmartPool pool, long now, string day, string seed)
    {
        var asked = rules.Rules.Where(r => r.IsComplete).Select(r => new Asked(r, now)).ToList();
        if (!rules.IsUnderstood || asked.Count == 0) return [];
        var without = (rules.Without ?? []).ToHashSet(StringComparer.Ordinal);
        // Most Played counts the plays the rules are about: "in the last 30 days" lists that month's favorites.
        int? Days(SmartKind kind) => rules.Rules.Where(r => r.Known == kind && r.Not != true && r.Days > 0).Min(r => r.Days);
        var since = Days(SmartKind.Played) is { } d ? now - d * 86_400L : (long?)null;
        var then = since is null && Days(SmartKind.YearAgo) is { } around ? YearAgo(around, now) : ((long, long)?)null;

        var found = new List<Found>();
        foreach (var entry in pool.Entries)
        {
            // The song was taken out, not one copy of it.
            if (without.Count > 0 && entry.Copies.Any(c => without.Contains(c.Id))) continue;
            SmartPool.Copy? best = null;
            foreach (var copy in entry.Copies)
            {
                if (best is not null && copy.Worth <= best.Worth) continue;
                if (rules.All ? asked.TrueForAll(a => a.Fits(copy, entry.Facts)) : asked.Exists(a => a.Fits(copy, entry.Facts))) best = copy;
            }
            if (best is not null) found.Add(new Found(best, entry.Facts, then is { } time ? Plays(entry.Facts.Plays, time) : Plays(entry.Facts.Plays, since)));
        }
        return Cut(Sorted(found, rules.KnownOrder!.Value, $"{day}|{seed}|").Select(f => f.Copy.Track), rules);
    }

    private sealed record Found(SmartPool.Copy Copy, SmartSong Facts, int Plays)
    {
        public long LastPlay => Facts.Plays is [.., var last] ? last : long.MinValue;
    }

    private static IEnumerable<Found> Sorted(List<Found> found, SmartOrder order, string seed) => order switch
    {
        SmartOrder.MostPlayed => found.OrderByDescending(f => f.Plays).ThenByDescending(f => f.LastPlay).ThenBy(f => f.Copy.Id, StringComparer.Ordinal),
        SmartOrder.Newest => found.OrderByDescending(f => f.Facts.Added ?? long.MinValue).ThenByDescending(f => f.LastPlay).ThenBy(f => f.Copy.Id, StringComparer.Ordinal),
        SmartOrder.LongestUnheard => found.OrderBy(f => f.LastPlay).ThenBy(f => f.Copy.Id, StringComparer.Ordinal),
        SmartOrder.Random => found.OrderBy(f => Hash(seed + f.Copy.Id)).ThenBy(f => f.Copy.Id, StringComparer.Ordinal),
        _ => found.OrderBy(f => f.Facts.Bpm ?? double.PositiveInfinity).ThenBy(f => f.Copy.Id, StringComparer.Ordinal),
    };

    /// <summary>As many as the limit lets in. A song of unknown length counts three minutes.</summary>
    private static List<Track> Cut(IEnumerable<Track> tracks, SmartRules rules)
    {
        if (rules.Limit is not > 0) return [.. tracks.Take(MostSongs)];
        if (!rules.IsInMinutes) return [.. tracks.Take(Math.Min(rules.Limit.Value, MostSongs))];
        var left = rules.Limit.Value * 60.0;
        var kept = new List<Track>();
        foreach (var track in tracks.Take(MostSongs))
        {
            left -= track.Duration is > 0 and var length ? length : 180;
            if (left < 0 && kept.Count > 0) break;
            kept.Add(track);
        }
        return kept;
    }

    /// <summary>How many plays since then; <paramref name="plays"/> oldest first.</summary>
    internal static int Plays(IReadOnlyList<long> plays, long? since)
    {
        if (since is not { } start) return plays.Count;
        var (low, high) = (0, plays.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (plays[middle] < start) low = middle + 1;
            else high = middle;
        }
        return plays.Count - low;
    }

    /// <summary>How many plays in that time; <paramref name="plays"/> oldest first.</summary>
    private static int Plays(IReadOnlyList<long> plays, (long From, long To) time) => Plays(plays, time.From) - Plays(plays, time.To + 1);

    /// <summary>The time around this moment a year ago, so many days before and after it.</summary>
    private static (long From, long To) YearAgo(int days, long now) => (now - (365L + days) * 86_400, now - (365L - days) * 86_400);

    /// <summary>The listener's day, "2026-12-12".</summary>
    public static string Day(DateTimeOffset local) => local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>FNV-1a over the UTF-8 bytes, mixed once more so that ids which differ only at their end don't follow each
    /// other.</summary>
    internal static ulong Hash(string text)
    {
        var h = 0xcbf2_9ce4_8422_2325UL;
        foreach (var b in Encoding.UTF8.GetBytes(text)) h = unchecked((h ^ b) * 0x100_0000_01b3UL);
        h ^= h >> 33;
        h = unchecked(h * 0xff51_afd7_ed55_8ccdUL);
        return h ^ (h >> 33);
    }

    internal static string Fold(string text) => SongMatching.Fold(text).Trim();

    /// <summary>A complete rule, ready to be asked for thousands of songs.</summary>
    private sealed class Asked(SmartRule rule, long now)
    {
        private readonly SmartKind _kind = rule.Known!.Value;
        private readonly string _text = rule.Known == SmartKind.Service ? rule.Text ?? "" : Fold(rule.Text ?? "");
        private readonly long? _since = rule.Days is > 0 and var days ? now - days * 86_400L : null;

        public bool Fits(SmartPool.Copy copy, SmartSong facts)
        {
            bool yes;
            switch (_kind)
            {
                case SmartKind.Played: yes = Plays(facts.Plays, _since) >= Math.Max(1, rule.Count ?? 1); break;
                case SmartKind.Unheard: return Plays(facts.Plays, _since) == 0;
                case SmartKind.YearAgo: yes = Plays(facts.Plays, YearAgo(rule.Days ?? 0, now)) > 0; break;
                case SmartKind.Liked: yes = facts.IsLiked; break;
                case SmartKind.Downloaded: yes = facts.IsDownloaded; break;
                case SmartKind.Service: yes = copy.Track.Provider.RawValue() == _text; break;
                case SmartKind.Artist: yes = copy.Artists.Any(a => a.Contains(_text, StringComparison.Ordinal)); break;
                case SmartKind.Title: yes = copy.Title.Contains(_text, StringComparison.Ordinal); break;
                case SmartKind.Length: return copy.Track.Duration is > 0 and var length && IsInside(length);
                case SmartKind.Tempo: return facts.Bpm is { } bpm && IsInside(bpm);
                case SmartKind.Energy: return facts.Energy is { } energy && IsInside(energy);
                case SmartKind.Key:
                    if (facts.Key is not { } key || SongTraits.KeyOfCamelot(rule.Text) is not { } wanted) return false;
                    yes = rule.Count == 1 ? SongTraits.Fits(wanted, key) : wanted == key;
                    break;
                default:
                    if (facts.Added is not { } added || _since is not { } since) return false;
                    yes = added >= since;
                    break;
            }
            return yes != (rule.Not == true);
        }

        private bool IsInside(double value) => value >= (rule.From ?? double.NegativeInfinity) && value <= (rule.To ?? double.PositiveInfinity);
    }
}
