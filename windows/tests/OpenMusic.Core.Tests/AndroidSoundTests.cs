using OpenMusic.Core;
using Songless.Mobile.Audio;

namespace OpenMusic.Core.Tests;

/// <summary>The Android app's sound path (SongSound): what a transition leaves behind when it is cut short, and the limit
/// Flow Experimental is held under.</summary>
public class AndroidSoundTests
{
    private const int Rate = 48000, Block = 960;

    private static short[] Sine(double seconds, double hz = 220, double level = 0.4) =>
        [.. Enumerable.Range(0, (int)(seconds * Rate)).SelectMany(i => Enumerable.Repeat((short)Math.Round(Math.Sin(2 * Math.PI * hz * i / Rate) * level * 32767), 2))];

    /// <summary>The song through the sound path, block by block; <paramref name="before"/> is told each block's number.</summary>
    private static short[] Run(SongSound sound, short[] song, Action<int>? before = null)
    {
        var heard = new short[song.Length];
        for (int at = 0, block = 0; at < song.Length; at += Block * 2, block++)
        {
            before?.Invoke(block);
            var count = Math.Min(Block * 2, song.Length - at);
            sound.Process(song.AsSpan(at, count), heard.AsSpan(at, count));
        }
        return heard;
    }

    private static SongSound Ready(double at = 0)
    {
        var sound = new SongSound();
        sound.Continue(Rate, 2, at);
        return sound;
    }

    /// <summary>The largest step from one sample of a side to its next.</summary>
    private static int Steepest(ReadOnlySpan<short> heard)
    {
        var most = 0;
        for (var i = 2; i < heard.Length; i++) most = Math.Max(most, Math.Abs(heard[i] - heard[i - 2]));
        return most;
    }

    [Fact]
    public void Without_a_transition_nothing_is_touched()
    {
        var song = Sine(0.5, level: 1);
        Assert.Equal(song, Run(Ready(), song));
    }

    [Fact]
    public void A_mix_taken_away_glides_back_and_then_leaves_the_song_alone()
    {
        var song = Sine(1);
        var sound = Ready();
        sound.Mix = _ => new FlowFX { Gain = 0.4f, HighPass = 200, Tone = new FlowTone(0.05f, 0.5f, 1, 1, 0.5f), Width = 0.5f };
        var heard = Run(sound, song, block => { if (block == 20) sound.Mix = null; });
        // No click where it is let go (0.4 s): no step steeper than the song's own.
        Assert.InRange(Steepest(heard.AsSpan(Rate * 2 * 38 / 100, Rate * 2 * 14 / 100)), 1, (int)(Steepest(song) * 1.15));
        // Quieter first, itself again soon after.
        Assert.True(heard.Skip(Rate * 2 * 30 / 100).Take(Rate / 5).Max(s => Math.Abs((int)s)) < 0.45 * song.Max());
        Assert.Equal(song[(Rate * 2 * 6 / 10)..], heard[(Rate * 2 * 6 / 10)..]);
    }

    [Fact]
    public void Let_go_with_a_jump_in_place_it_begins_as_the_mix_had_it()
    {
        var sound = Ready(10);
        sound.Mix = _ => new FlowFX { Gain = 0.3f };
        Run(sound, Sine(0.1));
        // Sent to where it is heard: worked out ahead, so that is a little before where it stood.
        sound.LetGo(10.02);
        sound.Continue(Rate, 2, 10.02);
        var song = Sine(0.5);
        var heard = Run(sound, song);
        int Loudest(double from, double to) => heard.Skip((int)(from * Rate) * 2).Take((int)((to - from) * Rate) * 2).Max(s => Math.Abs((int)s));
        Assert.InRange(Loudest(0, 0.005), 1, 0.5 * song.Max());
        Assert.True(Loudest(0.02, 0.03) < Loudest(0.06, 0.08));
        Assert.Equal(song[(Rate * 2 / 5)..], heard[(Rate * 2 / 5)..]);
    }

