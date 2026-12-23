using System.Text.Json.Serialization;

namespace OpenMusic.Core;

// Port of Sources/SonglessLogic/Flow/TransitionMix.swift: a transition taken apart (volume, EQ, filter, effect),
// with curves drawn by hand in the editor. Same raw values, JSON and numbers as the iPhone's.

[JsonConverter(typeof(JsonStringEnumConverter<MixVolume>))]
public enum MixVolume
{
    /// <summary>The next song rises over the first half, this one falls over the second (equal power).</summary>
    [JsonStringEnumMemberName("seamless")] Seamless,
    /// <summary>Both move over the whole transition, equal power.</summary>
    [JsonStringEnumMemberName("even")] Even,
    /// <summary>Both at full volume; this one stops at the end.</summary>
    [JsonStringEnumMemberName("overlap")] Overlap,
    /// <summary>Straight lines in and out.</summary>
    [JsonStringEnumMemberName("linear")] Linear,
    /// <summary>The next song at full volume at once; this one fades out.</summary>
    [JsonStringEnumMemberName("hardIn")] HardIn,
    /// <summary>The next song fades in; this one plays on and stops at the end.</summary>
    [JsonStringEnumMemberName("hardOut")] HardOut,
    /// <summary>The next song early, this one late.</summary>
    [JsonStringEnumMemberName("earlyLate")] EarlyLate,
    /// <summary>The next song within two beats, this one late.</summary>
    [JsonStringEnumMemberName("quickIn")] QuickIn,
}

[JsonConverter(typeof(JsonStringEnumConverter<MixEQ>))]
public enum MixEQ
{
    [JsonStringEnumMemberName("none")] None,
    [JsonStringEnumMemberName("swapMiddle")] SwapMiddle,
    [JsonStringEnumMemberName("swapEnd")] SwapEnd,
    [JsonStringEnumMemberName("swapStart")] SwapStart,
    /// <summary>Bass, mids and highs hand over one after another.</summary>
    [JsonStringEnumMemberName("gradual")] Gradual,
    /// <summary>This song's bass goes within a beat; the next one's is there from the start.</summary>
    [JsonStringEnumMemberName("quickCut")] QuickCut,
}

[JsonConverter(typeof(JsonStringEnumConverter<MixFilter>))]
public enum MixFilter
{
    [JsonStringEnumMemberName("none")] None,
    [JsonStringEnumMemberName("lowPassOut")] LowPassOut,
    [JsonStringEnumMemberName("lowPassIn")] LowPassIn,
    [JsonStringEnumMemberName("lowPassBoth")] LowPassBoth,
    [JsonStringEnumMemberName("highPassOut")] HighPassOut,
    [JsonStringEnumMemberName("highPassIn")] HighPassIn,
    [JsonStringEnumMemberName("lowPassOutHighPassIn")] LowPassOutHighPassIn,
    [JsonStringEnumMemberName("lowPassInHighPassOut")] LowPassInHighPassOut,
    /// <summary>This song's top end closes in the last quarter.</summary>
    [JsonStringEnumMemberName("closeLate")] CloseLate,
}

[JsonConverter(typeof(JsonStringEnumConverter<MixEffect>))]
public enum MixEffect
{
    [JsonStringEnumMemberName("none")] None,
    /// <summary>This song's last beat repeats and fades as an echo.</summary>
    [JsonStringEnumMemberName("echo")] Echo,
    /// <summary>This song stops, and its last beat trails off softly behind the next one.</summary>
    [JsonStringEnumMemberName("trail")] Trail,
}

/// <summary>A level drawn by hand over a transition: points from its start (x 0) to its end (x 1), levels 0…1, joined by
/// smooth S-shaped steps.</summary>
public sealed record TransitionCurve : IJsonOnDeserialized
{
    public sealed record Point([property: JsonPropertyName("x")] double X, [property: JsonPropertyName("y")] double Y);

    private IReadOnlyList<Point> _points = [];

    [JsonPropertyName("points")] public IReadOnlyList<Point> Points { get => _points; init => _points = value; }

    /// <summary>A saved or received one: held to what can be drawn, or it would play a song many times too loud.</summary>
    void IJsonOnDeserialized.OnDeserialized() => _points = _points is null || _points.Any(p => p is null) ? null!
        : [.. _points.Select(p => new Point(Math.Clamp(p.X, 0, 1), Math.Clamp(p.Y, 0, 1)))];

    public TransitionCurve() { }
    public TransitionCurve(IEnumerable<Point> points) => Points = [.. points.OrderBy(p => p.X)];

