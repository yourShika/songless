using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenMusic.Core;

// Port of Sources/SonglessLogic/Flow/FlowPlan.swift: the transition styles, what someone picked, what Flow
// knows about a song, the effects at each moment of a transition and the planner. Same numbers as the iPhone's.

/// <summary>How one song goes into the next (the iPhone's raw values).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TransitionStyle>))]
public enum TransitionStyle
{
    /// <summary>Flow picks the way that suits the two songs (<see cref="FlowRecipe"/>); a plain fade without a beat.
    /// (Echo Out only when picked: unasked, the last beat coming back sounds as if the song got stuck.)</summary>
    [JsonStringEnumMemberName("auto")] Auto,
    /// <summary>Beats matched, the next song's bass held back, then swapped in on a bar: a DJ's mix.</summary>
    [JsonStringEnumMemberName("blend")] Blend,
    /// <summary>The song closes through a falling filter while the next one opens from thin to full.</summary>
    [JsonStringEnumMemberName("filter")] Filter,
    /// <summary>The last beat repeats and fades as an echo while the next song starts on the bar.</summary>
    [JsonStringEnumMemberName("echo")] Echo,
    /// <summary>Straight into the next song on the bar, no overlap.</summary>
    [JsonStringEnumMemberName("cut")] Cut,
    /// <summary>The classic crossfade, volume only.</summary>
    [JsonStringEnumMemberName("fade")] Fade,
}

public static class TransitionStyles
{
    public static readonly TransitionStyle[] All = Enum.GetValues<TransitionStyle>();

    public static string RawValue(this TransitionStyle style) => style switch
    {
        TransitionStyle.Auto => "auto",
        TransitionStyle.Blend => "blend",
        TransitionStyle.Filter => "filter",
        TransitionStyle.Echo => "echo",
        TransitionStyle.Cut => "cut",
        _ => "fade",
    };

    public static TransitionStyle? Parse(string? raw) => raw is null ? null : All.Cast<TransitionStyle?>().FirstOrDefault(s => s!.Value.RawValue() == raw);
}

/// <summary>A number of beats in a saved transition, held within what no song reaches: a number past it (a damaged or edited
/// backup) would overflow where the planner adds to it, or take the other transitions of the file with it.</summary>
public sealed class SavedBeatsConverter : JsonConverter<int>
{
    private const int Farthest = 4096;

    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.Number => (int)Math.Clamp(Math.Round(reader.GetDouble(), MidpointRounding.AwayFromZero), -Farthest, Farthest),
        JsonTokenType.Null => 0,
        _ => throw new JsonException("not a number of beats"),
    };

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}

/// <summary>A place in a song in a saved transition (whole ms): a number from 0 to a day. Anything else is no place, and never
/// costs the rest of the transition.</summary>
public sealed class SavedPlaceConverter : JsonConverter<int?>
{
    public override int? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.GetDouble() is >= 0 and <= 86_400_000 and var ms) return (int)Math.Round(ms, MidpointRounding.AwayFromZero);
        reader.Skip();
        return null;
    }

    public override void Write(Utf8JsonWriter writer, int? value, JsonSerializerOptions options)
    {
        if (value is { } ms) writer.WriteNumberValue(ms);
        else writer.WriteNullValue();
    }
}

/// <summary>The exact length in a saved transition: a whole number of beats a transition can have, else none.</summary>
public sealed class SavedLengthConverter : JsonConverter<int?>
{
    public override int? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.GetDouble() is >= 1 and <= TransitionChoice.MostBeats and var beats && Math.Floor(beats) == beats) return (int)beats;
        reader.Skip();
        return null;
    }

    public override void Write(Utf8JsonWriter writer, int? value, JsonSerializerOptions options)
    {
        if (value is { } beats) writer.WriteNumberValue(beats);
        else writer.WriteNullValue();
    }
}

/// <summary>How fast the next song plays in a saved transition, of its own tempo. Anything a transition can't have is none, and never
/// costs the rest of it.</summary>
public sealed class SavedTempoConverter : JsonConverter<double?>
{
    public override double? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number) return TransitionChoice.Allowed(reader.GetDouble());
        reader.Skip();
        return null;
    }

    public override void Write(Utf8JsonWriter writer, double? value, JsonSerializerOptions options)
    {
        if (value is { } rate) writer.WriteNumberValue(rate);
        else writer.WriteNullValue();
    }
}

/// <summary>Yes only for <c>true</c>: anything else is no, and never costs the rest of the transition.</summary>
public sealed class SavedYesConverter : JsonConverter<bool>
{
    public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.True) return true;
        reader.Skip();
        return false;
    }

    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) => writer.WriteBooleanValue(value);
}

/// <summary>
/// A transition someone picked: its style and how many beats it takes (1 to <see cref="MostBeats"/>, or <see cref="AutomaticBeats"/>:
/// Flow picks the length for each pair of songs, see <see cref="FlowPlanner.AutoBeats"/>), and, from the editor, how far
/// it was moved from where Flow would put it: <see cref="OutShift"/> beats later (negative: earlier) in the song that
/// ends, <see cref="InShift"/> beats later into the song that starts. JSON as the iPhone's: <c>{"style":"blend","beats":16}</c>,
/// the shifts only when not 0 (and 0 when missing); <c>"beats":0</c> is an automatic length (an older app reads it as 4).
/// Before lengths could be automatic the default was Automatic with 16 beats, so that exact shape (style auto, 16 beats,
/// no shifts, no mix) is read as an automatic length; one picked that way on purpose is written with
/// <c>"fixedLength":true</c> so it stays 16, also with a <c>"flow"</c> or a <c>"blend"</c>: an app that doesn't know those
/// two sees the old default.
/// <para>For two songs it may hold places too, in each song's own time: where the first one is left
/// (<see cref="OutAt"/>) and where the next one comes in (<see cref="InAt"/>), instead of the shifts, and the way Flow
/// Classic went there (<see cref="Recipe"/>). Which of them count at the moment: <see cref="TransitionPlaces.Fitted"/>.
/// An app from before them, and before lengths other than 4, 8, 16 and 32, skips them and plays its own transition in the
/// nearest length it knows.</para>
/// <para>For two songs it may also say how fast the next one plays until the transition is over: on this one's beat however
/// far apart they are (<see cref="TempoMatch"/>), or at a tempo of the listener's (<see cref="TempoRate"/>). With neither
/// Flow bends it where the two are near enough (<see cref="FlowPlanner.MaxBend"/>).</para>
/// </summary>
public sealed record TransitionChoice : IJsonOnDeserialized
{
    private int _beats = AutomaticBeats;
    // Read from "fixedLength" and "exactBeats", only until OnDeserialized has used them (so they never tell two choices apart).
    private bool _fixedRead;
    private int? _exactRead;
    private double? _tempoRate;