    [Fact]
    public void Sent_somewhere_else_the_song_is_itself_at_once()
    {
        var sound = Ready(10);
        sound.Mix = _ => new FlowFX { Gain = 0.3f, HighPass = 200 };
        Run(sound, Sine(0.1));
        sound.LetGo(10.02);
        sound.Continue(Rate, 2, 60);
        var song = Sine(0.2);
        Assert.Equal(song, Run(sound, song));
    }

    [Fact]
    public void Only_flow_experimental_is_held_under_full()
    {
        var song = Sine(0.5, level: 0.8);
        FlowFX Loud(double _) => new() { Gain = 1.5f };
        var classic = Ready();
        classic.Mix = Loud;
        var experimental = Ready();
        experimental.Mix = Loud;
        experimental.HoldsUnderFull = true;
        static int Flat(short[] heard) => Enumerable.Range(1, heard.Length / 2 - 1).Count(i => heard[2 * i] is short.MaxValue or short.MinValue && heard[2 * i] == heard[2 * i - 2]);
        Assert.True(Flat(Run(classic, song)) > 100);
        var held = Run(experimental, song);
        Assert.Equal(0, Flat(held));
        // Held just under it, not far below.
        Assert.InRange(held.Skip(Rate / 2).Max(s => (int)s), 30000, 32767);
    }

    [Fact]
    public void Under_full_the_limit_changes_nothing()
    {
        var song = Sine(0.3);
        FlowFX Soft(double _) => new() { Gain = 0.7f, HighPass = 90 };
        var (a, b) = (Ready(), Ready());
        a.Mix = b.Mix = Soft;
        b.HoldsUnderFull = true;
        Assert.Equal(Run(a, song), Run(b, song));
    }

    /// <summary>How loud the last tenth of a second is, against <paramref name="other"/>'s (dB).</summary>
    private static double Above(short[] heard, short[] other)
    {
        static double Power(short[] all) => all.TakeLast(Rate / 10 * 2).Sum(s => (double)s * s);
        return 10 * Math.Log10(Power(heard) / Power(other));
    }

    [Fact]
    public void After_the_transition_a_loud_equalizer_is_not_held_any_longer()
    {
        var before = SharedSound.Equalizer;
        try
        {
            var boost = new EqualizerSettings { IsOn = true, Gains = [12, 12, 12, 12, 0, 0, 0, 0, 0, 0] };
            SharedSound.Equalizer = boost.Pack();
            var song = Sine(3, hz: 70, level: 0.98);
            var alone = Run(Ready(), song);
            var sound = Ready();
            (sound.Mix, sound.HoldsUnderFull) = (_ => new FlowFX { Gain = 1.6f }, true);
            // The transition is over after half a second, as the engine ends it.
            var heard = Run(sound, song, block => { if (block == 25) (sound.Mix, sound.HoldsUnderFull) = (null, false); });
            Assert.InRange(Above(heard, alone), -0.05, 0.05);
            // Let go softly: no step where it ends.
            Assert.True(Steepest(heard.AsSpan(Rate, Rate * 2)) <= Steepest(alone) * 1.15);
        }
        finally { SharedSound.Equalizer = before; }
    }

    [Fact]
    public void Flow_classic_after_an_experimental_transition_sounds_as_it_always_did()
    {
        var song = Sine(3, level: 0.8);
        FlowFX Loud(double _) => new() { Gain = 1.5f };
        var classic = Ready();
        classic.Mix = Loud;
        var after = Ready();
        (after.Mix, after.HoldsUnderFull) = (Loud, true);
        var heard = Run(after, song, block => { if (block == 25) (after.Mix, after.HoldsUnderFull) = (null, false); if (block == 50) after.Mix = Loud; });
        Assert.Equal(Run(classic, song).TakeLast(Rate), heard.TakeLast(Rate));
    }

    [Fact]
    public void Another_song_on_the_same_player_begins_untouched()
    {
        var sound = Ready(10);
        sound.Mix = _ => new FlowFX { Gain = 0.3f, HighPass = 200 };
        sound.HoldsUnderFull = true;
        Run(sound, Sine(0.1));
        // Let go for a jump that never came: skipped to a song that begins at the same place.
        sound.LetGo(0.1);
        sound.Forget();
        Assert.False(sound.HoldsUnderFull);
        sound.Continue(Rate, 2, 0);
        var song = Sine(0.2);
        Assert.Equal(song, Run(sound, song));
    }