    /// <summary>Five points (start, quarters, end) taken from a level over the transition.</summary>
    public static TransitionCurve Sampled(Func<double, double> level) =>
        new(new[] { 0, 0.25, 0.5, 0.75, 1 }.Select(x => new Point(x, Math.Clamp(level(x), 0, 1))));

    public double Value(double p)
    {
        if (Points.Count == 0) return 1;
        if (p <= Points[0].X) return Points[0].Y;
        if (p >= Points[^1].X) return Points[^1].Y;
        for (var i = 1; i < Points.Count; i++)
        {
            if (p > Points[i].X) continue;
            var (a, b) = (Points[i - 1], Points[i]);
            var t = b.X > a.X ? (p - a.X) / (b.X - a.X) : 1;
            return a.Y + (b.Y - a.Y) * t * t * (3 - 2 * t);
        }
        return Points[^1].Y;
    }

    public bool Equals(TransitionCurve? other) => other is not null && Points.SequenceEqual(other.Points);
    public override int GetHashCode() => Points.Aggregate(0, (h, p) => HashCode.Combine(h, p));
}

/// <summary>The two songs' curves: the one that ends (A) and the next one (B).</summary>
public sealed record CurvePair([property: JsonPropertyName("a")] TransitionCurve A, [property: JsonPropertyName("b")] TransitionCurve B)
{
    /// <summary>Null when one of them is missing or can't be read (a damaged or edited file): the preset plays then.</summary>
    internal static CurvePair? Whole(CurvePair? pair) => pair is { A.Points: not null, B.Points: not null } ? pair : null;
}

