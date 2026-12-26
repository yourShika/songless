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
    /// <summary>The songs open on them, for hearing them again without asking their services again.</summary>
    private (string A, string B)? _previewOpen;
    private Preview? _previewing;

    public void ClosePreviews()
    {
        _previewing?.Dispose();
        _previewOpen = null;
        if (_previewDecks is not { } decks) return;
        decks.A.Clear();
        decks.B.Clear();
    }

    private sealed class Preview(ExoEngine engine, FlowPlan plan, double around) : ITransitionPreview
    {
        private const int Idle = 1; // Player.STATE_IDLE: nothing open, or it broke off
        /// <summary>What a player has worked out ahead (s): a new tempo is heard that much later.</summary>
        private const double InHand = 0.75;
        private readonly CancellationTokenSource _stop = new();
        private DispatcherTimer? _step;
        private Deck? _a, _b;
        private bool _heard;
        private double _rateA = 1, _rateB = 1;
        /// <summary>The next song has its own tempo again since (s from the transition's start). Its player's clock is off from
        /// there on.</summary>
        private (double At, System.Diagnostics.Stopwatch Since)? _back;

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
            // Both songs at the tempo and in the pitch the listener gave them, as playback has them.
            var tempo = engine.AdjustmentOf(a).Tempo;
            (_rateA, _rateB) = (tempo.Rate, engine.AdjustmentOf(b).Tempo.Rate);
            var begin = Math.Max(0, plan.OutStart - around * _rateA);
            async Task Open(Deck deck, Track track, double at, bool isOpen)
            {
                if (isOpen && deck.Player.PlaybackState != Idle)
                {
                    deck.SeekTo(at);
                    await deck.ReadyAsync(TimeSpan.FromSeconds(5));
                    token.ThrowIfCancellationRequested();
                    if (deck.Player.PlaybackState == Ready) return;
                }
                for (var fresh = false; ; fresh = true)
                {
                    var stream = await engine._resolver.ResolveStreamAsync(track, fresh, token);
                    // Stopped meanwhile: the next preview has this player by now, and opening would empty it.
                    token.ThrowIfCancellationRequested();
                    try { await deck.OpenAsync(stream, track, at, token); return; }
                    catch (Exception e) when (!fresh && !token.IsCancellationRequested && Refused(stream, e)) { }
                }
            }
            var open = engine._previewOpen;
            engine._previewOpen = null;
            await Task.WhenAll(Open(from, a, begin, open?.A == a.Id), Open(to, b, plan.InStart, open?.B == b.Id));
            token.ThrowIfCancellationRequested();
            engine._previewOpen = (a.Id, b.Id);
            // As in playback.
            plan = ByClock(plan, from, to);

            from.Sound.Mix = at => at < plan.OutStart ? plan.Before(at - plan.OutStart) : plan.Fx(at - plan.OutStart).A;
            to.Sound.Mix = at => Math.Max(0, at - plan.InStart) / plan.Rate * _rateA is var t && t >= plan.Length ? FlowFX.Neutral : plan.Fx(t).B;
            var listener = new FlowListener(plan, _rateA, engine.Balance(from, to, plan));
            (from.Sound.Hearing, to.Sound.Hearing) = (new FlowHearing(listener, false), new FlowHearing(listener, true));
            from.Sound.HoldsUnderFull = to.Sound.HoldsUnderFull = plan.Score is not null;
            from.Player.Volume = engine.LevelOf(from);
            to.Player.Volume = engine.LevelOf(to);
            from.SetTempo(_rateA, tempo.KeepPitch);
            to.SetTempo(plan.Rate, engine.AdjustmentOf(b).Tempo.KeepPitch);
            from.Player.PlayWhenReady = true;
            for (var waited = 0; waited < 3000 && !from.IsPlaying; waited += 15) await Task.Delay(15, token);
            _heard = true;
            _step = Timer(33, Step);
            _step.Start();
            double Left() => (plan.OutStart - from.Seconds) / _rateA;
            // As late as in playback: a player that has just started at another tempo doesn't tell its place well yet.
            while (Left() > RunUp) await Task.Delay(15, token);
            to.CueBehindSilence(plan.InStart, Math.Max(0, Left() - _startLatency) * plan.Rate);
            to.Player.PlayWhenReady = true;
            if (await MeasureAsync(to, plan.InStart, Left, plan.Rate, token) is { } late)
                Log.Info(FormattableString.Invariant($"flow: preview, the next song's start was {late * 1000:+0;-0} ms late before it was set right"));
        }

        private void Step()
        {
            if (!_heard || _a is not { } a || _b is not { } b) return;
            var left = a.Seconds - plan.OutStart;
            if (left >= plan.Length && a.Player.PlayWhenReady) a.Player.PlayWhenReady = false;
            // Once this one is gone, the next one tells the place (in this one's seconds, as the plan counts).
            var t = _back is { } back ? back.At + back.Since.Elapsed.TotalSeconds * _rateA
                : a.Player.PlayWhenReady && a.Player.PlaybackState != Ended ? left : Math.Max(Position ?? 0, (b.Seconds - plan.InStart) / plan.Rate * _rateA);
            Position = t;
            // Far from its own tempo, the next song is back in it about as soon as in the player.
            if (_back is null && t > plan.Length + (TempoPatience.FarLeads[0] - InHand) * _rateA && TempoPatience.IsFar(plan.Rate, _rateB) && b.IsPlaying)
            {
                b.TurnTo(_rateB);
                _back = (t, System.Diagnostics.Stopwatch.StartNew());
            }
            if (t < plan.Length + around * _rateA && b.Player.PlaybackState != Ended) return;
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
            // Open for the next one of these two; what didn't get that far is let go.
            var keeps = engine._previewOpen is not null;
            foreach (var deck in new[] { _a, _b })
            {
                if (deck is null) continue;
                if (!keeps) { deck.Clear(); continue; }
                deck.Player.PlayWhenReady = false;
                (deck.Sound.Mix, deck.Sound.Hearing, deck.Sound.HoldsUnderFull) = (null, null, false);
            }
        }
    }
}
