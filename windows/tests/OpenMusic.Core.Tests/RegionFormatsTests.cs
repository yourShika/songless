using System.Globalization;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

/// <summary><see cref="RegionFormats"/>: months and weekdays in the app's language, the rest as the region writes it.</summary>
public sealed class RegionFormatsTests
{
    private static readonly DateTime Day = new(2026, 5, 4, 21, 5, 0);

    [Theory]
    [InlineData("pl", "de-DE", "4 maja", "poniedziałek", "04.05.2026 21:05")]
    [InlineData("en", "de-DE", "4 May", "Monday", "04.05.2026 21:05")]
    [InlineData("de", "pl-PL", "4. Mai", "Montag", "4.05.2026 21:05")]
    [InlineData("en", "pl-PL", "4 May", "Monday", "4.05.2026 21:05")]
    [InlineData("pl", "pl-PL", "4 maja", "poniedziałek", "4.05.2026 21:05")]
    [InlineData("de", "de-DE", "4. Mai", "Montag", "04.05.2026 21:05")]
    public void NamesAreTheLanguagesAndTheRestTheRegions(string language, string region, string day, string weekday, string moment)
    {
        var culture = RegionFormats.For(language, new CultureInfo(region, useUserOverride: false));
        Assert.Equal(day, Day.ToString("M", culture));
        Assert.Equal(weekday, Day.ToString("dddd", culture));
        Assert.Equal(moment, Day.ToString("g", culture));
    }

    [Fact]
    public void AnAmericanRegionKeepsItsClockAndOrder()
    {
        var region = CultureInfo.GetCultureInfo("en-US");
        Assert.Same(region, RegionFormats.For("en", region));
        var culture = RegionFormats.For("de", region);
        Assert.Equal("4. Mai", Day.ToString("M", culture));
        Assert.StartsWith("5/4/2026 9:05", Day.ToString("g", culture));
        Assert.Equal(DayOfWeek.Sunday, culture.DateTimeFormat.FirstDayOfWeek);
    }

    [Fact]
    public void NumbersAndSortingStayTheRegions()
    {
        var region = CultureInfo.GetCultureInfo("de-DE");
        var culture = RegionFormats.For("en", region);
        Assert.Equal("1.234,5", 1234.5.ToString("N1", culture));
        Assert.Equal(region.CompareInfo, culture.CompareInfo);
        Assert.Equal(DayOfWeek.Monday, culture.DateTimeFormat.FirstDayOfWeek);
    }

    /// <summary>A region with a calendar of its own: the names are the months of this one, so the year is too.</summary>
    [Fact]
    public void AnotherCalendarsYearIsntMixedWithOurMonths()
    {
        var culture = RegionFormats.For("en", CultureInfo.GetCultureInfo("th-TH"));
        Assert.Equal("Monday, 4 May 2026", Day.ToString("D", culture));
        Assert.Contains("2026", Day.ToString("d", culture));
    }

    [Fact]
    public void TheShortDayHasTheShortMonth()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            foreach (var (language, region, expected) in new[] { ("pl", "de-DE", "14 gru"), ("de", "de-DE", "14. Dez"), ("en", "de-DE", "14 Dec"), ("en", "en-US", "Dec 14") })
            {
                CultureInfo.CurrentCulture = RegionFormats.For(language, CultureInfo.GetCultureInfo(region));
                Assert.Equal(expected, RegionFormats.ShortDay(new DateTime(2026, 12, 14)).TrimEnd('.'));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}
