using System.Runtime.InteropServices;
using OpenMusic.Core;

namespace Songless.Mobile.Audio;

/// <summary>What every song goes through: the equalizer and karaoke's Reduce Vocals. Written on the UI thread, read on
/// the players' audio threads.</summary>
public static class SharedSound
{
    private static ulong _equalizer;
    private static float _vocals;

    /// <summary>The equalizer, packed (<see cref="EqualizerSettings.Pack"/>); 0 is off.</summary>
    public static ulong Equalizer { get => Volatile.Read(ref _equalizer); set => Volatile.Write(ref _equalizer, value); }
    /// <summary>How much of the voice is taken out, 0…1.</summary>
    public static float ReduceVocals { get => Volatile.Read(ref _vocals); set => Volatile.Write(ref _vocals, value); }
}

/// <summary>
/// One player's sound on its way out: Reduce Vocals, the equalizer, and what a transition does to the song (filters,
/// echo, volume). A transition is told by the place in the song, not by the clock: what is worked out here is heard a
/// moment later, and by its place it is right all the same. It can also hold a song back behind silence, to the sample,
/// which is how two songs meet on a beat (and two devices on a moment).
/// With nothing to do the sound passes untouched, bit for bit. Everything but <see cref="Mix"/> and the silence is for
/// the audio thread only.
/// </summary>
public sealed class SongSound
{
    /// <summary>How finely a transition is followed, in frames (about 5 ms).</summary>
    private const int Step = 256;

    private EqualizerProcessor? _eq;
    private VocalReductionProcessor? _vocals;
    private FlowProcessor? _flow;
    private int _rate, _channels;
    private double _position, _armedAt;
    private float _gain = 1;
    private float[] _samples = [];
    private Func<double, FlowFX>? _mix;
    private FlowHearing? _hearing;
    private long _silence, _silent, _armed, _blocks;

    /// <summary>The effects at a place (s) of the song; null: none. Its <see cref="FlowFX.Gain"/> is applied here.</summary>
    public Func<double, FlowFX>? Mix { get => Volatile.Read(ref _mix); set => Volatile.Write(ref _mix, value); }
    /// <summary>The transition's listener for this song (<see cref="FlowListener"/>): told its sound after the effects, and
    /// the next song turned up by what it says. Null: nobody listens.</summary>
    public FlowHearing? Hearing { get => Volatile.Read(ref _hearing); set => Volatile.Write(ref _hearing, value); }
    /// <summary>Counts on while sound comes through.</summary>
    public long Blocks => Interlocked.Read(ref _blocks);
    /// <summary>Where in the song the next sample is.</summary>
    public double Position => Volatile.Read(ref _position);
    public int Rate => _rate;

    // MARK: Silence before the song

    /// <summary>From the jump to <paramref name="at"/> on, this much silence (s of the song's time) comes before the song.
    /// UI thread, before the jump. The player goes on at its next whole buffer, up to 0.1 s after the place it was sent to:
    /// the silence grows by that. Where it is told to go on before that, the silence isn't used up.</summary>
    public void ArmSilence(double seconds, double at)
    {
        Volatile.Write(ref _armedAt, at);
        Interlocked.Exchange(ref _armed, (long)(seconds * 1_000_000));
    }

    /// <summary>The last jump went to where silence is armed for. Audio thread.</summary>
    private bool _arrived;

    /// <summary>Changes how long the silence is in all, while it lasts. False: the song has begun already.</summary>
    public bool SetSilence(double seconds)
    {
        var frames = (long)(seconds * _rate);
        if (Interlocked.Read(ref _silent) >= Math.Min(frames, Interlocked.Read(ref _silence))) return false;
        Interlocked.Exchange(ref _silence, frames);
        return true;
    }

    /// <summary>The silence in all, as it was given (s).</summary>
    public double Silence => _rate == 0 ? 0 : Interlocked.Read(ref _silence) / (double)_rate;

    /// <summary>Something is put out from where the silence was armed for: from here on it's used up. Not before: the player
    /// says the start of the song for being emptied too, and may still be on its way past another place.</summary>
    private void Begun()
    {
        if (!_arrived) return;
        _arrived = false;
        Interlocked.Exchange(ref _armed, 0);
    }

