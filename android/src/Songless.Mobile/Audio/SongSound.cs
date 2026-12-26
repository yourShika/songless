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
    private bool _bands, _plain;
    private LetGone? _letGone;

    /// <summary>The effects at a place (s) of the song; null: none. Its <see cref="FlowFX.Gain"/> is applied here.</summary>
    public Func<double, FlowFX>? Mix { get => Volatile.Read(ref _mix); set => Volatile.Write(ref _mix, value); }
    /// <summary>The transition's listener for this song (<see cref="FlowListener"/>): told its sound after the effects, and
    /// the next song turned up by what it says. Null: nobody listens.</summary>
    public FlowHearing? Hearing { get => Volatile.Read(ref _hearing); set => Volatile.Write(ref _hearing, value); }
    /// <summary>The mix is Flow Experimental's: its bands and the listener's lift may lead over full, where 16 bits would
    /// clip, so the song is held just under it (<see cref="Limit"/>). Flow Classic sounds as it always did. Taken back
    /// after the <see cref="Mix"/>, never before it.</summary>
    public bool HoldsUnderFull { get => Volatile.Read(ref _bands); set => Volatile.Write(ref _bands, value); }
    /// <summary>Counts on while sound comes through.</summary>
    public long Blocks => Interlocked.Read(ref _blocks);
    /// <summary>The last block went through untouched: no filter, no volume of a transition, no equalizer.</summary>
    public bool IsPlain => Volatile.Read(ref _plain);
    /// <summary>Where in the song the next sample is.</summary>
    public double Position => Volatile.Read(ref _position);
    public int Rate => _rate;

    // MARK: Silence before the song

    /// <summary>The longest packet there is with room to spare (s): AAC has 23 ms, at half the rate 46, MP3 26, Opus 20.</summary>
    private const double Packet = 0.08;

    /// <summary>From the jump to <paramref name="at"/> on, this much silence (s of the song's time) comes before the song.
    /// UI thread, before the jump. The player goes on at its next whole buffer, up to 0.1 s after the place it was sent to:
    /// the silence grows by that. In a compressed song it goes on with the packet the place lies in instead, up to
    /// <see cref="Packet"/> before it: the silence shrinks by that. Where it is told to go on before that, the silence isn't
    /// used up.</summary>
    public void ArmSilence(double seconds, double at)
    {
        Volatile.Write(ref _armedAt, at);
        Interlocked.Exchange(ref _armed, (long)(seconds * 1_000_000));
    }

    /// <summary>The song is sent elsewhere before that silence began: none comes there. UI thread, before the jump.</summary>
    public void Disarm() => Interlocked.Exchange(ref _armed, 0);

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

    // MARK: Cut short

    /// <summary>How long the sound takes from a mix that was taken away back to the song as it is (s).</summary>
    private const double GlideTime = 0.08;

    private sealed record LetGone(FlowFX From, double At);
    // The audio thread's: what the mix last said, and what the sound glides back from.
    private FlowFX _held = FlowFX.Neutral, _glideFrom;
    private double _glideAt;
    private bool _gliding;

    /// <summary>The transition is cut short and the song sent to where it is heard (<paramref name="at"/>), because it is
    /// worked out ahead with the mix still in it: from there it glides back to itself instead of standing there at once.
    /// UI thread, before that jump. Without a jump, taking the <see cref="Mix"/> away does the same.</summary>
    public void LetGo(double at)
    {
        if (Mix is { } mix) Volatile.Write(ref _letGone, new LetGone(mix(at), at));
        Mix = null;
    }

    /// <summary>Another song comes on: nothing of the last one's transition goes on into it. UI thread.</summary>
    public void Forget()
    {
        (Mix, Hearing, HoldsUnderFull) = (null, null, false);
        Volatile.Write(ref _letGone, null);
    }

    private void GlideFrom(FlowFX fx, double at) => (_glideFrom, _glideAt, _gliding) = (fx, at, true);

    /// <summary>On the way from <paramref name="fx"/> to the untouched song, 0…1; levels and corners as the ear counts them
    /// (the iPhone's FlowFX.glide).</summary>
    public static FlowFX Glide(FlowFX fx, double part)
    {
        var p = (float)Math.Clamp(part, 0, 1);
        if (p >= 1) return FlowFX.Neutral;
        float Level(float level) => level >= 1 ? 1 : MathF.Pow(Math.Max((float)FlowShaper.Floor, level), 1 - p);
        return fx with
        {
            Gain = fx.Gain + (1 - fx.Gain) * p,
            Dry = fx.Dry + (1 - fx.Dry) * p,
            HighPass = fx.HighPass >= 20 ? fx.HighPass * MathF.Pow(20 / fx.HighPass, p) : 0,
            LowPass = fx.LowPass >= 20 ? fx.LowPass * MathF.Pow(Math.Max(1, 20_000 / fx.LowPass), p) : 0,
            EchoSend = fx.EchoSend * (1 - p),
            Tone = new FlowTone(Level(fx.Tone.Bass), Level(fx.Tone.LowMid), Level(fx.Tone.Mid), Level(fx.Tone.Presence), Level(fx.Tone.Air)),
            Width = fx.Width + (1 - fx.Width) * p,
            Body = fx.Body + (1 - fx.Body) * p,
            Room = fx.Room * (1 - p),
        };
    }

    // MARK: Under full

    private const float Full = 32767f / 32768f;
    /// <summary>Back up by a tenth of a dB a step: 17 dB a second, slow enough not to be heard.</summary>
    private static readonly float LimitRelease = MathF.Pow(10, 0.1f / 20);
    private float _limit = 1;
    private bool _limits;

    /// <summary>Turns a step down that would clip, by just so much, and lets go slowly. Below full nothing is touched.
    /// Once the transition is over (<see cref="_limits"/>) it only lets go: a loud equalizer is the listener's own.</summary>
    private void Limit(Span<float> samples, int channels)
    {
        float peak = 0, over = Full / _limit;
        var first = -1;
        for (var i = 0; i < samples.Length; i++)
        {
            var level = Math.Abs(samples[i]);
            if (level > over && first < 0) first = i / channels;
            if (level > peak) peak = level;
        }
        var most = _limits && peak > Full ? Full / peak : 1;
        if (_limit == 1 && most == 1) return;
        var to = Math.Min(most, _limit * LimitRelease);
        var frames = samples.Length / channels;
        // Down before the sample that would clip, up over the whole step.
        var ramp = to < _limit ? Math.Max(0, first) : frames;
        for (var f = 0; f < frames; f++)
        {
            var gain = f < ramp ? _limit + (to - _limit) * f / ramp : to;
            for (var c = 0; c < channels; c++) samples[f * channels + c] *= gain;
        }
        _limit = to;
    }

    // MARK: The song

    /// <summary>The sound goes on at <paramref name="position"/> (s): after a jump the filters start clean, after a mere
    /// change of tempo they go on as they were.</summary>
    public void Continue(int rate, int channels, double position)
    {
        var late = position - Volatile.Read(ref _armedAt);
        var armed = Interlocked.Read(ref _armed) != 0 && late < 0.25 && late > -Packet;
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
            Volatile.Write(ref _letGone, null);
            return;
        }
        else
        {
            _eq.Reset();
            _vocals?.Reset();
            _flow!.Reset();
        }
        Volatile.Write(ref _position, position);
        (_held, _gliding, _limit) = (FlowFX.Neutral, false, 1);
        if (Interlocked.Exchange(ref _letGone, null) is { } left && Mix is null && Math.Abs(position - left.At) < 0.3) GlideFrom(left.From, position);
        _gain = Mix is { } mix ? mix(position).Gain : _gliding ? _glideFrom.Gain : 1;
        Interlocked.Exchange(ref _silent, 0);
        Interlocked.Exchange(ref _silence, armed ? (long)(Math.Max(0, Interlocked.Read(ref _armed) / 1e6 + late) * rate) : 0);
        _arrived = armed;
    }

    /// <summary>16-bit samples, interleaved.</summary>
    public void Process(ReadOnlySpan<short> input, Span<short> output)
    {
        Interlocked.Increment(ref _blocks);
        Begun();
        // Before the mix: the engine takes that away first, so this is never the one of a mix that is gone.
        var holds = HoldsUnderFull;
        var mix = Mix;
        var eq = SharedSound.Equalizer;
        var vocals = SharedSound.ReduceVocals;
        var channels = Math.Max(1, _channels);
        var frames = input.Length / channels;
        if (_eq is null || (mix is null && !_gliding && _gain == 1 && _limit == 1 && FlowProcessor.IsNeutral(_held) && _flow?.IsSwitching != true && !_eq.WouldProcess(eq) && _vocals?.WouldProcess(vocals) != true))
        {
            input.CopyTo(output);
            _limits = false;
            Volatile.Write(ref _plain, true);
            Volatile.Write(ref _position, _position + frames / (double)Math.Max(1, _rate));
            return;
        }
        Volatile.Write(ref _plain, false);
        if (mix is not null) (_gliding, _limits) = (false, holds);
        // Taken away with the song still filtered or thinner: back to itself, not in one step. A mere volume (a crossfade)
        // comes back by itself below.
        else if (!_gliding && !FlowProcessor.IsNeutral(_held)) GlideFrom(_held, _position);
        // The last of the transition is out: held no longer, also where the equalizer keeps the song from passing untouched.
        else if (!_gliding && _flow?.IsSwitching != true) _limits = false;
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
            var fx = mix?.Invoke(end) ?? (_gliding ? Glide(_glideFrom, (end - _glideAt) / GlideTime) : FlowFX.Neutral);
            _held = mix is null ? FlowFX.Neutral : fx;
            var glides = mix is not null || _gliding;
            if (_gliding && end - _glideAt >= GlideTime) _gliding = false;
            var hearing = Hearing;
            _flow!.Process(samples, fx);
            if (fx.Gain != 1 || _gain != 1)
            {
                // Without a mix the volume comes back softly, not with a click.
                var wanted = !glides ? Math.Min(1, _gain + count / (0.03f * _rate)) : fx.Gain;
                var step = (wanted - _gain) / count;
                for (var f = 0; f < count; f++)
                {
                    _gain += step;
                    for (var c = 0; c < channels; c++) samples[f * channels + c] *= _gain;
                }
                _gain = wanted;
            }
            if (mix is null) _flow.ListenOn(samples, _position, hearing);
            else _flow.Listen(samples, _position, hearing?.Listener, hearing?.Incoming ?? false);
            if (_limits || _limit != 1) Limit(samples, channels);
            var to = output.Slice(at * channels, count * channels);
            for (var i = 0; i < to.Length; i++) to[i] = (short)Math.Clamp(MathF.Round(samples[i] * 32768f), short.MinValue, short.MaxValue);
            Volatile.Write(ref _position, end);
        }
    }

    public static Span<short> Shorts(Span<byte> bytes) => MemoryMarshal.Cast<byte, short>(bytes);
}
