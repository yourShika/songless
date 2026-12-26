using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using OpenMusic.Core;
using Windows.Foundation.Collections;
using Windows.Media;
using Windows.Media.Effects;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;
using WinRT;

namespace OpenMusic.App.Services;

/// <summary>
/// Settings › Equalizer in the audio itself: an <see cref="IBasicAudioEffect"/> on both of the engine's MediaPlayers
/// (<see cref="Attach"/>), running <see cref="EqualizerProcessor"/> on every block. It reaches everything MediaPlayer
/// plays (YouTube Music, SoundCloud, downloads), not Spotify, which plays in the Spotify app (Connect).
/// <para>Activation: MediaPlayer activates effects by class name through WinRT. An unpackaged app declares the class in
/// its manifest (app.manifest: Songless.Equalizer in SonglessEq.dll), and WinRT calls that DLL's
/// DllGetActivationFactory. SonglessEq.dll (written at build time, Interop/EqualizerShimTask.cs) returns the pointer
/// the app stores in its exported word at launch: <see cref="EqualizerFactory"/>, so the effect is this app's own C#
/// in this process' runtime, and its settings are one shared word (<see cref="Bits"/>). If any of this fails (the DLL
/// missing, activation refused), the effect is never attached: an effect MediaPlayer can't create fails the song.</para>
/// <para>MediaPlayer binds effects when it opens a source, so the effect is attached for good and the switch is
/// inside it: off, it returns each block untouched (the input block is the output, <see cref="EqualizerEffect.UseInputFrameForOutput"/>),
/// and it lists the decoders' own formats (float and 16/24/32-bit PCM at the usual rates) so that nothing is converted
/// for it either. Changes apply within a block, also mid-song.</para>
/// </summary>
public static class EqualizerHost
{
    public const string ClassId = "Songless.Equalizer";
    private static long _bits = (long)Equalizer.Pack(false, new double[Equalizer.BandCount]);
    private static readonly Lazy<bool> Ready = new(Start);

    /// <summary>The effect can be created (decided once, at the first player).</summary>
    public static bool IsAvailable => Ready.Value;

    /// <summary>The settings as the audio threads read them (<see cref="Equalizer.Pack"/>).</summary>
    public static ulong Bits => (ulong)Volatile.Read(ref _bits);

    /// <summary><c>OPENMUSIC_EQ_METER=1</c>: each effect logs its level in and out once a second (checks and support).</summary>
    internal static readonly bool Metering = LaunchEnvironment.Get("OPENMUSIC_EQ_METER") == "1";

    public static void Publish(EqualizerSettings settings) => Volatile.Write(ref _bits, (long)settings.Pack());

    /// <summary>Puts the equalizer on <paramref name="player"/> (from its next source on, for good), with Flow's effects
    /// for that player (<see cref="FlowHost.Control"/> of <paramref name="flowSlot"/>).</summary>
    public static void Attach(MediaPlayer player, int flowSlot)
    {
        if (!IsAvailable) return;
        try
        {
            player.AddAudioEffect(ClassId, false, new PropertySet { [FlowHost.SlotKey] = flowSlot });
        }
        catch (Exception e)
        {
            Log.Error("equalizer: couldn't attach", e);
        }
    }

    private static bool Start()
    {
        if (LaunchEnvironment.Get("OPENMUSIC_NO_EQ") == "1")
        {
            Log.Info("equalizer: off (OPENMUSIC_NO_EQ)");
            return false;
        }
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "SonglessEq.dll");
            if (!NativeLibrary.TryLoad(path, out var shim) || !NativeLibrary.TryGetExport(shim, "SonglessEqFactory", out var word))
            {
                Log.Info("equalizer: unavailable (no SonglessEq.dll)");
                return false;
            }
            Marshal.WriteIntPtr(word, EqualizerFactory.Instance);
            var hr = Probe(out var factory);
            if (hr != 0 || factory != EqualizerFactory.Instance)
            {
                Log.Info($"equalizer: unavailable (activation: 0x{hr:X8})");
                return false;
            }
            Log.Info("equalizer: ready");
            return true;
        }
        catch (Exception e)
        {
            Log.Error("equalizer: unavailable", e);
            return false;
        }
    }

    /// <summary>Asks WinRT for the class's factory, as MediaPlayer will.</summary>
    private static unsafe int Probe(out IntPtr factory)
    {
        factory = 0;
        var hr = WindowsCreateString(ClassId, (uint)ClassId.Length, out var name);
        if (hr != 0) return hr;
        try
        {
            var iid = new Guid("00000035-0000-0000-C000-000000000046"); // IActivationFactory
            return RoGetActivationFactory(name, &iid, out factory);
        }
        finally
        {
            WindowsDeleteString(name);
        }
    }

    private static readonly Guid ByteAccessIid = new("5b0d3235-4dba-4d44-865e-8f1d0e4fd04d");

    /// <summary>The bytes behind a locked audio buffer (IMemoryBufferByteAccess).</summary>
    internal static unsafe byte* Bytes(Windows.Foundation.IMemoryBufferReference reference, out uint capacity)
    {
        var unknown = ((IWinRTObject)reference).NativeObject.ThisPtr;
        var iid = ByteAccessIid;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, in iid, out var access));
        try
        {
            byte* data;
            uint size;
            var getBuffer = (delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, int>)(*(void***)access)[3];
            Marshal.ThrowExceptionForHR(getBuffer(access, &data, &size));
            capacity = size;
            return data;
        }
        finally
        {
            Marshal.Release(access);
        }
    }

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string source, uint length, out IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern unsafe int RoGetActivationFactory(IntPtr classId, Guid* iid, out IntPtr factory);
}

