namespace OpenMusic.Core;

/// <summary>
/// "When Someone Speaks": decides from how loud the chosen programs are whether the music goes down, and moves its gain
/// there and back. It goes down once something was heard for a moment (a click isn't speech), stays down through the
/// pauses between sentences, and comes back slowly, so it doesn't pump. No audio hardware here: the peaks and the time
/// are handed in.
/// </summary>
public sealed class SpeechDucking
{
    /// <summary>A peak (0…1) that counts as someone speaking, and the lower one that still does once they are.</summary>
    public const double StartPeak = 0.02, StayPeak = 0.01;
    /// <summary>Seconds of speech before the music goes down, and of quiet before it comes back.</summary>
    public const double Trigger = 0.15, Hold = 1.2;
    /// <summary>Time constants of the gain's way down and up, in seconds.</summary>
    public const double Attack = 0.09, Release = 0.45;
    /// <summary>The longest stretch one peak stands for: after a pause in reading, one peak must not count as a long one.</summary>
    private const double LongestPeak = 0.06;

    private double _heard, _quiet;

    /// <summary>The gain while someone speaks (0…1 of the listener's volume).</summary>
    public double LoweredTo { get; set; } = 0.35;

    /// <summary>Multiplies the player's volume: 1 as set, <see cref="LoweredTo"/> while someone speaks.</summary>
    public double Gain { get; private set; } = 1;

    public bool IsSpeaking { get; private set; }

    /// <summary>The gain is still on its way.</summary>
    public bool IsMoving => Gain != Target;

    private double Target => IsSpeaking ? Math.Clamp(LoweredTo, 0, 1) : 1;

    /// <param name="peak">The loudest chosen program right now, 0…1.</param>
    /// <param name="seconds">Since the last call.</param>
    public void Hear(double peak, double seconds)
    {
        var loud = double.IsFinite(peak) && peak >= (IsSpeaking ? StayPeak : StartPeak);
        if (IsSpeaking)
        {
            _quiet = loud ? 0 : _quiet + Math.Max(0, seconds);
            if (_quiet >= Hold) Stop();
            return;
        }
        // Speech has gaps between syllables: they take away slower than sound adds.
        var step = Math.Clamp(seconds, 0, LongestPeak);
        _heard = loud ? _heard + step : Math.Max(0, _heard - step / 2);
        if (_heard < Trigger) return;
        IsSpeaking = true;
        _quiet = 0;
    }

    /// <summary>Nobody is listened to any more (switched off, no program chosen): the gain goes back on its own way.</summary>
    public void Stop()
    {
        IsSpeaking = false;
        _heard = _quiet = 0;
    }

    /// <summary>Moves the gain on by <paramref name="seconds"/>. Returns whether it changed.</summary>
    public bool Step(double seconds)
    {
        var target = Target;
        if (Gain == target) return false;
        var constant = target < Gain ? Attack : Release;
        Gain += (target - Gain) * (1 - Math.Exp(-Math.Max(0, seconds) / constant));
        if (Math.Abs(Gain - target) < 0.004) Gain = target;
        return true;
    }

    /// <summary>Back to full volume at once: nothing plays, so nothing is heard of it.</summary>
    public void Reset()
    {
        Stop();
        Gain = 1;
    }
}

/// <summary>Which programs count as speech: Discord and TeamSpeak in all their editions, and any other by its name.</summary>
public static class SpeechPrograms
{
    public const string Discord = "discord", TeamSpeak = "teamspeak";

    public static IReadOnlyList<string> Default { get; } = [Discord, TeamSpeak];

    /// <summary>The choice a running program (its process name, without .exe) belongs to: a known one, or its own name.</summary>
    public static string ChoiceFor(string process) => process.ToLowerInvariant() switch
    {
        "discord" or "discordptb" or "discordcanary" or "discorddevelopment" => Discord,
        "teamspeak" or "ts3client_win64" or "ts3client_win32" => TeamSpeak,
        _ => process,
    };

    public static bool IsChosen(IEnumerable<string> chosen, string process)
    {
        var choice = ChoiceFor(process);
        return chosen.Any(c => string.Equals(c, choice, StringComparison.OrdinalIgnoreCase));
    }

    public static string Title(string choice) => choice switch { Discord => "Discord", TeamSpeak => "TeamSpeak", _ => choice };
}
