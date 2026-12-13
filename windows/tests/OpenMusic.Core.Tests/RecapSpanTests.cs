using System.Globalization;
using System.Text.Json.Nodes;
using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>Weeks and months for the Recap, with the cases both apps read (<c>recap-spans.json</c>, RecapSpanTests.swift).</summary>
public class RecapSpanTests
{
    private static readonly JsonObject Cases =
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "recap-spans.json")))!.AsObject();

    private static IEnumerable<JsonObject> List(string key) => Cases[key]!.AsArray().Select(n => n!.AsObject());

    private static string Text(JsonObject item, string key) => item[key]!.GetValue<string>();

    private static DateTimeOffset Time(string iso) => DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture);

    private static TimeZoneInfo Zone(JsonObject item) => TimeZoneInfo.FindSystemTimeZoneById(Text(item, "zone"));

    /// <summary>[start, count, minutes apart, songs, seconds]; each song has its own artist.</summary>
    private static List<PlayLog.Play> Log(JsonObject item)
    {
        var plays = new List<PlayLog.Play>();
        foreach (var group in item["plays"]!.AsArray().Select(g => g!.AsArray()))
        {
            var names = group[3]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
            for (var i = 0; i < group[1]!.GetValue<int>(); i++)
            {
                var parts = names[i % names.Count].Split(':');
                var track = new Track
                {
                    ProviderID = parts[^1], Provider = parts.Length > 1 ? ProviderId.Spotify : ProviderId.YouTubeMusic, Title = parts[^1],
                    Artists = [new ArtistRef(null, $"Artist {parts[^1]}")],
                };
                plays.Add(new PlayLog.Play { Track = track, At = Time(group[0]!.GetValue<string>()).AddMinutes(i * group[2]!.GetValue<int>()), Seconds = group[4]!.GetValue<int>() });
            }
        }
        return plays;
    }

    [Fact]
    public void TheLastOneIsOver()
    {
        foreach (var item in List("last"))
            foreach (var kind in Enum.GetValues<RecapKind>())
                Assert.Equal(Text(item, kind.ToString().ToLowerInvariant()), RecapSpan.Last(kind, Time(Text(item, "now")), Zone(item)).Id);
    }

    [Fact]
    public void StartsAndEndsAtMidnight()
    {
        foreach (var item in List("ranges"))
        {
            var span = RecapSpan.Parse(Text(item, "span"))!;
            Assert.Equal(Text(item, "span"), span.Id);
            Assert.Equal(Time(Text(item, "start")), span.Start(Zone(item)));
            Assert.Equal(Time(Text(item, "end")), span.End(Zone(item)));
            Assert.Equal(span, span.Moved(3).Moved(-3));
            if (span.Kind != RecapKind.Year) Assert.Equal(item["days"]!.GetValue<int>(), new RecapNumbers(span, [], Zone(item)).Days.Count);
        }
        foreach (var id in Cases["badIds"]!.AsArray()) Assert.Null(RecapSpan.Parse(id!.GetValue<string>()));
    }

    [Fact]
    public void HomeOffersOneAtTheStart()
    {
        foreach (var item in List("due"))
        {
            var closed = item["closed"]!.AsArray().Select(c => c!.GetValue<string>()).ToList();
            var due = RecapSpan.Due(Log(item), closed, Time(Text(item, "now")), Zone(item));
            Assert.True(item["due"]?.GetValue<string>() == due?.Id, $"{Text(item, "name")}: {due?.Id}");
        }
    }

    [Fact]
    public void ThePastOnesNeedEnoughPlays()
    {
        foreach (var item in List("past"))
            Assert.Equal(item["spans"]!.AsArray().Select(s => s!.GetValue<string>()),
                RecapSpan.Past(Enum.Parse<RecapKind>(Text(item, "kind"), ignoreCase: true), Log(item), Time(Text(item, "now")), Zone(item)).Select(s => s.Id));
    }

    [Fact]
    public void NumbersAndPages()
    {
        foreach (var item in List("numbers"))
        {
            var numbers = new RecapNumbers(RecapSpan.Parse(Text(item, "span"))!, Log(item), Zone(item));
            string Pages(IEnumerable<string> pages) => Text(item, "name") + ": " + string.Join(' ', pages);
            Assert.Equal((item["played"]!.GetValue<int>(), item["minutes"]!.GetValue<int>(), item["discoveries"]!.GetValue<int>()),
                (numbers.Stats.Plays, numbers.Stats.Minutes, numbers.Stats.Discoveries));
            Assert.Equal(item["days"]!.AsArray().Select(d => d!.GetValue<int>()), numbers.Days);
            Assert.Equal((item["best"]?.GetValue<int>(), item["before"]?.GetValue<int>()), (numbers.BestDay, numbers.MinutesBefore));
            Assert.Equal(Pages(item["pages"]!.AsArray().Select(p => p!.GetValue<string>())),
                Pages(numbers.Pages.Select(p => char.ToLowerInvariant(p.ToString()[0]) + p.ToString()[1..])));
        }
    }
}
