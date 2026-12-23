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
}