/// <summary>A transition taken apart, as the editor's pages show it. Every style is one of these (<see cref="Of"/>); a
/// customized one is kept with the choice.</summary>
public sealed record TransitionMix
{
    [JsonPropertyName("volume")] public MixVolume Volume { get; init; } = MixVolume.Even;
    [JsonPropertyName("eq")] public MixEQ EQ { get; init; } = MixEQ.None;
    [JsonPropertyName("filter")] public MixFilter Filter { get; init; } = MixFilter.None;
    [JsonPropertyName("effect")] public MixEffect Effect { get; init; } = MixEffect.None;
    /// <summary>Drawn by hand (Customize), in place of the preset: each song's volume, bass, and how open its sound is
    /// (a low-pass), 0…1 over the transition.</summary>
    [JsonPropertyName("customVolume")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public CurvePair? CustomVolume { get; init => field = CurvePair.Whole(value); }
    [JsonPropertyName("customEQ")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public CurvePair? CustomEQ { get; init => field = CurvePair.Whole(value); }
    [JsonPropertyName("customFilter")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public CurvePair? CustomFilter { get; init => field = CurvePair.Whole(value); }

    /// <summary>What each style does.</summary>
    public static TransitionMix Of(TransitionStyle style) => style switch
    {
        TransitionStyle.Auto or TransitionStyle.Blend => new() { Volume = MixVolume.Seamless, EQ = MixEQ.SwapMiddle, Filter = MixFilter.CloseLate },
        TransitionStyle.Filter => new() { Volume = MixVolume.EarlyLate, Filter = MixFilter.LowPassOutHighPassIn },
        TransitionStyle.Echo => new() { Volume = MixVolume.QuickIn, Effect = MixEffect.Echo },
        _ => new() { Volume = MixVolume.Even },
    };

    /// <summary>The soft Next where Flow is on, <paramref name="p"/> (0…1) into it: Filter, as over four beats. No beat is known
    /// in the middle of a song, so it is on none (iOS <c>TransitionMix.softNext</c>).</summary>
    public static (FlowFX A, FlowFX B) SoftNext(double p) => Of(TransitionStyle.Filter).Layers(4 * Math.Clamp(p, 0, 1), 4, 0.5).Fx;

    /// <summary>Only what can be played without effects (volume).</summary>
    [JsonIgnore] public TransitionMix VolumeOnly => new() { Volume = Volume, CustomVolume = CustomVolume };

    /// <summary>The parts <paramref name="sp"/> beats into a transition of <paramref name="n"/> beats of
    /// <paramref name="beat"/> seconds. <paramref name="lead"/>: this song's filter began so many beats before
    /// (<paramref name="sp"/> may be negative then). <paramref name="depth"/>: how far the filters close, 1 all the way
    /// (Automatic closes them less where a song would lose too much of its sound).</summary>
    public FlowLayers Layers(double sp, double n, double beat, double lead = 0, double depth = 1)
    {
        var l = new FlowLayers();
        var swept = Math.Max(0, (sp + lead) / (n + lead)) * depth; // how far this song's filter is
        var early = sp;
        sp = Math.Max(0, sp);
        var p = sp / n;
        static float Ease(double x) => (float)(x * x * (3 - 2 * x));
        static double Clamp(double x) => Math.Max(0, Math.Min(1, x));
        var endFall = Clamp((sp - (n - 0.5)) / 0.5);

        switch (Volume)
        {
            case MixVolume.Seamless:
                l.VolumeB = (float)Math.Sin(Clamp(p / 0.5) * Math.PI / 2);
                l.VolumeA = (float)Math.Cos(Clamp((p - 0.5) / 0.5) * Math.PI / 2);
                break;
            case MixVolume.Even:
                l.VolumeA = (float)Math.Cos(p * Math.PI / 2);
                l.VolumeB = (float)Math.Sin(p * Math.PI / 2);
                break;
            case MixVolume.Overlap:
                l.VolumeB = Ease(Clamp(sp / 0.5));
                l.VolumeA = (float)(1 - endFall);
                break;
            case MixVolume.Linear:
                l.VolumeA = (float)(1 - p);
                l.VolumeB = (float)p;
                break;
            case MixVolume.HardIn:
                l.VolumeB = Ease(Clamp(sp / 0.25));
                l.VolumeA = (float)Math.Cos(p * Math.PI / 2);
                break;
            case MixVolume.HardOut:
                l.VolumeB = (float)Math.Sin(p * Math.PI / 2);
                l.VolumeA = (float)(1 - endFall);
                break;
            case MixVolume.EarlyLate:
                l.VolumeA = (float)Math.Cos(Clamp((p - 0.6) / 0.4) * Math.PI / 2);
                l.VolumeB = (float)Math.Sin(Clamp(p / 0.6) * Math.PI / 2);
                break;
            case MixVolume.QuickIn:
                l.VolumeA = (float)Math.Cos(Clamp((p - 0.6) / 0.4) * Math.PI / 2);
                l.VolumeB = Ease(Clamp(sp / 2));
                break;
        }

        void Swap(double at)
        {
            var s = Clamp((sp - at) / 0.5);
            l.EqB = l.EqB with { HighPass = (float)(220 * (1 - s)) };
            l.EqA = l.EqA with { HighPass = (float)(220 * s) };
        }
        switch (EQ)
        {
            case MixEQ.SwapMiddle: Swap(n / 2); break;
            case MixEQ.SwapEnd: Swap(Math.Max(0, n - 1)); break;
            case MixEQ.SwapStart: Swap(Math.Min(1, n / 4)); break;
            case MixEQ.Gradual:
                l.EqA = l.EqA with { HighPass = p > 0 ? (float)(20 * Math.Pow(2400.0 / 20, p)) : 0 };
                l.EqB = l.EqB with { HighPass = p < 1 ? (float)(2400 * Math.Pow(20.0 / 2400, p)) : 0 };
                break;
            case MixEQ.QuickCut:
                l.EqA = l.EqA with { HighPass = (float)(220 * Clamp(sp / 0.5)) };
                break;
        }

        var lowOut = (float)(18000 * Math.Pow(250.0 / 18000, swept));
        // A filter that opens starts as far closed as the depth says.
        var lowIn = p < 1 ? (float)(18000 * Math.Pow(250.0 / 18000, (1 - p) * depth)) : 0;
        var highOut = swept > 0 ? (float)(20 * Math.Pow(1800.0 / 20, swept)) : 0;
        var highIn = p < 1 ? (float)(20 * Math.Pow(1800.0 / 20, (1 - p) * depth)) : 0;
        switch (Filter)
        {
            case MixFilter.LowPassOut: l.FilterA = l.FilterA with { LowPass = lowOut }; break;
            case MixFilter.LowPassIn: l.FilterB = l.FilterB with { LowPass = lowIn }; break;
            case MixFilter.LowPassBoth: l.FilterA = l.FilterA with { LowPass = lowOut }; l.FilterB = l.FilterB with { LowPass = lowIn }; break;
            case MixFilter.HighPassOut: l.FilterA = l.FilterA with { HighPass = highOut }; break;
            case MixFilter.HighPassIn: l.FilterB = l.FilterB with { HighPass = highIn }; break;
            case MixFilter.LowPassOutHighPassIn: l.FilterA = l.FilterA with { LowPass = lowOut }; l.FilterB = l.FilterB with { HighPass = highIn }; break;
            case MixFilter.LowPassInHighPassOut: l.FilterB = l.FilterB with { LowPass = lowIn }; l.FilterA = l.FilterA with { HighPass = highOut }; break;
            case MixFilter.CloseLate:
                var close = Clamp((p - 0.75) / 0.25);
                l.FilterA = l.FilterA with { LowPass = close > 0 ? (float)(18000 * Math.Pow(2000.0 / 18000, close)) : 0 };
                break;
        }

        if (CustomVolume is { } cv)
        {
            l.VolumeA = (float)cv.A.Value(p);
            l.VolumeB = (float)cv.B.Value(p);
        }
        if (CustomEQ is { } ce)
        {
            l.EqA = new FlowFX { HighPass = FlowLayers.HighPassForBass(ce.A.Value(p)) };
            l.EqB = new FlowFX { HighPass = FlowLayers.HighPassForBass(ce.B.Value(p)) };
        }
        if (CustomFilter is { } cf)
        {
            l.FilterA = new FlowFX { LowPass = FlowLayers.LowPassForOpen(cf.A.Value(p)) };
            l.FilterB = new FlowFX { LowPass = FlowLayers.LowPassForOpen(cf.B.Value(p)) };
        }

        if (Effect == MixEffect.Echo)
        {
            // A's last beat feeds the echo; A itself is gone after that beat, the echo fades over the rest.
            l.EffectA = new FlowFX
            {
                EchoDelay = (float)beat,
                EchoSend = sp < 1 ? 1 : 0,
                EchoFeedback = (float)(0.55 * (1 - Clamp((sp - 1) / Math.Max(1, n - 1)) * 0.5)),
                Dry = sp < 1 ? (float)(1 - sp) : 0,
                HighPass = (float)(180 * Clamp(sp / 2)),
            };
        }
        if (Effect == MixEffect.Trail)
        {
            // The beat before goes into the echo, thinner as it goes (its bass would lie under the next song's).
            l.EffectA = new FlowFX
            {
                EchoDelay = (float)(beat * 0.75),
                // Closed a little before the beat: the attack of its first hit, cut off in the echo, would click.
                EchoSend = early < -0.06 || lead <= 0 && sp < 0.94 ? 0.6f : 0,
                EchoFeedback = (float)(0.5 * (1 - p * 0.6)),
                Dry = (float)(1 - Clamp((lead > 0 ? sp : sp - 1) / 0.25)),
                HighPass = (float)(400 * Clamp(lead > 0 ? early + 1 : sp)),
            };
        }
        return l;
    }
}

/// <summary>Each part of a transition at one moment, apart (the editor draws them one at a time) and together
/// (<see cref="Fx"/>).</summary>
public sealed class FlowLayers
{
    public float VolumeA { get; set; } = 1;
    public float VolumeB { get; set; } = 1;
    public FlowFX EqA { get; set; } = new();
    public FlowFX EqB { get; set; } = new();
    public FlowFX FilterA { get; set; } = new();
    public FlowFX FilterB { get; set; } = new();
    /// <summary>The echo on this song (send, feedback, delay, dry), and the bass it takes out under it.</summary>
    public FlowFX EffectA { get; set; } = new();

    public (FlowFX A, FlowFX B) Fx => (
        new FlowFX
        {
            Gain = VolumeA,
            HighPass = Math.Max(EqA.HighPass, Math.Max(FilterA.HighPass, EffectA.HighPass)),
            LowPass = Lowest(EqA.LowPass, FilterA.LowPass),
            Dry = EffectA.Dry,
            EchoSend = EffectA.EchoSend,
            EchoFeedback = EffectA.EchoFeedback,
            EchoDelay = EffectA.EchoDelay,
        },
        new FlowFX
        {
            Gain = VolumeB,
            HighPass = Math.Max(EqB.HighPass, FilterB.HighPass),
            LowPass = Lowest(EqB.LowPass, FilterB.LowPass),
        });

    /// <summary>The lower of two low-pass corners, 0 meaning off.</summary>
    internal static float Lowest(float x, float y) => x <= 0 ? y : y <= 0 ? x : Math.Min(x, y);

    /// <summary>A high-pass for a bass level 0…1 (1: all the bass, 0: none below 220 Hz).</summary>
    public static float HighPassForBass(double level) => level >= 0.995 ? 0 : (float)(20 * Math.Pow(11, 1 - Math.Max(0, level)));

    /// <summary>A low-pass for how open the sound is, 0…1 (1: open, 0: closed down to 200 Hz).</summary>
    public static float LowPassForOpen(double level) => level >= 0.995 ? 0 : (float)(200 * Math.Pow(90, Math.Max(0, level)));

    /// <summary>How much of a song's own sound passes its filters, 0…1 (the editor's EQ and filter lines).</summary>
    public static float Level(FlowFX fx)
    {
        var level = 1f;
        if (fx.HighPass >= 20) level = Math.Min(level, Math.Max(0, 1 - MathF.Log(fx.HighPass / 20) / MathF.Log(11)));
        if (fx.LowPass >= 20 && fx.LowPass <= 19000) level = Math.Min(level, Math.Max(0, MathF.Log(fx.LowPass / 200) / MathF.Log(90)));
        return level;
    }
}
