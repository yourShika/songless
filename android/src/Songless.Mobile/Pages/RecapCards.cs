using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Pages;

/// <summary>The cards that open a Recap: in Stats, and on Home at the start of the next week or month
/// (RecapCards.swift).</summary>
public static class RecapCards
{
    private static AppModel Model => AppModel.Current;

    public static void Open(RecapSpan span, IReadOnlyList<PlayLog.Play>? plays = null) => Shell.Current.Present(new RecapView(span, plays));

    public static Control Tile(RecapSpan span, Action open, Action? close = null)
    {
        var colors = span.Palette();
        var words = Ui.Column(2, Ui.Text(L.T("YOUR RECAP"), Style.Caption2, Look.White(0.85), FontWeight.ExtraBold).Do(t => t.LetterSpacing = 1.5),
            new Viewbox { Child = Ui.Text(span.BigTitle(), Style.Title, Brushes.White, FontWeight.Black), StretchDirection = StretchDirection.DownOnly, MaxHeight = 34 }.Leading(), Ui.Text(span.Title(), Style.Footnote, Look.White(0.9), FontWeight.SemiBold, lines: 2));
        words.VerticalAlignment = VerticalAlignment.Center;
        words.Margin = new Thickness(16, 16, close is null ? 16 : 60, 16);
        Control card = new Press
        {
            OnTap = open, MinHeight = 104,
            Child = new Border
            {
                CornerRadius = new CornerRadius(18), ClipToBounds = true,
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                    GradientStops = { new(colors[0], 0), new(colors[4], 0.5), new(colors[5], 1) },
                },
                // White words on the light greens and blues need a shade.
                Child = Ui.Layers(new Border { Background = Look.Solid(Colors.Black.Fade(0.28)) }, words),
            },
        }.Named(L.F("Recap %@", span.Title()));
        if (close is null) return card;
        return Ui.Layers(card, new Press
        {
            OnTap = close, Width = 44, Height = 44, Shrink = 0.86,
            Child = Ui.Rounded(Ui.Icon("xmark", 13, Brushes.White).Center(), Look.White(0.22), 14).Frame(28, 28).Center(),
        }.At(HorizontalAlignment.Right, VerticalAlignment.Top).Pad(4).Named(L.T("Close")));
    }

    /// <summary>The year's card, the largest.</summary>
    private static Control Banner(int year, Action open) => new Press
    {
        OnTap = open, Height = 190,
        Child = new Border
        {
            CornerRadius = new CornerRadius(22), ClipToBounds = true,
            Child = Ui.Layers(new ColorMesh(RecapText.Palettes[0]), new Border { Background = Look.Solid(Colors.Black.Fade(0.12)) },
                Ui.Column(4, Ui.Text(L.T("YOUR RECAP"), Style.Caption, Look.White(0.8), FontWeight.ExtraBold).Do(t => t.LetterSpacing = 2),
                    Ui.Text(year.ToString(), Style.LargeTitle, Brushes.White, FontWeight.Black).Do(t => { t.FontSize = 54; t.LineHeight = 60; }),
                    Ui.Text(L.T("Your year in music, from every service"), Style.Subheadline, Look.White(0.85), FontWeight.SemiBold)).Bottom().Pad(20, 20, 76, 20),
                Ui.Icon("play.circle.fill", 44, Brushes.White).At(HorizontalAlignment.Right, VerticalAlignment.Bottom).Pad(18)),
        },
    }.Named(L.F("Recap %@", year.ToString()));

    /// <summary>On top of Stats: this year's banner, the last week and month, older years, and the rest in a menu. Null when
    /// there is none.</summary>
    public static Control? Rows(IReadOnlyList<PlayLog.Play> plays)
    {
        var now = DateTimeOffset.Now;
        var years = ListeningStats.RecapYears(plays);
        var (months, weeks) = (RecapSpan.Past(RecapKind.Month, plays, now), RecapSpan.Past(RecapKind.Week, plays, now));
        if (years.Count + months.Count + weeks.Count == 0) return null;
        var latest = weeks.Where(w => w == RecapSpan.Last(RecapKind.Week, now)).Concat(months.Where(m => m == RecapSpan.Last(RecapKind.Month, now))).ToList();
        void Show(RecapSpan span) => Open(span, plays);
        var column = Ui.Column(10, years.Count == 0 ? null : Banner(years[0], () => Show(RecapSpan.Year(years[0]))),
            latest.Count == 0 ? null : Ui.Row(10, [.. latest.Select(s => Tile(s, () => Show(s)).Grow())]));
        foreach (var year in years.Skip(1)) column.Children.Add(Row("sparkles", L.F("Recap %@", year.ToString()), _ => Show(RecapSpan.Year(year))));
        var (oldMonths, oldWeeks) = (months.Except(latest).ToList(), weeks.Except(latest).ToList());
        if (oldMonths.Count + oldWeeks.Count > 0)
            column.Children.Add(Row("calendar", L.T("Earlier Months and Weeks"), from => Menus.Show(from,
                [.. oldMonths.Select(s => new MenuLine(s.Title(), "calendar", () => Show(s))), MenuLine.Gap, .. oldWeeks.Select(s => new MenuLine(s.Title(), "calendar", () => Show(s)))])));
        return column;
    }

    private static Control Row(string symbol, string title, Action<Control> tapped)
    {
        var row = new Press { Height = 48, Child = Ui.Rounded(Ui.Row(12, Ui.Icon(symbol, 20, Look.Accent), Ui.Text(title).Grow(), Ui.Icon("chevron.right", 14, Look.Tertiary)).PadX(14), Look.Fill, 14) };
        row.OnTap = () => tapped(row);
        return row.Named(title);
    }

    /// <summary>On top of Home: the Recap of the last week or month at the start of the next one until it is closed, else a row
    /// with this week's minutes that opens Stats. From the play log only.</summary>
    public static Control? OnHome(Action changed)
    {
        var (settings, plays) = (Model.Settings, Model.PlayLog.Plays);
        if (!settings.HomeStats || plays.Count == 0) return null;
        if (RecapSpan.Due(plays, settings.ClosedRecaps, DateTimeOffset.Now) is { } span)
            return Tile(span, () => Open(span), () =>
            {
                settings.ClosedRecaps = [.. settings.ClosedRecaps.Where(id => id != span.Id).Append(span.Id).TakeLast(10)];
                settings.Save();
                changed();
            }).PadX(Ui.Gutter);
        var week = RecapSpan.Current(RecapKind.Week, DateTimeOffset.Now);
        var start = week.Start();
        double seconds = 0;
        for (var i = plays.Count - 1; i >= 0 && plays[i].At >= start; i--) seconds += plays[i].Seconds;
        var minutes = (int)(seconds / 60);
        return new Press
        {
            OnTap = () => Model.Open(new StatsPage()),
            OnHold = from => Menus.Show(from, [new MenuLine(L.T("Hide from Home"), "eye.slash", () => { settings.HomeStats = false; settings.Save(); changed(); })]),
            Child = Ui.Rounded(Ui.Row(12, Ui.Icon("chart.bar.fill", 21, Look.Accent).Frame(28, 28),
                Ui.Column(1, Ui.Text(L.T("Stats & Recap"), Style.Headline), Ui.Text(minutes > 0 ? L.F("%lld minutes this week", minutes) : L.T("Nothing played this week yet"), Style.Subheadline, Look.Secondary)).Grow(),
                Ui.Icon("chevron.right", 14, Look.Tertiary)), Look.Fill, 14, new Thickness(14, 10)),
        }.Named(L.T("Stats & Recap")).PadX(Ui.Gutter);
    }
}
