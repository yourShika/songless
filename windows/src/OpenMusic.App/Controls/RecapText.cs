using System.Globalization;
using OpenMusic.App.Services;
using OpenMusic.Core.Library;

namespace OpenMusic.App.Controls;

/// <summary>What the Recap calls its stretch (iOS RecapText.swift): the year, "November 2026" or the week's days.</summary>
internal static class RecapText
{
    /// <summary>Months and days in the app's language, not the region's.</summary>
    private static CultureInfo Language => CultureInfo.GetCultureInfo(Strings.Current switch { "de" => "de-DE", "pl" => "pl-PL", _ => "en-US" });

    /// <summary>"2026", "November 2026", "Nov 30 – Dec 6".</summary>
    public static string Title(RecapSpan span) => span.Kind switch
    {
        RecapKind.Year => span.First.Year.ToString(CultureInfo.InvariantCulture),
        RecapKind.Month => $"{Month(span)} {span.First.Year.ToString(CultureInfo.InvariantCulture)}",
        _ => $"{Day(span.First)} – {Day(span.LastDay)}",
    };

    /// <summary>"November", as the month is named on its own.</summary>
    public static string Month(RecapSpan span) => Capital(Language.DateTimeFormat.GetMonthName(span.First.Month));

    /// <summary>"Nov 30", "30. Nov.", "30 lis".</summary>
    private static string Day(DateOnly date) => date.ToString(Strings.Current switch { "de" => "d. MMM", "pl" => "d MMM", _ => "MMM d" }, Language);

    /// <summary>The day of a week or month with the most minutes: "Friday", or "November 14".</summary>
    public static string BestDay(RecapSpan span, int day)
    {
        var date = span.First.AddDays(day);
        return span.Kind == RecapKind.Week ? Capital(Language.DateTimeFormat.GetDayName(date.DayOfWeek))
            : date.ToString(Strings.Current switch { "de" => "d. MMMM", "pl" => "d MMMM", _ => "MMMM d" }, Language);
    }

    /// <summary>Under a day's bar: "M" for a Monday, every fifth day of a month.</summary>
    public static string DayLabel(RecapSpan span, int day)
    {
        if (span.Kind == RecapKind.Week) return Capital(Language.DateTimeFormat.GetShortestDayName(span.First.AddDays(day).DayOfWeek));
        return day == 0 || (day + 1) % 5 == 0 ? (day + 1).ToString(CultureInfo.InvariantCulture) : "";
    }

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpper(text[0], Language) + text[1..];
}
