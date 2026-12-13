using Android.Content;
using AndroidX.Media3.Common.Audio;
using AndroidX.Media3.ExoPlayer;
using AndroidX.Media3.ExoPlayer.Audio;
using Java.Nio;
using Songless.Mobile.Audio;

namespace Songless.Droid.Playback;

/// <summary>Puts a player's sound through <see cref="SongSound"/>, between ExoPlayer's decoder and its tempo. Called on
/// the player's audio thread.</summary>
public sealed class SoundProcessor(SongSound sound) : BaseAudioProcessor
{
    private const int Pcm16 = 2; // C.ENCODING_PCM_16BIT

    protected override AudioProcessorAudioFormat OnConfigure(AudioProcessorAudioFormat? input)
    {
        // The sink turns everything into 16 bits before it comes here.
        if (input!.Encoding != Pcm16) throw new AudioProcessorUnhandledAudioFormatException(input);
        return input;
    }

    protected override void OnFlush(AudioProcessorStreamMetadata? stream)
    {
        if (InputAudioFormat is { SampleRate: > 0 } format) sound.Continue(format.SampleRate, format.ChannelCount, (stream?.PositionOffsetUs ?? 0) / 1e6);
    }

    public override unsafe void QueueInput(ByteBuffer? input)
    {
        var format = InputAudioFormat!;
        // Silence first: the song waits where it is.
        var silent = sound.TakeSilence(format.SampleRate / 10);
        if (silent > 0)
        {
            var quiet = silent * format.BytesPerFrame;
            using var none = ReplaceOutputBuffer(quiet)!;
            new Span<byte>((void*)none.GetDirectBufferAddress(), quiet).Clear();
            none.Position(quiet);
            none.Flip();
            return;
        }
        var bytes = input!.Remaining();
        if (bytes == 0) return;
        using var output = ReplaceOutputBuffer(bytes)!;
        var to = new Span<byte>((void*)output.GetDirectBufferAddress(), bytes);
        if (input.IsDirect)
        {
            var from = new ReadOnlySpan<short>((byte*)input.GetDirectBufferAddress() + input.Position(), bytes / 2);
            sound.Process(from, SongSound.Shorts(to));
            input.Position(input.Limit());
        }
        else
        {
            var copy = new byte[bytes];
            input.Get(copy);
            sound.Process(SongSound.Shorts(copy), SongSound.Shorts(to));
        }
        output.Position(bytes);
        output.Flip();
    }
}

/// <summary>ExoPlayer's own parts, with <see cref="SoundProcessor"/> in the sound's way.</summary>
public sealed class SoundRenderers(Context context, SongSound sound) : DefaultRenderersFactory(context)
{
    protected override IAudioSink? BuildAudioSink(Context? context, bool enableFloatOutput, bool enableAudioOutputPlaybackParams) =>
        new DefaultAudioSink.Builder(context).SetAudioProcessors([new SoundProcessor(sound)])!.Build();
}
