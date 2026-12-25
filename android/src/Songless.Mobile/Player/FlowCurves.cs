using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace Songless.Mobile.PlayerViews;

/// <summary>Under the two songs of the transition editor: how loud each one is, who has the bass, and how much of each one's middle
/// and top is heard, from the transition's start to its end; below, what else happens to the ending song. Read off the plan itself, so
/// it is what plays.</summary>
internal sealed class FlowCurves : Panel
{
    private readonly TransitionWork _work;
    private readonly Lane[] _lanes;
    private readonly TextBlock _extras = Ui.Text("", Style.Footnote, Look.White(0.6), lines: 6);

    public FlowCurves(TransitionWork work)
    {
        (_work, IsHitTestVisible) = (work, false);
        _lanes = [new(work, h => h.Volume), new(work, h => h.Bass), new(work, h => h.Middle), new(work, h => h.Highs)];
        // Whose line is whose: each half holds a dot in the song's colour and its title.
        var songs = new Avalonia.Controls.Primitives.UniformGrid { Rows = 1, ColumnSpacing = 14 };
        songs.Children.Add(Song(work.A, Lane.A));
        songs.Children.Add(Song(work.B, Lane.B));
        Children.Add(Ui.Column(14, songs, Named("Volume", _lanes[0]), Named("Bass Handover", _lanes[1]), Named("Middle", _lanes[2]), Named("Highs", _lanes[3]), _extras));
    }

    private static Stack Song(Track track, Color ink) =>
        Ui.Row(7, new Avalonia.Controls.Shapes.Ellipse { Width = 8, Height = 8, Fill = Look.Solid(ink), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center }, Ui.Text(track.DisplayTitle, Style.Footnote, Look.White(0.6)).Grow());

    private static Stack Named(string title, Lane lane) => Ui.Column(6, Ui.Text(L.T(title), Style.Footnote, Look.White(0.6), FontWeight.Medium), lane);

    public void Again()
    {
        foreach (var lane in _lanes) lane.InvalidateVisual();
        List<string> extras = [];
        if (_work.Plan?.Score is { Narrows: true }) extras.Add(L.T("This song gets narrower as it leaves."));
        if (_work.Plan?.Score is { LeavesIntoRoom: true }) extras.Add(L.T("This song leaves into a short room."));
        _extras.Text = string.Join(" ", extras);
        _extras.IsVisible = extras.Count > 0;
    }

    private sealed class Lane : Control
    {
        /// <summary>The songs' colours above, light enough for a line on black.</summary>
        public static readonly Color A = Color.FromRgb(118, 142, 255), B = Color.FromRgb(240, 168, 84);
        private const double Rim = 5;

        private readonly TransitionWork _work;
        private readonly Func<FlowLevels, double> _level;

        public Lane(TransitionWork work, Func<FlowLevels, double> level) => (_work, _level, Height) = (work, level, 48);

        public override void Render(DrawingContext context)
        {
            context.DrawRectangle(Look.White(0.06), null, new RoundedRect(new Rect(Bounds.Size), 10));
            if (_work.Plan is not { } plan || Bounds.Width < 20) return;
            using var clip = context.PushClip(new RoundedRect(new Rect(Bounds.Size), 10));
            const int steps = 80;
            var levels = FlowLevels.Of(plan, _work.RateA, steps);
            for (var song = 0; song < 2; song++)
            {
                var (line, area) = (new StreamGeometry(), new StreamGeometry());
                using (var pen = line.Open())
                using (var fill = area.Open())
                {
                    fill.BeginFigure(new Point(0, Bounds.Height), true);
                    for (var i = 0; i <= steps; i++)
                    {
                        var at = new Point(Bounds.Width * i / steps, Bounds.Height - Rim - (Bounds.Height - 2 * Rim) * Math.Clamp(_level(song == 0 ? levels[i].A : levels[i].B), 0, 1));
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
