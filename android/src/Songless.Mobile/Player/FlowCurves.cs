using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace Songless.Mobile.PlayerViews;

/// <summary>Under the two songs of the transition editor: who has the bass, and how much of each one's top is heard, from
/// the transition's start to its end. Read off the plan itself, so it is what plays.</summary>
internal sealed class FlowCurves : Panel
{
    private readonly Lane[] _lanes;

    public FlowCurves(TransitionWork work)
    {
        IsHitTestVisible = false;
        _lanes = [new(work, true), new(work, false)];
        Children.Add(Ui.Column(14, Named("Bass Handover", _lanes[0]), Named("Highs", _lanes[1])));
    }

    private static Stack Named(string title, Lane lane) => Ui.Column(6, Ui.Text(L.T(title), Style.Footnote, Look.White(0.6), FontWeight.Medium), lane);

    public void Again()
    {
        foreach (var lane in _lanes) lane.InvalidateVisual();
    }

    private sealed class Lane : Control
    {
        /// <summary>The songs' colours above, light enough for a line on black.</summary>
        private static readonly Color A = Color.FromRgb(118, 142, 255), B = Color.FromRgb(240, 168, 84);
        private const double Rim = 5;

        private readonly TransitionWork _work;
        private readonly bool _bass;

        public Lane(TransitionWork work, bool bass) => (_work, _bass, Height) = (work, bass, 48);

        /// <summary>How much of a song's bass (or top) is heard, 0…1: what its filter lets through, at its volume.</summary>
        private double Level(FlowPlan plan, double part, int song)
        {
            var (a, b) = plan.Fx(part * plan.Length);
            var fx = song == 0 ? a : b;
            var open = _bass ? new FlowFX { HighPass = fx.HighPass } : new FlowFX { LowPass = fx.LowPass };
            return Math.Clamp(FlowLayers.Level(open) * (_bass ? fx.Tone.Bass : fx.Tone.Air) * fx.Gain * fx.Dry * fx.Body, 0, 1);
        }

        public override void Render(DrawingContext context)
        {
            context.DrawRectangle(Look.White(0.06), null, new RoundedRect(new Rect(Bounds.Size), 10));
            if (_work.Plan is not { } plan || Bounds.Width < 20) return;
            using var clip = context.PushClip(new RoundedRect(new Rect(Bounds.Size), 10));
            for (var song = 0; song < 2; song++)
            {
                const int steps = 80;
                var (line, area) = (new StreamGeometry(), new StreamGeometry());
                using (var pen = line.Open())
                using (var fill = area.Open())
                {
                    fill.BeginFigure(new Point(0, Bounds.Height), true);
                    for (var i = 0; i <= steps; i++)
                    {
                        var at = new Point(Bounds.Width * i / steps, Bounds.Height - Rim - (Bounds.Height - 2 * Rim) * Level(plan, (double)i / steps, song));
                        if (i == 0) pen.BeginFigure(at, false);
                        else pen.LineTo(at);
                        fill.LineTo(at);
                    }
                    fill.LineTo(new Point(Bounds.Width, Bounds.Height));
                    fill.EndFigure(true);
                    pen.EndFigure(false);
                }
                var ink = song == 0 ? A : B;
                context.DrawGeometry(Look.Solid(ink.Fade(0.16)), null, area);
                context.DrawGeometry(null, new Pen(Look.Solid(ink), 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), line);
            }
        }
    }
}
