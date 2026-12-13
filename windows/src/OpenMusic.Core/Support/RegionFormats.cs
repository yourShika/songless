using System.Globalization;

namespace OpenMusic.Core.Support;

/// <summary>
/// How dates, times and numbers are written: the months and weekdays in the app's language, everything else (the order of
/// a date, the clock, the separators, a week's first day) as Windows' region has it. Set once at launch as every thread's
/// culture, so the rest of the app just asks for <see cref="CultureInfo.CurrentCulture"/>. Sorting stays the region's;
/// files and the hub use the invariant culture.
/// </summary>
public static class RegionFormats
{
    /// <param name="language">en, de or pl.</param>
    public static CultureInfo For(string language, CultureInfo region)
    {
        if (region.TwoLetterISOLanguageName == language) return region;
        var theirs = region.DateTimeFormat;
        // Names and the dates with a name in them; German and Polish know one order for these.
        var dates = (DateTimeFormatInfo)CultureInfo.GetCultureInfo(language switch { "de" => "de-DE", "pl" => "pl-PL", _ => "en-US" }).DateTimeFormat.Clone();
        if (language == "en" && DayComesFirst(theirs.MonthDayPattern))
        {
            dates.MonthDayPattern = "d MMMM";
            dates.LongDatePattern = "dddd, d MMMM yyyy";
        }
        dates.ShortDatePattern = theirs.ShortDatePattern;
        dates.DateSeparator = theirs.DateSeparator;
        dates.ShortTimePattern = theirs.ShortTimePattern;
        dates.LongTimePattern = theirs.LongTimePattern;
        dates.TimeSeparator = theirs.TimeSeparator;
        dates.FirstDayOfWeek = theirs.FirstDayOfWeek;
        dates.CalendarWeekRule = theirs.CalendarWeekRule;
        var culture = (CultureInfo)region.Clone();
        culture.DateTimeFormat = dates;
        return culture;
    }

    /// <summary>"30. Nov.", "30 lis", "Nov 30".</summary>
    public static string ShortDay(DateTime date) =>
        date.ToString(CultureInfo.CurrentCulture.DateTimeFormat.MonthDayPattern.Replace("MMMM", "MMM"), CultureInfo.CurrentCulture);

    /// <summary>"March 5, 2021", "5. März 2021", "5 marca 2021".</summary>
    public static string LongDay(DateTime date, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var day = culture.DateTimeFormat.MonthDayPattern;
        return date.ToString(day + (DayComesFirst(day) ? " yyyy" : ", yyyy"), culture);
    }

    private static bool DayComesFirst(string pattern) => pattern.IndexOf('d') is >= 0 and var day && day < pattern.IndexOf('M');
}
