using System.Globalization;
using OpenMusic.App.Services;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Controls;

/// <summary>What the Recap calls its stretch (iOS RecapText.swift): the year, "November 2026" or the week's days.</summary>
internal static class RecapText
{
    /// <summary>"2026", "November 2026", "Nov 30 – Dec 6".</summary>
    public static string Title(RecapSpan span) => span.Kind switch
    {
        RecapKind.Year => span.First.Year.ToString(CultureInfo.InvariantCulture),
        RecapKind.Month => $"{Month(span)} {span.First.Year.ToString(CultureInfo.InvariantCulture)}",
        _ => $"{Day(span.First)} – {Day(span.LastDay)}",
    };

    /// <summary>"November", as the month is named on its own.</summary>
    public static string Month(RecapSpan span) => Capital(CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(span.First.Month));

    /// <summary>"Nov 30", "30. Nov.", "30 lis".</summary>
    private static string Day(DateOnly date) => RegionFormats.ShortDay(date.ToDateTime(TimeOnly.MinValue));

    /// <summary>The day of a week or month with the most minutes: "Friday", or "November 14".</summary>
    public static string BestDay(RecapSpan span, int day)
    {
        var date = span.First.AddDays(day);
        return span.Kind == RecapKind.Week ? Capital(CultureInfo.CurrentCulture.DateTimeFormat.GetDayName(date.DayOfWeek))
            : date.ToString("M", CultureInfo.CurrentCulture);
    }

    /// <summary>Under a day's bar: "M" for a Monday, every fifth day of a month.</summary>
    public static string DayLabel(RecapSpan span, int day)
    {
        if (span.Kind == RecapKind.Week) return Capital(CultureInfo.CurrentCulture.DateTimeFormat.GetShortestDayName(span.First.AddDays(day).DayOfWeek));
        return day == 0 || (day + 1) % 5 == 0 ? (day + 1).ToString(CultureInfo.InvariantCulture) : "";
    }

    /// <summary>A name that starts a line. Upper case is the language's, not the region's.</summary>
    public static string Capital(string text) => text.Length == 0 ? text : char.ToUpper(text[0], CultureInfo.CurrentUICulture) + text[1..];
}