    /// <summary>How many frames of silence to put out next, at most <paramref name="most"/>; they count as given.</summary>
    public int TakeSilence(int most)
    {
        var left = Interlocked.Read(ref _silence) - Interlocked.Read(ref _silent);
        if (left <= 0) return 0;
        Begun();
        var frames = (int)Math.Min(left, most);
        Interlocked.Add(ref _silent, frames);
        return frames;
    }

    // MARK: The song

    /// <summary>The sound goes on at <paramref name="position"/> (s): after a jump the filters start clean, after a mere
    /// change of tempo they go on as they were.</summary>
    public void Continue(int rate, int channels, double position)
    {
        var late = position - Volatile.Read(ref _armedAt);
        var armed = Interlocked.Read(ref _armed) != 0 && late is > -0.002 and < 0.25;
        if (rate != _rate || channels != _channels || _eq is null)
        {
            (_rate, _channels) = (rate, channels);
            _eq = new EqualizerProcessor(rate, channels);
            _vocals = channels == 2 ? new VocalReductionProcessor(rate, 2) : null;
            _flow = new FlowProcessor(rate, channels);
        }
        else if (Math.Abs(position - _position) < 0.03 && !armed)
        {
            Volatile.Write(ref _position, position);
            return;
        }
        else
        {
            _eq.Reset();
            _vocals?.Reset();
            _flow!.Reset();
        }
        Volatile.Write(ref _position, position);
        _gain = Mix is { } mix ? mix(position).Gain : 1;
        Interlocked.Exchange(ref _silent, 0);
        Interlocked.Exchange(ref _silence, armed ? (long)((Interlocked.Read(ref _armed) / 1e6 + late) * rate) : 0);
        _arrived = armed;
    }

    /// <summary>16-bit samples, interleaved.</summary>
    public void Process(ReadOnlySpan<short> input, Span<short> output)
    {
        Interlocked.Increment(ref _blocks);
        Begun();
        var mix = Mix;
        var eq = SharedSound.Equalizer;
        var vocals = SharedSound.ReduceVocals;
        var channels = Math.Max(1, _channels);
        var frames = input.Length / channels;
        if (_eq is null || (mix is null && Hearing is null && _gain == 1 && _flow?.IsSwitching != true && !_eq.WouldProcess(eq) && _vocals?.WouldProcess(vocals) != true))
        {
            input.CopyTo(output);
            Volatile.Write(ref _position, _position + frames / (double)Math.Max(1, _rate));
            return;
        }
        if (_samples.Length < Step * channels) _samples = new float[Step * channels];
        for (var at = 0; at < frames; at += Step)
        {
            var count = Math.Min(Step, frames - at);
            var from = input.Slice(at * channels, count * channels);
            var samples = _samples.AsSpan(0, from.Length);
            for (var i = 0; i < from.Length; i++) samples[i] = from[i] / 32768f;
            if (_vocals?.WouldProcess(vocals) == true) _vocals.Process(samples, vocals);
            if (_eq.WouldProcess(eq)) _eq.Process(samples, eq);
            var end = _position + count / (double)_rate;
            var fx = mix?.Invoke(end) ?? FlowFX.Neutral;
            var hearing = Hearing;
            _flow!.Process(samples, fx);
            if (fx.Gain != 1 || _gain != 1)
            {
                // Without a mix the volume comes back softly, not with a click.
                var wanted = mix is null ? Math.Min(1, _gain + count / (0.03f * _rate)) : fx.Gain;
                var step = (wanted - _gain) / count;
                for (var f = 0; f < count; f++)
                {
                    _gain += step;
                    for (var c = 0; c < channels; c++) samples[f * channels + c] *= _gain;
                }
                _gain = wanted;
            }
            _flow.Listen(samples, _position, hearing?.Listener, hearing?.Incoming ?? false);
            var to = output.Slice(at * channels, count * channels);
            for (var i = 0; i < to.Length; i++) to[i] = (short)Math.Clamp(MathF.Round(samples[i] * 32768f), short.MinValue, short.MaxValue);
            Volatile.Write(ref _position, end);
        }
    }

    public static Span<short> Shorts(Span<byte> bytes) => MemoryMarshal.Cast<byte, short>(bytes);
}