    [JsonPropertyName("style")] public TransitionStyle Style { get; init; } = TransitionStyle.Auto;
    /// <summary>1 to <see cref="MostBeats"/>; <see cref="AutomaticBeats"/> (0): Flow picks (<see cref="IsAutomaticLength"/>).</summary>
    [JsonIgnore] public int Beats { get => _beats; init => _beats = value; }
    /// <summary>For JSON only (set <see cref="Beats"/> instead; public as <see cref="FixedLength"/> is): the length for an app
    /// that knows only the ones of <see cref="LengthOptions"/>.</summary>
    [JsonPropertyName("beats")] [JsonConverter(typeof(SavedBeatsConverter))]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public int KnownBeats { get => NearestKnown(_beats); init => _beats = value; }
    /// <summary>For JSON only, as <see cref="KnownBeats"/>: the length when it is another one.</summary>
    [JsonPropertyName("exactBeats")] [JsonConverter(typeof(SavedLengthConverter))] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public int? ExactBeats { get => _beats is >= 1 and <= MostBeats && Array.IndexOf(BeatOptions, _beats) < 0 ? _beats : null; init => _exactRead = value; }
    [JsonPropertyName("outShift")] [JsonConverter(typeof(SavedBeatsConverter))] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int OutShift { get; init; }
    [JsonPropertyName("inShift")] [JsonConverter(typeof(SavedBeatsConverter))] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int InShift { get; init; }
    /// <summary>Where the transition begins in the song that ends, its own time in ms (<see cref="FlowPlan.OutStart"/>);
    /// <see cref="OutShift"/> doesn't count then. Null: where Flow puts it.</summary>
    [JsonPropertyName("outAt")] [JsonConverter(typeof(SavedPlaceConverter))] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? OutAt { get; init; }
    /// <summary>Where the song that starts comes in at that moment, its own time in ms (<see cref="FlowPlan.InStart"/>).</summary>
    [JsonPropertyName("inAt")] [JsonConverter(typeof(SavedPlaceConverter))] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? InAt { get; init; }
    /// <summary>Flow Classic's own way for these places, as <see cref="Blend"/> is Flow Experimental's: only with a place, an
    /// automatic style and no mix.</summary>
    [JsonPropertyName("recipe")] [JsonConverter(typeof(LenientNullableEnumConverter<FlowRecipe>))] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public FlowRecipe? Recipe { get; init; }
    /// <summary>The next song always meets this one's beat (counted in halves or doubles where that is nearer), however far it
    /// has to be bent. Without a beat in both it is as if nothing was picked; <see cref="TempoRate"/> doesn't count beside it.</summary>
    [JsonPropertyName("tempoMatch")] [JsonConverter(typeof(SavedYesConverter))] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool TempoMatch { get; init; }
    /// <summary>How fast the next song plays in the transition, of the tempo it plays at otherwise (1: not bent), from
    /// <see cref="LeastRate"/> to <see cref="MostRate"/> and kept to five decimals; anything else is null: not picked.</summary>
    [JsonPropertyName("tempoRate")] [JsonConverter(typeof(SavedTempoConverter))] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TempoRate { get => _tempoRate; init => _tempoRate = value is { } rate ? Allowed(rate) : null; }
    /// <summary>The way of Flow Experimental kept for these songs; null: it picks one. Flow Classic doesn't look at it.</summary>
    [JsonPropertyName("blend")] [JsonConverter(typeof(FlowBlendConverter))] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public FlowBlend? Blend { get; init; }
    /// <summary>The Flow these songs were kept with in the editor, whichever one is on; null: the one in Settings.</summary>
    [JsonPropertyName("flow")] [JsonConverter(typeof(LenientNullableEnumConverter<FlowVersion>))] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public FlowVersion? Version { get; init; }
    /// <summary>Picked part by part in the editor (volume, EQ, filter, effect); null: what the style does.</summary>
    [JsonPropertyName("mix")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public TransitionMix? Mix { get; init; }

    /// <summary>Written (true) only for the old default's shape picked on purpose, which would otherwise read as automatic.
    /// For JSON only (set <see cref="Beats"/> instead). Public on purpose: the app saves its settings through its own
    /// source-generated context (AppSettingsJson in OpenMusic.App), which leaves out members it can't see, and an
    /// internal one would turn a 16 picked on purpose back into an automatic length after a restart.</summary>
    [JsonPropertyName("fixedLength")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool? FixedLength { get => LooksLikeOldDefault ? true : null; init => _fixedRead = value == true; }

    /// <summary><see cref="Beats"/> for "Flow picks the length" (what the plan then takes is its <see cref="FlowPlan.Beats"/>).</summary>
    public const int AutomaticBeats = 0;

    /// <summary>Flow picks how many beats the transition takes, for each pair of songs.</summary>
    [JsonIgnore] public bool IsAutomaticLength => Beats <= 0;

    /// <summary>The longest transition someone can make.</summary>
    public const int MostBeats = 64;

    /// <summary>A place was chosen in one of the songs.</summary>
    [JsonIgnore] public bool HasPlace => OutAt is not null || InAt is not null;

    /// <summary>Moved by beats and without a place: where it lies hangs on the beat that is found.</summary>
    [JsonIgnore] public bool IsCounted => !HasPlace && (OutShift != 0 || InShift != 0);

    /// <summary>The least and the most the next song's tempo may be set to: every match of two songs up to 2.8 times apart lies within,
    /// counted in halves or doubles.</summary>
    public const double LeastRate = 0.70, MostRate = 1.43;

    /// <summary>A tempo for the next song was picked, or that it meets the beat.</summary>
    [JsonIgnore] public bool HasTempo => TempoMatch || TempoRate is not null;

    /// <summary>The rate as it is kept, null for one a transition can't have.</summary>
    internal static double? Allowed(double rate) => rate is >= LeastRate and <= MostRate ? Math.Round(rate * 100_000, MidpointRounding.AwayFromZero) / 100_000 : null;

    /// <summary>What counts of it for more than one pair of songs: places and the next song's tempo are one pair's.</summary>
    public TransitionChoice WithoutPlaces() => HasTempo ? Placeless with { TempoMatch = false, TempoRate = null } : Placeless;

    /// <summary>Only the places gone, and the way kept for them: the two songs are the same.</summary>
    [JsonIgnore] internal TransitionChoice Placeless => HasPlace || Recipe is not null ? this with { OutAt = null, InAt = null, Recipe = null } : this;

    /// <summary>Whether <paramref name="copy"/> is what an older app has of it, and sends on: one from before the next song's tempo
    /// could be picked, or from before places and exact lengths too.</summary>
    internal bool IsLeftBy(TransitionChoice copy) =>
        this != copy && (this with { TempoMatch = false, TempoRate = null } == copy || WithoutPlaces() with { Beats = KnownBeats } == copy);

    /// <summary>What counts of it as Flow's default: no places, and a length Settings offers (any other is automatic).</summary>
    public TransitionChoice AsDefault() => WithoutPlaces() is var choice && Array.IndexOf(LengthOptions, choice.Beats) < 0 ? choice with { Beats = AutomaticBeats } : choice;

    /// <summary>The nearest length every app knows, the shorter one of two.</summary>
    private static int NearestKnown(int beats) => beats <= 0 ? AutomaticBeats : BeatOptions.MinBy(n => Math.Abs((long)n - beats));

    /// <summary>The lengths Flow weighs and every app knows.</summary>
    public static readonly int[] BeatOptions = [4, 8, 16, 32];
    /// <summary>The lengths for a picker: automatic first, then <see cref="BeatOptions"/>.</summary>
    public static readonly int[] LengthOptions = [AutomaticBeats, .. BeatOptions];

    /// <summary>The old default's shape (Automatic, 16 beats, nothing moved or picked part by part) to an app from before
    /// there were two Flows (and places, and other lengths).</summary>
    private bool LooksLikeOldDefault => Style == TransitionStyle.Auto && KnownBeats == 16 && OutShift == 0 && InShift == 0 && Mix is null;
    private bool IsOldDefault => LooksLikeOldDefault && Blend is null && Version is null && !HasPlace && Recipe is null && !HasTempo;

    void IJsonOnDeserialized.OnDeserialized()
    {
        if (Array.IndexOf(LengthOptions, _beats) < 0) _beats = AutomaticBeats;
        // An exact length counts only beside the known one it was written with: an app that doesn't know it may have changed that.
        if (_exactRead is { } exact && NearestKnown(exact) == _beats) _beats = exact;
        // Written before lengths could be automatic: the old default becomes an automatic length.
        else if (IsOldDefault && !_fixedRead) _beats = AutomaticBeats;
        (_fixedRead, _exactRead) = (false, null);
    }
}

/// <summary>What Flow knows about one song: the beat at its start and at its end, where its sound starts, and its length.</summary>
public sealed record FlowInfo
{
    [JsonPropertyName("intro")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public BeatGrid? Intro { get; init; }
    [JsonPropertyName("tail")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public BeatGrid? Tail { get; init; }
    /// <summary>Seconds of silence before the first sound.</summary>
    [JsonPropertyName("lead")] public double Lead { get; init; }
    [JsonPropertyName("length")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? Length { get; init; }
    /// <summary>How loud the measured pieces are, dB above −14 LUFS as the services say it (<see cref="LoudnessMeter"/>):
    /// Sound Check for songs whose service doesn't say (SoundCloud). Null: measured before it was (2026-12-16).</summary>
    [JsonPropertyName("loudness")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? Loudness { get; init; }
    /// <summary>Which analyzer measured it (<see cref="BeatAnalyzer.Version"/>). Null: one before 3 (2026-12-24).</summary>
    [JsonPropertyName("analyzer")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Analyzer { get; init; }
    /// <summary>The beat and the bar as they were first found, where they are found elsewhere now: a transition moved by beats
    /// before places were kept is counted on these (<see cref="FlowTempo.Plan"/>). Null: as <see cref="Intro"/>.</summary>
    [JsonPropertyName("introBefore")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public BeatGrid? IntroBefore { get; init; }
    /// <summary>The same at the end. Null: as <see cref="Tail"/>.</summary>
    [JsonPropertyName("tailBefore")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public BeatGrid? TailBefore { get; init; }
    /// <summary>When someone sings, as far as the song's lyrics say so (the player adds it). Null: not known.</summary>
    [JsonIgnore] public IReadOnlyList<SungLine>? Sung { get; init; }
    /// <summary>The beat around a place chosen in the song (<see cref="FlowAnalyzer.At"/> adds it). Null: none chosen, or
    /// not known there.</summary>
    [JsonIgnore] public BeatGrid? Place { get; init; }

    /// <summary>Measured with bass, notes and bars (since 2026-12-14): an older one still works, with less to go by.</summary>
    [JsonIgnore] public bool IsDetailed => (Intro is null || Intro.Bands is not null) && (Tail is null || Tail.Bands is not null);

    /// <summary>As this version would measure it. An older one is used until the song is measured again, which happens when
    /// its audio is open anyway (<see cref="FlowAnalyzer.Wants"/>). A song without a clear beat has nothing to gain.</summary>
    [JsonIgnore]
    public bool IsCurrent => IsDetailed && (Analyzer >= BeatAnalyzer.Version || Intro?.IsTrusted != true && Tail?.IsTrusted != true);

    /// <summary>The song as it was first measured.</summary>
    [JsonIgnore]
    internal FlowInfo AsBefore => IntroBefore is null && TailBefore is null ? this : this with { Intro = IntroBefore ?? Intro, Tail = TailBefore ?? Tail, IntroBefore = null, TailBefore = null };

    /// <summary>This measurement in place of <paramref name="old"/>: what was counted on the beat then goes on being counted on
    /// it. A rough one (<see cref="IsDetailed"/>) isn't kept, the released apps measured those again too.</summary>
    public FlowInfo Remembering(FlowInfo? old)
    {
        if (old is not { IsDetailed: true }) return this;
        return this with { IntroBefore = Kept(old.IntroBefore ?? old.Intro, Intro, IntroBefore), TailBefore = Kept(old.TailBefore ?? old.Tail, Tail, TailBefore) };

        static BeatGrid? Kept(BeatGrid? first, BeatGrid? now, BeatGrid? own) => first is null ? own : now is not null && first.LiesOn(now) ? null : first;
    }

    /// <summary>How good it is, to pick between two: roughly measured, detailed, or as this version would.</summary>
    [JsonIgnore] internal int Grade => IsCurrent ? 2 : IsDetailed ? 1 : 0;

    /// <summary>What this device measured, or another device's when that is better. Moves by beats go on being counted from the
    /// beat known here.</summary>
    public FlowInfo Or(FlowInfo? other) => other?.Grade > Grade ? other.Remembering(this) : this;

    /// <summary>The tempo to show for the song: its start's, and its end's when that differs by a beat a minute or
    /// more (trusted beats only; null without any).</summary>
    [JsonIgnore]
    public (double Start, double? End)? Tempo
    {
        get
        {
            var intro = Intro is { IsTrusted: true } i ? i.Bpm : (double?)null;
            var tail = Tail is { IsTrusted: true } t ? t.Bpm : (double?)null;
            if (intro is { } a) return (a, tail is { } b && Math.Abs(b - a) >= 1 ? b : null);
            return tail is { } only ? (only, null) : null;
        }
    }
}

/// <summary>From when to when (s, in the song) a line is sung.</summary>
public readonly record struct SungLine(double Start, double End)
{
    /// <summary>The lines of synced lyrics, moved by the listener's offset. How long a line is sung isn't known: until the
    /// next one, at most as long as its text takes. Null without times.</summary>
    public static IReadOnlyList<SungLine>? Of(Lyrics? lyrics, int offsetMs = 0)
    {
        if (lyrics is not { IsSynced: true }) return null;
        var timed = lyrics.Lines.Where(l => l.Time is not null).OrderBy(l => l.Time).ToList();
        var lines = new List<SungLine>(timed.Count);
        for (var i = 0; i < timed.Count; i++)
        {
            var letters = timed[i].Text.Count(char.IsLetter);
            // An empty line or a note sign: nobody sings.
            if (letters == 0) continue;
            var start = timed[i].Time!.Value + offsetMs / 1000.0;
            var end = start + Math.Clamp(0.6 + letters * 0.09, 1, 8);
            if (i + 1 < timed.Count) end = Math.Min(end, timed[i + 1].Time!.Value + offsetMs / 1000.0);
            if (end > start) lines.Add(new SungLine(start, end));
        }
        return lines;
    }
}

/// <summary>Effect settings for one song at one moment of a transition (all neutral = the sound untouched).</summary>
public record struct FlowFX
{
    public FlowFX() { }

    /// <summary>Volume, 0…1 (the player's: it scales the echo too).</summary>
    public float Gain { get; set; } = 1;
    /// <summary>The song itself without its echo, 0…1 (inside the effects: the echo rings on after it).</summary>
    public float Dry { get; set; } = 1;
    /// <summary>High-pass corner in Hz, 0 = off (the bass held back).</summary>
    public float HighPass { get; set; }
    /// <summary>Low-pass corner in Hz, 0 = off.</summary>
    public float LowPass { get; set; }
    /// <summary>How much of the song goes into the echo, 0…1, and how much of the echo comes back each repeat.</summary>
    public float EchoSend { get; set; }
    public float EchoFeedback { get; set; }
    /// <summary>The repeat time (one beat), seconds.</summary>
    public float EchoDelay { get; set; }

    // Flow Experimental's (FlowShaper); Classic leaves them as they are.

    /// <summary>How much of each band is heard.</summary>
    public FlowTone Tone { get; set; } = FlowTone.Flat;
    /// <summary>The stereo width, 1 as it is, 0 mono.</summary>
    public float Width { get; set; } = 1;
    /// <summary>How much of the song goes into a short room, 0…1.</summary>
    public float Room { get; set; }
    /// <summary>The song itself without its room, 0…1 (the room rings on after it).</summary>
    public float Body { get; set; } = 1;

    /// <summary>How much of the song's middle (500 Hz to 2 kHz) is let through, 0…1, for the editor's picture: the band Flow
    /// Experimental turns, and what Flow Classic's filters leave of it.</summary>
    public readonly double Middle
    {
        get
        {
            static double Above(float corner) => Math.Clamp(Math.Log(corner / 500.0) / Math.Log(4), 0, 1);
            return Tone.Mid * (HighPass > 0 ? 1 - Above(HighPass) : 1) * (LowPass > 0 ? Above(LowPass) : 1);
        }
    }

    public static FlowFX Neutral => new();

    /// <summary>On the way from here to a song as it is, <paramref name="done"/> 0…1 (a transition cut short).</summary>
    public readonly FlowFX TowardNeutral(double done)
    {
        var p = (float)Math.Clamp(done, 0, 1);
        p = p * p * (3 - 2 * p);
        float To(float from, float to) => from + (to - from) * p;
        // Corners move by octaves.
        float Corner(float from, float to) => from * MathF.Pow(to / from, p);
        return new FlowFX
        {
            Gain = To(Gain, 1), Dry = To(Dry, 1), EchoSend = To(EchoSend, 0), EchoFeedback = To(EchoFeedback, 0), EchoDelay = EchoDelay,
            HighPass = HighPass >= 20 ? Corner(HighPass, 19.9f) : HighPass,
            LowPass = LowPass is >= 20 and <= 19000 ? Corner(LowPass, 19001) : LowPass,
            Tone = new FlowTone(To(Tone.Bass, 1), To(Tone.LowMid, 1), To(Tone.Mid, 1), To(Tone.Presence, 1), To(Tone.Air, 1)),
            Width = To(Width, 1), Room = To(Room, 0), Body = To(Body, 1),
        };
    }
}

/// <summary>When and how the current song (A) hands over to the next (B): B starts at <see cref="InStart"/> in its own
/// time at the moment A reaches <see cref="OutStart"/>, plays at <see cref="Rate"/> until A is gone at
/// <see cref="OutEnd"/>, then eases back to its own tempo.</summary>
public sealed record FlowPlan(TransitionStyle Style, double OutStart, double OutEnd, double InStart, double Rate, double Beat, int Beats,
    TransitionMix? Mix = null)
{
    public double Length => OutEnd - OutStart;

    /// <summary>What Automatic chose; null for a style someone picked.</summary>
    public FlowRecipe? Recipe { get; init; }

    /// <summary>Beats before <see cref="OutStart"/> on which A's filter already begins (<see cref="Before"/>).</summary>
    public int LeadBeats { get; init; }

    /// <summary>How far the filters close, 1 all the way: Automatic closes them less where a song would lose too much of
    /// its sound (<see cref="TransitionMix.Layers"/>).</summary>
    public double Depth { get; init; } = 1;

    /// <summary>The listener set the next song's tempo, and it isn't this one's: the two run at two tempos on purpose, and nothing
    /// may bring their beats together.</summary>
    public bool RunsFree { get; init; }

    /// <summary>Automatic: what its points were made of, for the log (not part of the timing).</summary>
    public string? Why { get; init; }

    /// <summary>Flow Experimental: what the transition does, in place of <see cref="Parts"/>. Null: Flow Classic.</summary>
    public FlowScore? Score { get; init; }

    /// <summary>What to keep for two songs so that they go together this way again (<paramref name="choice"/>: what is
    /// picked for them now).</summary>
    public TransitionChoice Kept(TransitionChoice choice) =>
        WithWay(choice with { Version = Score is null ? FlowVersion.Classic : FlowVersion.Experimental, Blend = Score?.Blend });

    /// <summary>For two songs with a place, <paramref name="choice"/> with the way and the length this plan came to where it
    /// leaves them to Flow: weighed anew somewhere else (the lyrics not loaded, another step), they could come out
    /// differently. Without a place it stays as it is.</summary>
    public TransitionChoice WithWay(TransitionChoice choice)
    {
        if (!choice.HasPlace) return choice;
        var isAutomatic = choice is { Style: TransitionStyle.Auto, Mix: null };
        return choice with
        {
            Recipe = isAutomatic && Score is null ? choice.Recipe ?? Recipe : null,
            Blend = isAutomatic ? choice.Blend ?? Score?.Blend : choice.Blend,
            // A cut has no length.
            Beats = choice.IsAutomaticLength && Style != TransitionStyle.Cut ? Beats : choice.Beats,
        };
    }

    /// <summary>Flow Experimental: what spoke for this way, the most important first (the apps have words for them).</summary>
    public IReadOnlyList<FlowReason> Reasons { get; init; } = [];

    /// <summary>When A begins to change (its time): the filter's start, else <see cref="OutStart"/>.</summary>
    public double LeadStart => OutStart - LeadBeats * Beat;

    /// <summary>What happens to the two songs over the transition (the style's, or one picked part by part).</summary>
    public TransitionMix Parts => Mix ?? TransitionMix.Of(Style);

    /// <summary>The same style at the same moments and tempo (the mix itself isn't compared: plans made again for the
    /// same songs carry equal but separate mixes).</summary>
    public bool SameTiming(FlowPlan? other) =>
        other is not null && other.Style == Style && Math.Abs(other.OutStart - OutStart) < 0.001 && Math.Abs(other.OutEnd - OutEnd) < 0.001
        && Math.Abs(other.InStart - InStart) < 0.001 && Math.Abs(other.Rate - Rate) < 1e-6 && other.RunsFree == RunsFree && other.Beats == Beats && other.Recipe == Recipe
        && other.Depth == Depth && other.Parts.Filter == Parts.Filter && other.Score == Score;

    /// <summary>Both songs' effects <paramref name="t"/> seconds after <see cref="OutStart"/> (in A's time).</summary>
    public (FlowFX A, FlowFX B) Fx(double t)
    {
        if (Score is { } score) return score.Fx(t / Math.Max(0.01, Length));
        if (Style == TransitionStyle.Cut) return (new FlowFX { Gain = 0 }, new FlowFX { Gain = 1 });
        return Layers(t).Fx;
    }

    /// <summary>A's effects <paramref name="t"/> seconds after <see cref="OutStart"/> while that is still to come (negative):
    /// untouched, or its filter closing already.</summary>
    public FlowFX Before(double t)
    {
        if (LeadBeats == 0 || t >= 0 || t <= -LeadBeats * Beat) return FlowFX.Neutral;
        return Parts.Layers(t / Math.Max(0.01, Beat), Math.Max(1, Beats), Beat, LeadBeats, Depth).Fx.A with { Gain = 1 };
    }

    /// <summary>What the transition does to A at <paramref name="seconds"/> of A, from start to end: untouched before it,
    /// silent after it.</summary>
    public FlowFX AtA(double seconds)
    {
        var t = seconds - OutStart;
        return t < 0 ? Before(t) : t >= Length ? new FlowFX { Gain = 0 } : Fx(t).A;
    }

    /// <summary>What it does to B at <paramref name="seconds"/> of B: silent until it comes in, untouched once the
    /// transition is over. <paramref name="rateA"/>: A's own tempo.</summary>
    public FlowFX AtB(double seconds, double rateA = 1)
    {
        var t = (seconds - InStart) / Rate * rateA;
        return t < 0 ? new FlowFX { Gain = 0 } : t >= Length ? FlowFX.Neutral : Fx(t).B;
    }

    /// <summary>The plan as it can still be played from <paramref name="now"/> (A's time): a filter that should have begun
    /// already begins now, with the beats that are left, instead of halfway closed.</summary>
    public FlowPlan LeadingFrom(double now) =>
        LeadBeats == 0 || now <= LeadStart ? this : this with { LeadBeats = Math.Max(0, (int)Math.Floor((OutStart - now) / Math.Max(0.01, Beat))) };

    /// <summary>Each part of the transition <paramref name="t"/> seconds after <see cref="OutStart"/>.</summary>
    public FlowLayers Layers(double t)
    {
        if (Score is { } score)
        {
            // For drawing: the volumes, and the bass and the top as the filters that would do about the same.
            var (a, b) = score.Fx(t / Math.Max(0.01, Length));
            static FlowFX Bass(FlowFX fx) => new() { HighPass = FlowLayers.HighPassForBass(fx.Tone.Bass) };
            static FlowFX Top(FlowFX fx) => new() { LowPass = FlowLayers.LowPassForOpen(fx.Tone.Air) };
            return new FlowLayers { VolumeA = a.Gain * a.Body, VolumeB = b.Gain * b.Body, EqA = Bass(a), EqB = Bass(b), FilterA = Top(a), FilterB = Top(b) };
        }
        double n = Math.Max(1, Beats);
        var sp = Math.Max(0, Math.Min(n, t / Math.Max(0.01, Beat))); // beats into the transition
        return Parts.Layers(sp, n, Beat, LeadBeats, Depth);
    }
}

public static class FlowPlanner
{
    /// <summary>The most B's tempo is bent to meet A's (and eased back afterwards).</summary>
    public const double MaxBend = 0.08;

    /// <summary>What is known of a song that couldn't be measured (or isn't yet): no beat, sound from its start.</summary>
    public static readonly FlowInfo Unmeasured = new();

    /// <summary>
    /// The plan for A (ending, quiet from <paramref name="aEnd"/> on) into B, or null when it can't be timed (no beat at
    /// A's end for the beat-bound styles, or not enough of A analyzed). <paramref name="effects"/>: filters and echo can
    /// be applied to both songs (otherwise only volume and tempo). <paramref name="earliest"/>: the transition starts no
    /// sooner (in A's time), on the first bar from there, shortened to what is left of A; for a start that was missed
    /// (a seek past it, a start that came too late). Null when not even 4 beats are left.
    /// </summary>
    /// <param name="recent">The ways Automatic played last (<see cref="FlowVariety"/>), for Automatic to vary.</param>
    /// <param name="taste">Flow Experimental, as the listener wants it. Null: Flow Classic.</param>
    /// <param name="recentBlends">The ways Flow Experimental played last.</param>
    public static FlowPlan? Plan(FlowInfo a, FlowInfo b, double aEnd, TransitionChoice choice, bool effects = true, double? earliest = null,
        IReadOnlyList<FlowRecipe>? recent = null, FlowTaste? taste = null, IReadOnlyList<FlowBlend>? recentBlends = null) =>
        Plan(a, b, aEnd, choice, effects, earliest, recent, taste, recentBlends, FlowPin.Of(choice, null, b.Length, 1, 1));

    /// <param name="pin">The places chosen in the songs, in seconds of listening. With one in A there always is a plan, and
    /// <paramref name="earliest"/> doesn't count.</param>
    internal static FlowPlan? Plan(FlowInfo a, FlowInfo b, double aEnd, TransitionChoice choice, bool effects, double? earliest,
        IReadOnlyList<FlowRecipe>? recent, FlowTaste? taste, IReadOnlyList<FlowBlend>? recentBlends, FlowPin? pin)
    {
        if (pin?.Out is not null) earliest = null;
        // Flow Experimental plans what is left to Flow; a style someone picked plays as it always did.
        if (taste is not null && choice is { Style: TransitionStyle.Auto, Mix: null })
            return FlowComposer.Compose(a, b, aEnd, choice, effects, earliest, taste, recentBlends, pin);
        var gridA = (pin?.Out is null ? a.Tail : a.Place) is { IsTrusted: true } ta ? ta : null;
        var gridB = (pin?.In is null ? b.Intro : b.Place) is { IsTrusted: true } ib ? ib : null;
        var pace = FlowPace.Of(choice, gridA, gridB);
        return Planned(a, b, gridA, gridB, aEnd, choice, effects, earliest, recent, pin?.At(pace), pace)?.At(pace);
    }

    /// <summary>Flow Classic: style, way, length and places. What the next song's tempo is set to comes after.</summary>
    private static FlowPlan? Planned(FlowInfo a, FlowInfo b, BeatGrid? gridA, BeatGrid? gridB, double aEnd, TransitionChoice choice, bool effects, double? earliest,
        IReadOnlyList<FlowRecipe>? recent, FlowPin? pin, FlowPace pace)
    {
        var rate = pace.Match;
        var style = choice.Style;
        // A way kept for places goes by half seconds where there is no beat (or none known yet).
        if (style == TransitionStyle.Auto && choice.Mix is null && (gridA ?? (pin is { Out: { } at, Recipe: { } kept } && !kept.IsMatched() ? FlowPin.HalfSeconds(at) : null)) is { } counted
            && Chosen(a, b, counted, gridB, aEnd, pace, choice, effects, earliest, recent, pin, gridA is null) is { } chosen)
            return chosen;
        if (style == TransitionStyle.Auto) style = rate is not null ? TransitionStyle.Blend : gridA is not null ? TransitionStyle.Filter : TransitionStyle.Fade;
        if (style == TransitionStyle.Blend && rate is null) style = gridA is not null ? TransitionStyle.Filter : TransitionStyle.Fade;
        // Without effects the filter and the echo become a plain mix (beat-matched when it can be).
        if (!effects && (style is TransitionStyle.Filter or TransitionStyle.Echo)) style = rate is not null ? TransitionStyle.Blend : TransitionStyle.Fade;
        if (gridA is null && pin?.Out is { } place)
        {
            // No steady beat around the place: by half seconds, from there. What needs a beat becomes a fade.
            var inAt = pin.In ?? Math.Max(0, b.Lead + choice.InShift * 0.5);
            if (style == TransitionStyle.Cut)
                return new FlowPlan(style, place, Math.Min(place + 0.03, aEnd), inAt, 1, 0.5, 1, MixFor(choice, style, effects));
            if (style != TransitionStyle.Filter) style = TransitionStyle.Fade;
            var room = pin.Room(aEnd, 0.5, 1, inAt);
            var half = choice.IsAutomaticLength ? FlowPin.Longest(aEnd < 90 ? 8 : 16, room) : Math.Min(choice.Beats, room);
            return new FlowPlan(style, place, Math.Min(place + half * 0.5, aEnd), inAt, 1, 0.5, half, MixFor(choice, style, effects));
        }
        if (gridA is null)
        {
            // No beat to cut on: a fade over about as long as the beats asked for would last at 120 BPM. Automatic doesn't wait
            // until the song has faded away by itself.
            if (choice.Style == TransitionStyle.Auto && choice.OutShift == 0 && a.Tail is { } measured && earliest is null) aEnd = Math.Min(aEnd, LoudUntil(measured, aEnd) + 4);
            if (style is not (TransitionStyle.Fade or TransitionStyle.Filter)) return null;
            var shift = Math.Min(0, choice.OutShift * 0.5);
            // (The place in A was passed: the one chosen in B counts all the same.)
            var inAt = pin?.In ?? Math.Max(0, b.Lead + choice.InShift * 0.5);
            var beats = Math.Min(choice.IsAutomaticLength ? FadeBeats(a, aEnd, shift) : choice.Beats, pin?.Room(aEnd, 0.5, 1, inAt) ?? int.MaxValue);
            var length = beats * 0.5;
            if (!(aEnd + shift > length + 1)) return null;
            var fadeStart = aEnd + shift - length;
            if (earliest is { } e && fadeStart < e)
            {
                fadeStart = e;
                if (aEnd + shift - fadeStart < 1) return null;
            }
            return new FlowPlan(style, fadeStart, aEnd + shift, inAt, 1, 0.5,
                Math.Max(1, (int)Math.Round((aEnd + shift - fadeStart) / 0.5)), MixFor(choice, style, effects));
        }

        var lastA = gridA.BeatAtOrBefore(aEnd - 0.05);
        // B's first bar with sound, or the beat at the place chosen in it.
        var firstB = gridB is null ? 0 : pin?.In is { } entry ? FlowPin.Nearest(gridB, entry) : gridB.BarStartAtOrAfter(Math.Max(0, gridB.BeatAtOrAfter(b.Lead - 0.02)));
        double? bent = style is TransitionStyle.Blend or TransitionStyle.Filter && gridB is not null && rate is { } r0 ? Math.Abs(r0 - 1) : null;
        var matched = (style is TransitionStyle.Blend or TransitionStyle.Filter or TransitionStyle.Cut) && gridB is not null ? rate ?? 1 : 1;
        int? beatA = pin?.Out is { } leave ? FlowPin.Nearest(gridA, leave) : null;
        var fits = pin?.Room(aEnd, gridA.Period, matched, gridB?.TimeOfBeat(firstB) ?? b.Lead);
        var n = style == TransitionStyle.Cut ? 0
            : choice.IsAutomaticLength ? AutoBeats(style, gridA, lastA, gridB, firstB, bent, beatA, fits)
            : Math.Min(Picked(choice, beatA is null ? lastA : null), fits ?? int.MaxValue);
        if (beatA is null && lastA <= n + 4) return null;
        var startA = beatA ?? gridA.BarStartAtOrBefore(lastA - Math.Max(n, 4));
        // A long quiet outro: start the mix where it starts (and leave A before its end) instead of waiting it out.
        if (beatA is null && OutroStart(gridA, lastA) is { } outro && outro < startA && outro >= 0) startA = gridA.BarStartAtOrAfter(outro);
        // Moved in the editor: as far as the song (and what was measured of it) allows.
        if (beatA is null && choice.OutShift != 0) startA = Math.Max(0, Math.Min(lastA - Math.Max(n, 1), startA + choice.OutShift));
        if (beatA is null && startA < 0) return null;
        // Too late for that bar: the first bar from `earliest`, with the beats left before A's last one.
        if (earliest is { } from && gridA.TimeOfBeat(startA) < from)
        {
            startA = gridA.BarStartAtOrAfter(gridA.BeatAtOrAfter(from));
            var least = Math.Min(n, 4);
            if (n > 0) n = Math.Min(n, lastA - startA);
            if (style == TransitionStyle.Cut ? startA > lastA : n < least) return null;
        }

        // B: its first bar with sound, or later, so that its full sound arrives as A leaves.
        var inStart = pin?.In ?? b.Lead;
        if (pin?.In is not null)
        {
            // As chosen.
        }
        else if (gridB is not null)
        {
            var startB = firstB;
            if (DropStart(gridB, startB) is { } drop && drop - n > startB) startB = gridB.BarStartAtOrAfter(drop - n);
            if (choice.InShift != 0) startB = Math.Max(0, startB + choice.InShift);
            inStart = gridB.TimeOfBeat(startB);
        }
        else if (choice.InShift != 0)
        {
            inStart += choice.InShift * gridA.Period;
        }
        var outStart = pin?.Out ?? gridA.TimeOfBeat(startA);
        var outEnd = style == TransitionStyle.Cut ? outStart + 0.03 : pin?.Out is not null ? outStart + n * gridA.Period : gridA.TimeOfBeat(startA + n);
        return new FlowPlan(style, outStart, Math.Min(outEnd, aEnd), Math.Max(0, inStart), matched, gridA.Period, Math.Max(1, n),
            MixFor(choice, style, effects));
    }

    /// <summary>The length someone picked. At A's end, one that isn't among the lengths of old and is longer than what was
    /// measured of A takes what there is.</summary>
    /// <param name="last">A's last beat; null: it is left at a chosen place.</param>
    private static int Picked(TransitionChoice choice, int? last) =>
        last is not { } end || choice.KnownBeats == choice.Beats ? choice.Beats : Math.Max(1, Math.Min(choice.Beats, end - 12));

    /// <summary>Everything a plan's place depends on, for the log: the iPhone writes the same line, so held side by side two
    /// devices' logs show where they part (the end counted back from, a grid, the moves, the rate).</summary>
    public static string Trace(FlowPlan plan, double aEnd, FlowInfo? a, FlowInfo? b, TransitionChoice choice)
    {
        static string Grid(BeatGrid? g) => g is null ? "no beat" : FormattableString.Invariant($"{g.Bpm:F3} BPM, beat 0 at {g.FirstBeat:F3} s, bar on {g.BarPhase}");
        return FormattableString.Invariant($"from A's end at {aEnd:F3} s ({Grid(a?.Tail)}) and B ({Grid(b?.Intro)}), moved {choice.OutShift} and {choice.InShift} beats: A {plan.OutStart:F3} s, B {plan.InStart:F3} s, ×{plan.Rate:F5}");
    }

    /// <summary>Until when the song is at least half as loud as usual, two seconds at a time (30 s before its end at most).</summary>
    internal static double LoudUntil(BeatGrid tail, double aEnd)
    {
        var e = tail.Energy;
        if (e.Length < 16) return aEnd;
        var half = Median(e) * 0.5f;
        for (var i = Math.Min(e.Length, tail.BeatAtOrAfter(aEnd)) - 4; i >= 0 && tail.TimeOfBeat(i) > aEnd - 30; i--)
            if ((e[i] + e[i + 1] + e[i + 2] + e[i + 3]) / 4 >= half) return tail.TimeOfBeat(i + 4);
        return aEnd;
    }

    /// <summary>What Automatic does with these two songs (<see cref="FlowChooser"/>); null: nothing fits.</summary>
    private static FlowPlan? Chosen(FlowInfo a, FlowInfo b, BeatGrid gridA, BeatGrid? gridB, double aEnd, FlowPace pace, TransitionChoice choice, bool effects, double? earliest,
        IReadOnlyList<FlowRecipe>? recent, FlowPin? pin, bool onlyKept)
    {
        if (FlowChooser.Choose(a, b, gridA, gridB, aEnd, pace.Match, pace.BeatsOfB, choice.IsAutomaticLength ? 0 : Picked(choice, pin?.Out is null ? gridA.BeatAtOrBefore(aEnd - 0.05) : null), effects,
                earliest is { } from ? gridA.BeatAtOrAfter(from) : null, recent, pin, onlyKept, pace.IsAsked) is not { } c) return null;
        // Moved in the editor: as far as the song (and what was measured of it) allows.
        var last = gridA.BeatAtOrBefore(aEnd - 0.05);
        var start = choice.OutShift == 0 ? c.Start : Math.Max(0, Math.Min(last - Math.Max(c.Beats, 1), c.Start + choice.OutShift));
        var inStart = pin?.In ?? (gridB is null ? (c.EntryAt ?? b.Lead) + choice.InShift * gridA.Period : gridB.TimeOfBeat(Math.Max(0, c.EntryB + choice.InShift)));
        var outStart = pin?.Out ?? gridA.TimeOfBeat(start);
        var outEnd = c.Beats == 0 ? outStart + 0.03 : pin?.Out is not null ? outStart + c.Beats * gridA.Period : gridA.TimeOfBeat(start + c.Beats);
        var mix = FlowChooser.Mix(c.Recipe, c.Opens);
        return new FlowPlan(c.Recipe.Style(), outStart, Math.Min(outEnd, aEnd), Math.Max(0, inStart), c.Recipe.IsMatched() ? pace.Match ?? 1 : 1, gridA.Period,
            Math.Max(1, c.Beats), effects ? mix : mix.VolumeOnly) { Recipe = c.Recipe, LeadBeats = effects ? c.Lead : 0, Depth = effects ? c.Depth : 1, Why = c.Why };
    }

    /// <summary>Nothing to time it by (or no time left for the planned one): a plain fade over A's last seconds (6 at
    /// most), not before <paramref name="earliest"/>. Null when less than a second would be left.</summary>
    public static FlowPlan? FallbackFade(double aEnd, double earliest, double inStart)
    {
        var start = Math.Max(earliest, aEnd - 6);
        var length = aEnd - start;
        if (length < 1) return null;
        return new FlowPlan(TransitionStyle.Fade, start, aEnd, Math.Max(0, inStart), 1, 0.5, Math.Max(1, (int)(length / 0.5)));
    }

    /// <summary>The parts of the transition: picked in the editor, else the style's; without effects only its volume.</summary>
    internal static TransitionMix MixFor(TransitionChoice choice, TransitionStyle style, bool effects)
    {
        var mix = choice.Mix ?? TransitionMix.Of(style);
        return effects ? mix : mix.VolumeOnly;
    }

    // Automatic length: the same rules, numbers and order as the iPhone's (FlowPlan.swift, autoBeats and fadeBeats); both
    // are checked against Fixtures/flow-auto-beats.json (FlowAutoBeatsTests on both platforms). Scores are whole numbers
    // so both platforms pick the same.

    /// <summary>
    /// How many beats (4, 8, 16 or 32) a transition of <paramref name="style"/> (not cut) takes when Flow picks: A's beats
    /// up to <paramref name="last"/>, B from its bar <paramref name="firstB"/> (its grid null without a trusted beat),
    /// <paramref name="bend"/> how far B's tempo is bent (null: not bent). Each length scores points; the most wins (a tie:
    /// 16, 8, 32, 4 in that order).
    /// <list type="bullet">
    /// <item>Style: Echo takes 4 or 8 beats, Filter 8 or 16, Blend and Fade any (16 first).</item>
    /// <item>Seconds: over 20 s hardly ever, over 14 s a little less, under 3 s less (Echo: under 1.5 s or over 6 s).</item>
    /// <item>Tempo: bent 2 % or less, 32 a little more; up to 5 %, 32 less; more, 32 and 16 less and 8 more (a bent tempo
    /// is audible over a long mix).</item>
    /// <item>Filter with beats that don't match: 16 less (two beats apart are heard side by side no longer than needed).</item>
    /// <item>A quiet outro of k beats: as long as it (the longest length up to k).</item>
    /// <item>B's build-up of u beats before its drop: the longest length up to u, so the drop arrives as A leaves.</item>
    /// <item>Blend or Filter: both songs at full loudness where they meet (drop into drop), 8 beats; else (Blend) both
    /// steady over 32 beats, 32.</item>
    /// <item>Bars both sides are sure of (confidence 0.5 or more): 16 and 32, a whole phrase or two, a point more. Where
    /// the transition then starts is the planner's (a bar n beats or more before A's last beat); whether it ends on one of
    /// the songs' own phrase boundaries isn't checked.</item>
    /// </list>
    /// Lengths that don't fit in what was measured of A are left out; when none of the style's fit, the longest that does.
    /// </summary>
    /// <param name="start">The beat at a place chosen in A: its beats from there count instead of its last ones.</param>
    /// <param name="room">With a place in either song, the beats that fit: all of them when no length does.</param>
    internal static int AutoBeats(TransitionStyle style, BeatGrid gridA, int last, BeatGrid? gridB, int firstB, double? bend, int? start = null, int? room = null)
    {
        var options = TransitionChoice.BeatOptions;
        // What fits: the plan needs more than n + 4 beats of A.
        var fits = options.Where(n => (start is not null || last > n + 4) && !(n > room)).ToArray();
        if (fits.Length == 0) return room is { } all ? Math.Min(all, options[0]) : options[0];
        var longest = fits[^1];
        var (range, score) = style switch
        {
            TransitionStyle.Echo => (new[] { 4, 8 }, new[] { 2, 3, 0, 0 }), // per option: 4, 8, 16, 32
            TransitionStyle.Filter => (new[] { 8, 16 }, new[] { 0, 3, 3, 0 }),
            _ => (options, new[] { 0, 2, 4, 2 }),
        };
        var candidates = range.Where(n => Array.IndexOf(fits, n) >= 0).ToArray();
        if (candidates.Length == 0) return longest;
        void Add(int n, int points)
        {
            var i = Array.IndexOf(options, n);
            if (i >= 0) score[i] += points;
        }
        // The longest candidate up to beats (the shortest when none is that short).
        int UpTo(int beats) => candidates.LastOrDefault(n => n <= beats, candidates[0]);

        foreach (var n in options)
        {
            var seconds = n * gridA.Period;
            if (style == TransitionStyle.Echo)
            {
                if (seconds < 1.5) Add(n, -2);
                if (seconds > 6) Add(n, -2);
            }
            else
            {
                if (seconds > 20) Add(n, -6);
                else if (seconds > 14) Add(n, -1);
                if (seconds < 3) Add(n, -2);
            }
        }
        if (bend is { } bent)
        {
            if (bent <= 0.02) Add(32, 1);
            else if (bent <= 0.05) Add(32, -2);
            else
            {
                Add(32, -4);
                Add(16, -3);
                Add(8, 1);
            }
        }
        else if (style == TransitionStyle.Filter) Add(16, -2);
        if (start is null && OutroStart(gridA, last) is { } outro && outro >= 0) Add(UpTo(last - outro), 4);
        if (gridB is not null && DropStart(gridB, Math.Max(0, firstB)) is { } drop) Add(UpTo(drop - firstB), 4);
        if (gridB is not null && style is TransitionStyle.Blend or TransitionStyle.Filter)
        {
            if (IsFull(gridA.Energy, start ?? last - 16, start + 16 ?? last) && IsFull(gridB.Energy, firstB, firstB + 16))
            {
                Add(8, 4);
                Add(32, -2);
            }
            else if (style == TransitionStyle.Blend && IsSteady(gridA.Energy, start ?? last - 32, start + 32 ?? last) && IsSteady(gridB.Energy, firstB, firstB + 32))
            {
                Add(32, 3);
            }
        }
        if (gridA.Confidence >= 0.5 && (gridB?.Confidence ?? 1) >= 0.5)
        {
            Add(16, 1);
            Add(32, 1);
        }

        int best = -1, bestScore = int.MinValue;
        foreach (var n in (int[])[16, 8, 32, 4])
        {
            if (Array.IndexOf(candidates, n) < 0) continue;
            var s = score[Array.IndexOf(options, n)];
            if (s > bestScore) (best, bestScore) = (n, s);
        }
        return best;
    }

    /// <summary>The automatic length of a fade without a beat at A's end, in half seconds (as the beats of that fade are):
    /// about 8 s, 16 s when A ends in a quiet outro of 12 s or more (measured, even on a beat Flow doesn't trust), 4 s when
    /// A is short (under 90 s); no longer than what fits before A's end (<paramref name="shift"/>: moved earlier).</summary>
    internal static int FadeBeats(FlowInfo a, double aEnd, double shift)
    {
        var wanted = 16;
        if (a.Tail is { Bpm: > 0 } tail && OutroStart(tail, tail.BeatAtOrBefore(aEnd - 0.05)) is { } outro
            && (tail.BeatAtOrBefore(aEnd - 0.05) - outro) * tail.Period >= 12)
            wanted = 32;
        else if (aEnd < 90)
            wanted = 8;
        for (var i = TransitionChoice.BeatOptions.Length - 1; i >= 0; i--)
        {
            var n = TransitionChoice.BeatOptions[i];
            if (n <= wanted && aEnd + shift > n * 0.5 + 1) return n;
        }
        return TransitionChoice.BeatOptions[0];
    }

    /// <summary>Whether beats <paramref name="from"/>..<paramref name="to"/> (end excluded) are at full loudness: on
    /// average at least 90 % of the loud part of what was measured (its upper quartile).</summary>
    internal static bool IsFull(float[] e, int from, int to)
    {
        if (from < 0 || to > e.Length || to <= from) return false;
        var sorted = e.ToArray();
        Array.Sort(sorted);
        var loud = sorted[e.Length * 3 / 4];
        if (!(loud > 0)) return false;
        float sum = 0;
        for (var i = from; i < to; i++) sum += e[i];
        return sum / (to - from) >= loud * 0.9f;
    }

    /// <summary>Whether beats <paramref name="from"/>..<paramref name="to"/> (32 of them, all measured) are even: every
    /// bar at least 70 % as loud as the loudest.</summary>
    internal static bool IsSteady(float[] e, int from, int to)
    {
        if (from < 0 || to > e.Length || to - from < 32) return false;
        float low = float.MaxValue, high = 0;
        for (var i = from; i + 4 <= to; i += 4)
        {
            var bar = (e[i] + e[i + 1] + e[i + 2] + e[i + 3]) / 4;
            low = Math.Min(low, bar);
            high = Math.Max(high, bar);
        }
        return high > 0 && low >= high * 0.7f;
    }

    /// <summary>The first bar of a quiet ending that lasts at least 16 beats: every bar from there is under half of the
    /// song's usual loudness.</summary>
    internal static int? OutroStart(BeatGrid grid, int last)
    {
        var e = grid.Energy;
        if (e.Length <= 32 || last >= e.Length + 8) return null;
        var usual = Median(e.AsSpan(0, Math.Min(e.Length, Math.Max(8, Math.Min(e.Length, last) / 2))));
        if (!(usual > 0)) return null;
        var start = Math.Min(last, e.Length - 1);
        while (start - 4 >= 0 && AllBelow(e, start - 4, Math.Min(start - 1, e.Length - 1), usual * 0.5f)) start -= 4;
        return last - start >= 16 ? grid.BarStartAtOrAfter(start) : null;

        static bool AllBelow(float[] e, int from, int through, float limit)
        {
            for (var i = from; i <= through; i++)
                if (!(e[i] < limit)) return false;
            return true;
        }
    }

    /// <summary>Where the music gets going: the first bar after which the next 8 beats are clearly louder than the 8 before.</summary>
    internal static int? DropStart(BeatGrid grid, int first)
    {
        var e = grid.Energy;
        if (e.Length < first + 24) return null;
        var usual = Median(e);
        var i = grid.BarStartAtOrAfter(first + 8);
        while (i + 8 <= e.Length)
        {
            float before = 0, after = 0;
            for (var k = i - 8; k < i; k++) before += e[k];
            for (var k = i; k < i + 8; k++) after += e[k];
            before /= 8;
            after /= 8;
            if (after > before * 1.6f && after > usual * 0.7f) return i;
            if (before > usual * 0.7f) return null; // already full before this point: no build-up to wait for
            i += 4;
        }
        return null;
    }

    internal static float Median(ReadOnlySpan<float> x)
    {
        if (x.IsEmpty) return 0;
        var s = x.ToArray();
        Array.Sort(s);
        return s[s.Length / 2];
    }
}
