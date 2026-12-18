using System.Text.Json.Serialization;

namespace OpenMusic.Core;

/// <summary>How one output sounded when it was last used: the volume (where the app has its own) and the equalizer.</summary>
public sealed class OutputSound
{
    [JsonPropertyName("volume")] public double? Volume { get; set; }
    [JsonPropertyName("equalizer")] public EqualizerSettings? Equalizer { get; set; }
    [JsonPropertyName("used")] public DateTimeOffset Used { get; set; }
}

/// <summary>
/// Remember per Output Device: headphones, speakers or a car each keep the volume and the equalizer they were last used
/// with. Switching to an output that was used before brings its sound back; a new one starts with what plays now. The
/// book lives in the settings, which save it along with the volume and the equalizer.
/// </summary>
/// <param name="setVolume">Null where the system keeps the volume per output itself (iPhone, Android).</param>
/// <param name="restored">After a sound was brought back: save, and hand the equalizer to the audio.</param>
public sealed class OutputMemory(
    Func<bool> isOn, Func<Dictionary<string, OutputSound>> book, Func<EqualizerSettings> equalizer,
    Func<double>? volume, Action<double>? setVolume, Action restored, Func<DateTimeOffset>? now = null)
{
    /// <summary>Outputs kept; the ones unused longest go first.</summary>
    public const int Kept = 16;

    private readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.UtcNow);
    private bool _restoring;

    /// <summary>The output playing now, as the platform names it; null before the first one is known.</summary>
    public string? Output { get; private set; }

    /// <summary>The output changed (or became known): its own sound comes back, if it had one.</summary>
    public void Switched(string output)
    {
        if (output == Output) return;
        Output = output;
        if (!isOn()) return;
        if (book().GetValueOrDefault(output) is not { } sound)
        {
            Note();
            return;
        }
        _restoring = true;
        try
        {
            if (setVolume is not null && sound.Volume is { } level) setVolume(Math.Clamp(level, 0, 1));
            if (sound.Equalizer is { } eq) CopyInto(eq, equalizer());
            restored();
        }
        finally
        {
            _restoring = false;
        }
        sound.Used = _now();
    }

    /// <summary>The volume or the equalizer changed: kept for the output playing now.</summary>
    public void Changed()
    {
        if (_restoring || Output is null || !isOn()) return;
        Note();
    }

    private void Note()
    {
        var all = book();
        var known = all.GetValueOrDefault(Output!);
        var level = volume?.Invoke();
        var eq = equalizer().Normalize();
        if (known is not null && known.Volume == level && known.Equalizer is { } same && same.IsOn == eq.IsOn && same.Preset == eq.Preset
            && same.Gains.SequenceEqual(eq.Gains))
        {
            return;
        }
        all[Output!] = new OutputSound { Volume = level, Equalizer = Copy(eq), Used = _now() };
        foreach (var old in all.OrderByDescending(p => p.Value.Used).Skip(Kept).Select(p => p.Key).ToList()) all.Remove(old);
    }

    private static EqualizerSettings Copy(EqualizerSettings from) => new() { IsOn = from.IsOn, Gains = [.. from.Gains], Preset = from.Preset };

    private static void CopyInto(EqualizerSettings from, EqualizerSettings into)
    {
        from.Normalize();
        into.IsOn = from.IsOn;
        into.Gains = [.. from.Gains];
        into.Preset = from.Preset;
    }
}
