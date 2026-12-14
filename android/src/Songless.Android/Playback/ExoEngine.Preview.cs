using Avalonia.Threading;
using OpenMusic.Core;
using Songless.Mobile.App;
using Songless.Mobile.Audio;
using Track = OpenMusic.Core.Track;

namespace Songless.Droid.Playback;

// The transition editor's preview: the two songs on players of their own, joined the way Flow joins them.
public sealed partial class ExoEngine
{
    public ITransitionPreview MakePreview(FlowPlan plan, double around) => new Preview(this, plan, around);

    /// <summary>One player that is gone for good is dear to make again: the last preview's two wait for the next.</summary>
    private (Deck A, Deck B)? _previewDecks;
    private Preview? _previewing;

    private sealed class Preview(ExoEngine engine, FlowPlan plan, double around) : ITransitionPreview
    {
        private readonly CancellationTokenSource _stop = new();
        private DispatcherTimer? _step;
        private Deck? _a, _b;
        private bool _heard;

        public double? Position { get; private set; }
        public bool IsOver { get; private set; }

        public async Task StartAsync(Track a, Track b, CancellationToken ct)
        {
            engine._previewing?.Dispose();
            engine._previewing = this;
            using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);
            var token = both.Token;
            (_a, _b) = engine._previewDecks ??= (new Deck(engine, engine._context), new Deck(engine, engine._context));
            var (from, to) = (_a, _b);
            async Task Open(Deck deck, Track track, double at)
            {
                for (var fresh = false; ; fresh = true)
                {
                    var stream = await engine._resolver.ResolveStreamAsync(track, fresh, token);
                    try { await deck.OpenAsync(stream, track, at, token); return; }
                    catch (Exception e) when (!fresh && !token.IsCancellationRequested && Refused(stream, e)) { }
                }
            }
            await Task.WhenAll(Open(from, a, Math.Max(0, plan.OutStart - around)), Open(to, b, plan.InStart));
            token.ThrowIfCancellationRequested();

            from.Sound.Mix = at => at < plan.OutStart ? plan.Before(at - plan.OutStart) : plan.Fx(at - plan.OutStart).A;
            to.Sound.Mix = at => Math.Max(0, at - plan.InStart) / plan.Rate is var t && t >= plan.Length ? FlowFX.Neutral : plan.Fx(t).B;
            from.Player.Volume = engine.LevelOf(from);
            to.Player.Volume = engine.LevelOf(to);
            from.SetTempo(1);
            to.SetTempo(plan.Rate);
            from.Player.PlayWhenReady = true;
            for (var waited = 0; waited < 3000 && !from.IsPlaying; waited += 15) await Task.Delay(15, token);
            double Left() => plan.OutStart - from.Seconds;
            to.CueBehindSilence(plan.InStart, Math.Max(0, Left() - _startLatency) * plan.Rate);
            to.Player.PlayWhenReady = true;
            _heard = true;
            _step = Timer(33, Step);
            _step.Start();
            if (await MeasureAsync(to, plan.InStart, Left, plan.Rate, token) is { } late)
                Log.Info(FormattableString.Invariant($"flow: preview, the next song's start was {late * 1000:+0;-0} ms late before it was set right"));
        }

        private void Step()
        {
            if (!_heard || _a is not { } a || _b is not { } b) return;
            var left = a.Seconds - plan.OutStart;
            if (left >= plan.Length && a.Player.PlayWhenReady) a.Player.PlayWhenReady = false;
            // Once this one is gone, the next one tells the place.
            var t = a.Player.PlayWhenReady && a.Player.PlaybackState != Ended ? left : Math.Max(Position ?? 0, (b.Seconds - plan.InStart) / plan.Rate);
            Position = t;
            if (t < plan.Length + around && b.Player.PlaybackState != Ended) return;
            Dispose();
        }

        public void Dispose()
        {
            if (IsOver) return;
            IsOver = true;
            _step?.Stop();
            _stop.Cancel();
            if (engine._previewing == this) engine._previewing = null;
            // Another preview has them by now.
            if (engine._previewing is not null) return;
            _a?.Clear();
            _b?.Clear();
        }
    }
}
