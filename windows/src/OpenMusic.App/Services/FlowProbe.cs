#if DEBUG
using System.Diagnostics;
using System.Globalization;
using OpenMusic.Core;
using Windows.Media.Playback;

namespace OpenMusic.App.Services;

/// <summary>
/// The self-test's ear for transitions (<c>probe start &lt;file.csv&gt;</c>): what each player's effect got and gave, in
/// three bands (under 200 Hz, between, over 3 kHz) for every 20 ms of its song, and fifty times a second what is heard
/// of it now: both players' places, volumes and rates with the sound at those places. Off (always, outside a self-test
/// that asked for it) it costs one look at a field per block.
/// </summary>
internal sealed class FlowProbe
{
    public static FlowProbe? Current { get; private set; }

    /// <summary>Pieces of a song per second.</summary>
    private const int Pieces = 50;

    private struct Piece
    {
        public int Pass, Count;
        public double Low, Mid, High;
    }

    /// <summary>One player's sound: what its effect got and gave, the last 20 minutes of it.</summary>
    private sealed class Tape
    {
        public readonly Piece[][] Sides = [new Piece[20 * 60 * Pieces], new Piece[20 * 60 * Pieces]];
        public readonly double[] Low = new double[2], Under = new double[2];
        public int Pass = 1;
        public double End = double.NaN;
    }

    private readonly Tape[] _tapes = [new(), new()];
    private readonly StreamWriter _file;
    private readonly CancellationTokenSource _stop = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _lock = new();

    private FlowProbe(string file)
    {
        _file = new StreamWriter(file);
        _file.WriteLine("clock,active,run,t,length,fade,back,kept,told,own,level,track,state,shown,markStart,markEnd,markBegun,"
                        + "pos0,delay0,vol0,rate0,plays0,inL0,inM0,inH0,outL0,outM0,outH0,pos1,delay1,vol1,rate1,plays1,inL1,inM1,inH1,outL1,outM1,outH1,edits,posA,volA,playsA,posB,volB,playsB");
    }

    public static void Start(string file)
    {
        Stop();
        var probe = Current = new FlowProbe(file);
        new Thread(probe.Watch) { IsBackground = true, Name = "FlowProbe" }.Start();
    }

    public static void Stop()
    {
        if (Current is not { } probe) return;
        Current = null;
        probe._stop.Cancel();
        lock (probe._lock) probe._file.Dispose();
    }

    /// <summary>A line of its own in the file: what the test does now.</summary>
    public static void Note(string what)
    {
        if (Current is not { } probe) return;
        lock (probe._lock) probe._file.WriteLine(FormattableString.Invariant($"#,{probe._clock.Elapsed.TotalSeconds:F3},{what}"));
    }

    /// <summary>A block of player <paramref name="slot"/> that begins at <paramref name="at"/> (s of its song), before
    /// (<paramref name="side"/> 0) or after (1) the effects. (On the audio thread.)</summary>
    public void Add(int slot, int side, double at, ReadOnlySpan<float> samples, int channels, double rate)
    {
        if (slot is not (0 or 1) || channels < 1) return;
        var tape = _tapes[slot];
        var frames = samples.Length / channels;
        if (side == 0)
        {
            // Another song, or moved back: what was noted for these places counts no more.
            if (!(at >= tape.End - 0.005 && at < tape.End + 0.5)) tape.Pass++;
            tape.End = at + frames / rate;
        }
        var pieces = tape.Sides[side];
        double low = tape.Low[side], under = tape.Under[side];
        double lowStep = 1 - Math.Exp(-2 * Math.PI * 200 / rate), underStep = 1 - Math.Exp(-2 * Math.PI * 3000 / rate);
        for (var f = 0; f < frames; f++)
        {
            double x = 0;
            for (var c = 0; c < channels; c++) x += samples[f * channels + c];
            x /= channels;
            low += (x - low) * lowStep;
            under += (x - under) * underStep;
            var i = (int)((at + f / rate) * Pieces);
            if (i < 0) continue;
            ref var piece = ref pieces[i % pieces.Length];
            if (piece.Pass != tape.Pass) piece = new Piece { Pass = tape.Pass };
            piece.Count++;
            piece.Low += low * low;
            piece.Mid += (under - low) * (under - low);
            piece.High += (x - under) * (x - under);
        }
        (tape.Low[side], tape.Under[side]) = (low, under);
    }

    private void Watch()
    {
        var engine = App.Services.Engine;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var line = Line(engine);
                lock (_lock)
                    if (!_stop.IsCancellationRequested) _file.WriteLine(line);
            }
            catch (Exception e) when (e is not ObjectDisposedException)
            {
                // The engine moved on under it: the next look is right again.
            }
            Thread.Sleep(15);
        }
    }

    private string Line(MediaPlaybackEngine engine)
    {
        var s = engine.ProbeState;
        var player = App.Services.Player;
        var mark = FlowMarker.Mark;
        var line = FormattableString.Invariant($"{_clock.Elapsed.TotalSeconds:F3},{s.Active},{s.Run},{s.T:F3},{s.Length:F3},{s.Fade},{s.Back},{s.Kept},{s.Told:F5},{s.Own:F5},{s.Level:E4},{s.Track},{player.State},{player.CurrentTime:F2},{mark?.Start ?? -1:F2},{mark?.End ?? -1:F2},{(mark?.Begun == true ? 1 : 0)}");
        for (var slot = 0; slot < 2; slot++)
        {
            var p = engine.Players[slot];
            var session = p.PlaybackSession;
            var at = p.Source is null ? -1 : session.Position.TotalSeconds;
            var delay = FlowHost.Control(slot).DelayAt(at);
            line += FormattableString.Invariant($",{at:F3},{delay:F3},{p.Volume:E4},{session.PlaybackRate:F5},{(session.PlaybackState == MediaPlaybackState.Playing ? 1 : 0)}")
                    + At(slot, 0, at - delay) + At(slot, 1, at);
        }
        // The transition editor (1: open) and its preview's two players.
        var editor = Controls.TransitionEditor.Current;
        line += editor is null ? ",0" : ",1";
        if (editor?.ProbePreview is not { } preview) return line + ",,,,,,";
        foreach (var (at, volume, plays) in new[] { preview.A, preview.B })
            line += FormattableString.Invariant($",{at:F3},{volume:E4},{(plays ? 1 : 0)}");
        return line;
    }

    /// <summary>The bands' mean squares at a place.</summary>
    private string At(int slot, int side, double at)
    {
        var tape = _tapes[slot];
        var i = (int)(at * Pieces);
        var piece = at >= 0 ? tape.Sides[side][i % tape.Sides[side].Length] : default;
        if (piece.Pass != tape.Pass || piece.Count == 0) return ",,,";
        return string.Create(CultureInfo.InvariantCulture, $",{piece.Low / piece.Count:E3},{piece.Mid / piece.Count:E3},{piece.High / piece.Count:E3}");
    }
}
#endif