    [Fact]
    public void Played_again_from_its_start_a_song_is_not_turned_up_for_a_hole_of_back_then()
    {
        // Flow Experimental, eight seconds: the next song comes in at its first second, much quieter than the last one.
        var plan = new FlowPlan(TransitionStyle.Fade, 100, 108, 1, 1, 0.5, 16) { Score = FlowComposer.Make(FlowBlend.Silk, 16, 8, 0.5, 0, new FlowTaste(), true) };
        var listener = new FlowListener(plan);
        SongSound a = Ready(92), b = Ready(1);
        (a.Mix, a.Hearing) = (plan.AtA, new FlowHearing(listener, false));
        (b.Mix, b.Hearing) = (at => plan.AtB(at), new FlowHearing(listener, true));
        Run(a, Sine(16, level: 0.5));
        var song = Sine(16, level: 0.1);
        // The transition is over: its mix is gone, and what is left of the lift goes back.
        var heard = Run(b, song, block => { if (block == 400) b.Mix = null; });
        int Loudest(short[] all, double from) => all.Skip((int)(from * Rate) * 2).Take(Rate / 5).Max(s => Math.Abs((int)s));
        Assert.True(Loudest(heard, 7.9) > 1.5 * song.Max());
        Assert.InRange(Steepest(heard), 1, 2 * Steepest(song));
        Assert.Equal(song[^(Rate * 2)..], heard[^(Rate * 2)..]);
        // Back to its start, where it plays alone.
        b.Continue(Rate, 2, 0);
        Assert.Equal(song, Run(b, song));
        Assert.True(b.IsPlain);
    }

    [Theory]
    // Where the player goes on for a place at 90 s: at it, with the packet it lies in (AAC, AAC at half the rate, MP3), a
    // buffer later.
    [InlineData(90.0)]
    [InlineData(89.9773)]
    [InlineData(89.9551)]
    [InlineData(89.9257)]
    [InlineData(90.05)]
    public void The_silence_before_a_place_counts_to_it_wherever_its_packet_begins(double packet)
    {
        var sound = Ready();
        sound.ArmSilence(2.5, 90);
        // Emptied first, and still on its way past another place: neither uses it up.
        sound.Continue(Rate, 2, 0);
        sound.Continue(Rate, 2, 89.5);
        sound.Continue(Rate, 2, packet);
        Assert.Equal(2.5, sound.Silence + 90 - packet, 0.0001);
        Assert.Equal(Rate / 10, sound.TakeSilence(Rate / 10));
        Assert.True(sound.SetSilence(2.4));
        Assert.Equal(2.4, sound.Silence, 0.0001);
    }

    [Fact]
    public void A_start_called_off_at_once_leaves_no_silence_for_the_next_jump()
    {
        // The next song comes in close to its start; before any of the silence was given, it is sent back there.
        var sound = Ready();
        sound.ArmSilence(2.5, 0.023);
        sound.Disarm();
        sound.Continue(Rate, 2, 0);
        Assert.Equal(0, sound.Silence);
        Assert.Equal(0, sound.TakeSilence(Rate));
        // Armed for that jump again: there.
        sound.ArmSilence(2.5, 0.023);
        sound.Continue(Rate, 2, 0);
        Assert.Equal(2.477, sound.Silence, 0.0001);
    }

    [Fact]
    public void A_start_well_before_the_place_is_none()
    {
        var sound = Ready();
        sound.ArmSilence(2.5, 90);
        sound.Continue(Rate, 2, 89.9);
        Assert.Equal(0, sound.Silence);
        // Less silence than the packet has before the place: none, not less than none.
        sound.ArmSilence(0.01, 90);
        sound.Continue(Rate, 2, 89.95);
        Assert.Equal(0, sound.TakeSilence(Rate));
    }
}
