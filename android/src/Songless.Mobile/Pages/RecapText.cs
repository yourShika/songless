using Avalonia.Media;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Pages;

/// <summary>What the Recap calls its stretch: the year, "November 2026" or the week's days (RecapText.swift).</summary>
public static class RecapText
{
    /// <summary>"2026", "November 2026", "Nov 30 – Dec 6".</summary>
    public static string Title(this RecapSpan span) => span.Kind switch
    {
        RecapKind.Year => span.First.Year.ToString(),
        RecapKind.Month => $"{MonthName(span.First.Month)} {span.First.Year}",
        _ => $"{DayNames.Short(Date(span.First))} – {DayNames.Short(Date(span.LastDay))}",
    };

    /// <summary>Large on the intro and the cards: "2026", "November", "Your week".</summary>
    public static string BigTitle(this RecapSpan span) => span.Kind switch
    {
        RecapKind.Year => span.First.Year.ToString(), RecapKind.Month => MonthName(span.First.Month), _ => L.T("Your week"),
    };

    private static DateTime Date(DateOnly day) => day.ToDateTime(TimeOnly.MinValue);

    /// <param name="month">From 1.</param>
    public static string MonthName(int month) => DayNames.Capital(L.Culture.DateTimeFormat.GetMonthName(month));

    /// <summary>The day of a week or a month with the most minutes: "Friday", or "November 14".</summary>
    public static string BestDayName(this RecapSpan span, int index)
    {
        var day = Date(span.First.AddDays(index));
        return DayNames.Capital(span.Kind == RecapKind.Week ? L.Culture.DateTimeFormat.GetDayName(day.DayOfWeek) : DayNames.Long(day));
    }

    /// <summary>Under a day's bar: the weekday's letter, or every fifth day of a month.</summary>
    public static string DayLabel(this RecapSpan span, int index) => span.Kind == RecapKind.Week
        ? DayNames.Capital(L.Culture.DateTimeFormat.GetDayName(span.First.AddDays(index).DayOfWeek))[..1]
        : index == 0 || (index + 1) % 5 == 0 ? (index + 1).ToString() : "";

    /// <summary>"42 minutes more than the week before"; null when there is nothing to compare with.</summary>
    public static string? Compared(this RecapNumbers numbers)
    {
        if (numbers.Span.Kind == RecapKind.Year || numbers.MinutesBefore is not { } before || Math.Abs(numbers.Stats.Minutes - before) < 2) return null;
        var (minutes, more) = (Math.Abs(numbers.Stats.Minutes - before), numbers.Stats.Minutes > before);
        return L.F((numbers.Span.Kind, more) switch
        {
            (RecapKind.Week, true) => "%lld minutes more than the week before",
            (RecapKind.Week, false) => "%lld minutes less than the week before",
            (_, true) => "%lld minutes more than the month before",
            _ => "%lld minutes less than the month before",
        }, minutes);
    }

    private static readonly Color Indigo = Color.Parse("#5E5CE6"), Purple = Color.Parse("#BF5AF2"), Pink = Color.Parse("#FF375F"), Blue = Color.Parse("#0A84FF"), Cyan = Color.Parse("#64D2FF"),
        Teal = Color.Parse("#40C8E0"), Mint = Color.Parse("#63E6E2"), Green = Color.Parse("#30D158"), Orange = Color.Parse("#FF9F0A"), Red = Color.Parse("#FF453A"), Yellow = Color.Parse("#FFD60A");

    /// <summary>Each page's colors, top left first (a 3 × 3 mesh).</summary>
    public static readonly Color[][] Palettes =
    [
        [Indigo, Purple, Pink, Blue, Purple, Pink, Cyan, Indigo, Purple],
        [Teal, Cyan, Blue, Mint, Teal, Indigo, Green, Teal, Blue],
        [Orange, Red, Pink, Yellow, Orange, Red, Orange, Pink, Purple],
        [Pink, Purple, Indigo, Red, Pink, Purple, Orange, Red, Pink],
        [Blue, Indigo, Purple, Cyan, Blue, Indigo, Teal, Blue, Purple],
        [Green, Mint, Teal, Green, Teal, Cyan, Mint, Green, Blue],
        [Red, Orange, Yellow, Pink, Red, Orange, Purple, Pink, Red],
        [Cyan, Blue, Indigo, Teal, Cyan, Purple, Blue, Indigo, Pink],
    ];

    /// <summary>The colors on its card: each kind has its own.</summary>
    public static Color[] Palette(this RecapSpan span) => Palettes[span.Kind switch { RecapKind.Year => 0, RecapKind.Month => 3, _ => 1 }];

    /// <summary>"Night Owl" and friends, from the hour most played.</summary>
    public static string KindTitle(IReadOnlyList<int> hours) => L.T(ListeningStats.Kind(hours) switch
    {
        ListenerKind.EarlyBird => "Early Bird", ListenerKind.Daytime => "Daytime Listener", ListenerKind.Evening => "Evening Listener", _ => "Night Owl",
    });

    public static string KindLine(IReadOnlyList<int> hours) => ListeningStats.Kind(hours) switch
    {
        ListenerKind.None => "",
        ListenerKind.EarlyBird => L.T("Early Bird: most of your music plays in the morning."),
        ListenerKind.Daytime => L.T("Daytime Listener: your music keeps you company through the day."),
        ListenerKind.Evening => L.T("Evening Listener: your music comes on after the day is done."),
        _ => L.T("Night Owl: most of your music plays late at night."),
    };
}