/// <summary>
/// The class factory WinRT gets from SonglessEq.dll: a bare IActivationFactory whose ActivateInstance makes an
/// <see cref="EqualizerEffect"/>. It lives as long as the process (AddRef and Release count nothing).
/// </summary>
internal static unsafe class EqualizerFactory
{
    public static readonly IntPtr Instance = Make();

    private static readonly Guid IUnknown = new("00000000-0000-0000-C000-000000000046");
    private static readonly Guid IInspectable = new("AF86E2E0-B12D-4c6a-9C5A-D7AA65101E90");
    private static readonly Guid IActivationFactory = new("00000035-0000-0000-C000-000000000046");
    private static readonly Guid IAgileObject = new("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90");

    private static IntPtr Make()
    {
        var vtable = (void**)NativeMemory.Alloc(7, (nuint)sizeof(void*));
        vtable[0] = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&QueryInterface;
        vtable[1] = (delegate* unmanaged[Stdcall]<IntPtr, uint>)&AddRefOrRelease;
        vtable[2] = (delegate* unmanaged[Stdcall]<IntPtr, uint>)&AddRefOrRelease;
        vtable[3] = (delegate* unmanaged[Stdcall]<IntPtr, uint*, Guid**, int>)&GetIids;
        vtable[4] = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&GetRuntimeClassName;
        vtable[5] = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)&GetTrustLevel;
        vtable[6] = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&ActivateInstance;
        var instance = (void**)NativeMemory.Alloc(1, (nuint)sizeof(void*));
        *instance = vtable;
        return (IntPtr)instance;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int QueryInterface(IntPtr self, Guid* iid, IntPtr* result)
    {
        if (*iid == IUnknown || *iid == IInspectable || *iid == IActivationFactory || *iid == IAgileObject)
        {
            *result = self;
            return 0;
        }
        *result = 0;
        return unchecked((int)0x80004002); // E_NOINTERFACE
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint AddRefOrRelease(IntPtr self) => 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetIids(IntPtr self, uint* count, Guid** iids)
    {
        *count = 0;
        *iids = null;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetRuntimeClassName(IntPtr self, IntPtr* name)
    {
        *name = 0;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetTrustLevel(IntPtr self, int* level)
    {
        *level = 0; // BaseTrust
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int ActivateInstance(IntPtr self, IntPtr* instance)
    {
        try
        {
            *instance = MarshalInspectable<object>.FromManaged(new EqualizerEffect());
            return 0;
        }
        catch (Exception e)
        {
            Log.Error("equalizer: couldn't make the effect", e);
            *instance = 0;
            return e.HResult;
        }
    }
}

/// <summary>One stream's equalizer in MediaPlayer's pipeline (made per song and player by <see cref="EqualizerFactory"/>),
/// and after it Flow's filters and echo for that player (<see cref="FlowHost"/>; neutral, they leave the block alone).
/// Called on Media Foundation's threads.</summary>
public sealed partial class EqualizerEffect : IBasicAudioEffect
{
    private enum SampleFormat { None, Float32, Int16, Int24, Int32 }

    private EqualizerProcessor? _eq;
    private FlowProcessor? _flow;
    private FlowDelay? _delay;
    private FlowLimiter? _limiter;
    /// <summary>Karaoke's Reduce Vocals, before the equalizer (as on the iPhone): the engine's players only, stereo only.</summary>
    private VocalReductionProcessor? _vocals;
    /// <summary>"Pitch follows the tempo" (<see cref="PitchHost"/>), before everything else.</summary>
    private PitchProcessor? _pitch;
    /// <summary>The player's Flow settings (from the configuration <see cref="EqualizerHost.Attach"/> passed).</summary>
    private FlowFXControl? _flowControl;
    private int _slot = -1;
    private double _sampleRate;
    private SampleFormat _format;
    private float[] _scratch = [];
    private Meter? _meter;

    /// <summary>The block is changed in place, and when the equalizer is off it isn't touched at all.</summary>
    public bool UseInputFrameForOutput => true;

    /// <summary>
    /// What decoders hand out (float, and 16, 24 and 32-bit PCM, at the usual rates, stereo, mono and surround), so a
    /// stream reaches the effect as it was decoded. Media Foundation converts anything else to the first entry.
    /// </summary>
    public IReadOnlyList<AudioEncodingProperties> SupportedEncodingProperties
    {
        get
        {
            var list = new List<AudioEncodingProperties>(192);
            foreach (var bits in new uint[] { 32, 16, 24 })
                foreach (var channels in new uint[] { 2, 1, 6, 8 })
                    foreach (var rate in new uint[] { 48000, 44100, 32000, 24000, 22050, 16000, 11025, 8000, 88200, 96000, 176400, 192000 })
                    {
                        var p = AudioEncodingProperties.CreatePcm(rate, channels, bits);
                        p.Subtype = bits == 32 ? MediaEncodingSubtypes.Float : MediaEncodingSubtypes.Pcm;
                        list.Add(p);
                    }
            foreach (var channels in new uint[] { 2, 1 })
                foreach (var rate in new uint[] { 48000, 44100 })
                    list.Add(AudioEncodingProperties.CreatePcm(rate, channels, 32)); // 32-bit integer PCM
            return list;
        }
    }

    public void SetEncodingProperties(AudioEncodingProperties properties)
    {
        var isFloat = properties.Subtype.Equals(MediaEncodingSubtypes.Float, StringComparison.OrdinalIgnoreCase);
        var isPcm = properties.Subtype.Equals(MediaEncodingSubtypes.Pcm, StringComparison.OrdinalIgnoreCase);
        _format = (isFloat, isPcm, properties.BitsPerSample) switch
        {
            (true, _, 32) => SampleFormat.Float32,
            (_, true, 16) => SampleFormat.Int16,
            (_, true, 24) => SampleFormat.Int24,
            (_, true, 32) => SampleFormat.Int32,
            _ => SampleFormat.None,
        };
        _eq = _format == SampleFormat.None ? null : new EqualizerProcessor(properties.SampleRate, (int)properties.ChannelCount);
        _flow = _format == SampleFormat.None ? null : new FlowProcessor(properties.SampleRate, (int)properties.ChannelCount);
        _delay = _format == SampleFormat.None ? null : new FlowDelay(properties.SampleRate, (int)properties.ChannelCount);
        _vocals = _format == SampleFormat.None || properties.ChannelCount != 2 ? null : new VocalReductionProcessor(properties.SampleRate, 2);
        _limiter = _format is SampleFormat.None or SampleFormat.Float32 ? null : new FlowLimiter(properties.SampleRate, (int)properties.ChannelCount);
        _pitch = null;
        _sampleRate = properties.SampleRate;
        _meter = EqualizerHost.Metering ? new Meter(properties.SampleRate * Math.Max(1, properties.ChannelCount), _slot) : null;
        Log.Info($"equalizer: effect on {properties.Subtype} {properties.BitsPerSample}-bit {properties.SampleRate} Hz, {properties.ChannelCount} ch, player {_slot}"
            + (_format == SampleFormat.None ? " (passes it through)" : ""));
    }

    public unsafe void ProcessFrame(ProcessAudioFrameContext context)
    {
        var control = _flowControl;
        control?.CountBlock();
        if (_eq is not { } eq) return;
        var bits = EqualizerHost.Bits;
        var meter = _meter;
        // Flow's effects while a transition asks for any (the processor also clears its filters once they're neutral).
        FlowFX? fx = control is { IsActive: true } ? control.Current : null;
        // Also while its filters are still going out (over 15 ms, longer than some blocks).
        if (fx is null && (_flowBusy || _flow is { IsSwitching: true })) fx = FlowFX.Neutral;
        _flowBusy = control is { IsActive: true };
        // A transition mixes by the place in the song: this block is heard more than a second from now.
        var at = context.InputFrame.RelativeTime?.TotalSeconds;
        if (at is { } from) control?.Reached(from + (context.InputFrame.Duration?.TotalSeconds ?? 0));
        var mix = at is null ? null : control?.Mix;
        if (_mixed && mix is null)
        {
            _flow?.FullVolume();
            fx ??= FlowFX.Neutral;
        }
        _mixed = mix is not null;
        if (_fresh && mix is not null) _flow?.StartAt(mix(at!.Value - control!.Delay));
        _fresh = false;
        var amount = VocalReduction.Amount;
        var vocals = _slot is 0 or 1 && _vocals is { } v && v.WouldProcess(amount) ? v : null;
        var factor = PitchHost.Factor(_slot);
        if (factor != 1) _pitch ??= new PitchProcessor(_sampleRate, eq.Channels);
        var pitch = _pitch is { } p && p.WouldProcess(factor) ? p : null;
        var delayed = control is { Delay: > 0 } or { Jumps: true } || _delay is { IsJumping: true };
        if (_delayed && !delayed) _delay?.Reset();
        _delayed = delayed;
#if DEBUG
        var probe = at is null ? null : FlowProbe.Current;
        if (probe is null)
#endif
        if (meter is null && !eq.WouldProcess(bits) && fx is null && vocals is null && pitch is null && !delayed && mix is null) return;
        using var buffer = context.InputFrame.LockBuffer(AudioBufferAccessMode.ReadWrite);
        using var reference = buffer.CreateReference();
        var data = EqualizerHost.Bytes(reference, out var capacity);
        var bytes = (int)Math.Min(buffer.Length, capacity);
        switch (_format)
        {
            case SampleFormat.Float32:
            {
                var samples = new Span<float>(data, bytes / 4);
                meter?.Add(samples, input: true);
#if DEBUG
                probe?.Add(_slot, 0, at!.Value, samples, eq.Channels, _sampleRate);
#endif
                if (delayed) _delay?.Process(samples, control!, at ?? double.NaN);
                pitch?.Process(samples, factor);
                vocals?.Process(samples, amount);
                eq.Process(samples, bits);
                if (mix is not null) _flow?.Process(samples, at!.Value - control!.Delay, mix, control.Hearing?.Listener, control.Hearing?.Incoming ?? false);
                else if (fx is { } flowFx)
                {
                    _flow?.Process(samples, flowFx);
                    // Turned up by a transition's listener: back to its own level.
                    var place = (at ?? 0) - (control?.Delay ?? 0);
                    _flow?.Listen(samples, place, control?.Hearing?.After(place), true);
                }
                meter?.Add(samples, input: false);
#if DEBUG
                probe?.Add(_slot, 1, at!.Value, samples, eq.Channels, _sampleRate);
#endif
                break;
            }
            default:
                RunInteger(eq, bits, fx, vocals, amount, meter, data, bytes, pitch, factor, delayed, mix, at ?? 0);
                break;
        }
        meter?.Report(bits, fx);
    }

    /// <summary>Flow's effects ran on the last block (so a neutral block after them still resets the filters).</summary>
    private bool _flowBusy;
    private bool _delayed, _mixed;
    /// <summary>Nothing was heard before the next block (a seek).</summary>
    private bool _fresh = true;

    /// <summary>Integer PCM: through float and back, clipped to the format's range.</summary>
    private unsafe void RunInteger(EqualizerProcessor eq, ulong bits, FlowFX? fx, VocalReductionProcessor? vocals, float amount, Meter? meter, byte* data, int bytes,
        PitchProcessor? pitch, double factor, bool delayed, Func<double, FlowFX>? mix, double at)
    {
        var format = _format;
        var count = bytes / (format == SampleFormat.Int16 ? 2 : format == SampleFormat.Int24 ? 3 : 4);
        if (_scratch.Length < count) _scratch = new float[count];
        var samples = _scratch.AsSpan(0, count);
        for (var i = 0; i < count; i++)
            samples[i] = format switch
            {
                SampleFormat.Int16 => ((short*)data)[i] / 32768f,
                SampleFormat.Int24 => Read24(data + 3 * i) / 8388608f,
                _ => (float)(((int*)data)[i] / 2147483648.0),
            };
        meter?.Add(samples, input: true);
#if DEBUG
        FlowProbe.Current?.Add(_slot, 0, at, samples, eq.Channels, _sampleRate);
#endif
        var changed = delayed && _delay is { } delay && delay.Process(samples, _flowControl!, at);
        changed |= pitch?.Process(samples, factor) ?? false;
        changed |= vocals?.Process(samples, amount) ?? false;
        changed |= eq.Process(samples, bits);
        if (mix is not null && _flow is { } mixer)
        {
            var hearing = _flowControl!.Hearing;
            mixer.Process(samples, at - _flowControl.Delay, mix, hearing?.Listener, hearing?.Incoming ?? false);
            // Float goes on to the mixer with room above full scale; this format would cut the peaks off.
            if (hearing is { Limits: true }) _limiter?.Process(samples);
            changed = true;
        }
        else if (fx is { } flowFx && _flow is { } flow)
        {
            changed |= flow.Process(samples, flowFx);
            var place = at - (_flowControl?.Delay ?? 0);
            changed |= flow.Listen(samples, place, _flowControl?.Hearing?.After(place), true);
        }
        meter?.Add(samples, input: false);
#if DEBUG
        FlowProbe.Current?.Add(_slot, 1, at, samples, eq.Channels, _sampleRate);
#endif
        if (!changed) return;
        for (var i = 0; i < count; i++)
        {
            var v = samples[i];
            switch (format)
            {
                case SampleFormat.Int16: ((short*)data)[i] = (short)Math.Clamp(MathF.Round(v * 32768f), short.MinValue, short.MaxValue); break;
                case SampleFormat.Int24: Write24(data + 3 * i, (int)Math.Clamp(MathF.Round(v * 8388608f), -8388608f, 8388607f)); break;
                default: ((int*)data)[i] = (int)Math.Clamp(Math.Round(v * 2147483648.0), int.MinValue, int.MaxValue); break;
            }
        }
    }

    private static unsafe int Read24(byte* p) => (p[0] | (p[1] << 8) | (p[2] << 16)) << 8 >> 8;

    private static unsafe void Write24(byte* p, int v)
    {
        p[0] = (byte)v;
        p[1] = (byte)(v >> 8);
        p[2] = (byte)(v >> 16);
    }

    public void Close(MediaEffectClosedReason reason)
    {
        _eq = null;
        _flow = null;
        _delay = null;
        _limiter = null;
        _vocals = null;
        _pitch = null;
        _meter = null;
    }

    /// <summary>A seek or a flush: the next samples don't follow the last ones.</summary>
    public void DiscardQueuedFrames()
    {
        _eq?.Reset();
        _flow?.Reset();
        _delay?.Reset();
        _limiter?.Reset();
        _vocals?.Reset();
        _pitch?.Reset();
        _fresh = true;
    }

    public void SetProperties(IPropertySet configuration)
    {
        if (configuration is not null && configuration.TryGetValue(FlowHost.SlotKey, out var value) && value is int slot)
        {
            _slot = slot;
            _flowControl = FlowHost.Control(slot);
        }
    }

    /// <summary>Level in and out over about a second, logged (<c>OPENMUSIC_EQ_METER=1</c>).</summary>
    private sealed class Meter(uint samplesPerReport, int slot)
    {
        private double _in, _out;
        private long _count;

        /// <summary>A block before (<paramref name="input"/>) and after the equalizer.</summary>
        public void Add(ReadOnlySpan<float> samples, bool input)
        {
            double sum = 0;
            foreach (var s in samples) sum += (double)s * s;
            if (input)
            {
                _in += sum;
                _count += samples.Length;
            }
            else _out += sum;
        }

        public void Report(ulong bits, FlowFX? fx)
        {
            if (_count < samplesPerReport) return;
            var input = 10 * Math.Log10(_in / _count + 1e-20);
            var output = 10 * Math.Log10(_out / _count + 1e-20);
            var gains = string.Join(" ", Enumerable.Range(0, Equalizer.BandCount).Select(b => Equalizer.Gain(bits, b).ToString("+0.0;-0.0;0", System.Globalization.CultureInfo.InvariantCulture)));
            var flow = fx is { } f ? FormattableString.Invariant($", flow hp {f.HighPass:F0} lp {f.LowPass:F0} echo {f.EchoSend:F1}/{f.EchoFeedback:F2} dry {f.Dry:F2}") : "";
            Log.Info(FormattableString.Invariant($"equalizer meter: player {slot}, in {input:F2} dBFS, out {output:F2} dBFS, change {output - input:+0.00;-0.00;0.00} dB, eq {(Equalizer.IsOn(bits) ? "on" : "off")} [{gains}]{flow}"));
            (_in, _out, _count) = (0, 0, 0);
        }
    }
}
