using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Lists;

/// <summary>Smart playlists in words, and the examples to start from (SmartText.swift).</summary>
public static class SmartText
{
    /// <param name="Title">Also the playlist's name, until the listener writes one.</param>
    public sealed record Example(string Id, string Title, string Detail, string Symbol, SmartRules Rules);

    public static IReadOnlyList<Example> Examples =>
    [
        new("month", L.T("Most Played This Month"), L.T("What you played most in the last 30 days"), "chart.bar.fill",
            SmartRules.Of(SmartOrder.MostPlayed, 50, SmartRule.Of(SmartKind.Played) with { Days = 30 })),
        new("forgotten", L.T("Forgotten Favorites"), L.T("Songs you like and haven't heard for three months"), "heart.fill",
            SmartRules.Of(SmartOrder.Random, 50, SmartRule.Of(SmartKind.Liked), SmartRule.Of(SmartKind.Unheard) with { Days = 90 })),
        new("yearAgo", L.T("A Year Ago Today"), L.T("What you played around this day last year"), "calendar",
            SmartRules.Of(SmartOrder.MostPlayed, 50, SmartRule.Of(SmartKind.YearAgo) with { Days = 3 })),
        new("new", L.T("Newly Added"), L.T("Songs you added in the last 30 days"), "plus.circle.fill",
            SmartRules.Of(SmartOrder.Newest, 100, SmartRule.Of(SmartKind.Added) with { Days = 30 })),
        new("once", L.T("Heard Only Once"), L.T("Songs you played once, and not in the last week"), "1.circle.fill",
            SmartRules.Of(SmartOrder.Random, 50, SmartRule.Of(SmartKind.Played), SmartRule.Of(SmartKind.Played) with { Count = 2, Not = true },
                SmartRule.Of(SmartKind.Unheard) with { Days = 7 })),
        new("running", L.T("For Running"), L.T("An hour between 150 and 180 beats per minute"), "figure.run",
            SmartRules.Of(SmartOrder.Random, 60, SmartRule.Of(SmartKind.Tempo) with { From = 150, To = 180 }) with { Unit = "minutes" }),
        new("calm", L.T("Calm Songs"), L.T("An hour of measured songs with little energy"), "moon.fill",
            SmartRules.Of(SmartOrder.Random, 60, SmartRule.Of(SmartKind.Energy) with { To = 35 }) with { Unit = "minutes" }),
        new("offline", L.T("Offline Mix"), L.T("Two hours of downloaded songs, mixed up anew each day"), "arrow.down.circle.fill",
            SmartRules.Of(SmartOrder.Random, 120, SmartRule.Of(SmartKind.Downloaded)) with { Unit = "minutes" }),
    ];

    public static string Name(SmartKind kind) => L.T(kind switch
    {
        SmartKind.Played => "Played", SmartKind.Unheard => "Not Heard For", SmartKind.YearAgo => "Played a Year Ago", SmartKind.Liked => "Liked",
        SmartKind.Artist => "Artist", SmartKind.Service => "Service", SmartKind.Length => "Length", SmartKind.Tempo => "Tempo", SmartKind.Key => "Key", SmartKind.Energy => "Energy", SmartKind.Added => "Date Added",
        SmartKind.Downloaded => "Downloaded", _ => "Title",
    });

    public static string Name(SmartOrder order) => L.T(order switch
    {
        SmartOrder.MostPlayed => "Most Played First", SmartOrder.Newest => "Newest First", SmartOrder.LongestUnheard => "Not Heard the Longest",
        SmartOrder.Random => "Random, New Each Day", _ => "Tempo, Slow to Fast",
    });

    /// <summary>"liked · not heard for 90 days · Random, New Each Day · up to 50 songs".</summary>
    public static string Describe(SmartRules rules)
    {
        var what = string.Join(rules.All ? " · " : $" {L.T("or")} ", rules.Rules.Where(r => r.IsComplete).Select(Describe).Where(d => d.Length > 0));
        var limit = rules.Limit is not (> 0 and var most) ? null : L.F(rules.IsInMinutes ? "up to %lld minutes" : "up to %lld songs", most);
        return string.Join(" · ", new[] { what, rules.KnownOrder is { } order ? Name(order) : null, limit }.Where(p => !string.IsNullOrEmpty(p)));
    }

    private static string Describe(SmartRule rule)
    {
        var not = rule.Not == true;
        var span = rule.Days is > 0 and var days ? Span(days) : null;
        var words = rule.Text?.Trim() ?? "";
        return rule.Known switch
        {
            SmartKind.Played => Played(Math.Max(1, rule.Count ?? 1), not, span),
            SmartKind.Unheard => L.F("not heard for %@", span),
            SmartKind.YearAgo => L.F(not ? "not played a year ago, give or take %@" : "played a year ago, give or take %@", span),
            SmartKind.Liked => L.T(not ? "not liked" : "liked"),
            SmartKind.Downloaded => L.T(not ? "not downloaded" : "downloaded"),
            SmartKind.Artist => L.F(not ? "not by %@" : "by %@", words),
            SmartKind.Service => L.F(not ? "not on %@" : "on %@", ProviderIdExtensions.Parse(words)?.DisplayName() ?? words),
            SmartKind.Title => L.F(not ? "title without “%@”" : "title with “%@”", words),
            SmartKind.Added => L.F(not ? "added more than %@ ago" : "added in the last %@", span),
            SmartKind.Length => Range(rule, v => L.F("%@ min", Number(v / 60))),
            SmartKind.Tempo => Range(rule, v => L.F("%@ BPM", Number(v))),
            SmartKind.Energy => Range(rule, v => L.F("energy %@", Number(v))),
            SmartKind.Key => SongTraits.KeyOfCamelot(words) is { } key
                ? L.F(not ? "not in %@" : rule.Count == 1 ? "in %@ or a key that goes with it" : "in %@", KeyName(key)) : "",
            _ => "",
        };
    }

    /// <summary>"8A · A minor".</summary>
    public static string KeyName(int key)
    {
        var notes = L.T("C,D♭,D,E♭,E,F,F♯,G,A♭,A,B♭,B").Split(',');
        var (note, minor) = SongTraits.Tonic(key);
        return SongTraits.Camelot(key) + " · " + L.F(minor ? "%@ minor" : "%@ major", notes.Length == 12 ? notes[note] : "");
    }

    private static string Played(int count, bool not, string? span)
    {
        var times = count.ToString(L.Culture);
        return (not, count == 1, span) switch
        {
            (false, true, null) => L.T("already played"),
            (false, true, _) => L.F("played in the last %@", span),
            (false, false, null) => L.F("played at least %@ times", times),
            (false, false, _) => L.F("played at least %@ times in the last %@", times, span),
            (true, true, null) => L.T("never played"),
            (true, true, _) => L.F("not heard for %@", span),
            (true, false, null) => L.F("played fewer than %@ times", times),
            (true, false, _) => L.F("played fewer than %@ times in the last %@", times, span),
        };
    }

    private static string Range(SmartRule rule, Func<double, string> text) => (rule.From, rule.To) switch
    {
        ({ } from, { } to) => L.F("%@ to %@", text(from), text(to)),
        ({ } from, null) => L.F("from %@", text(from)),
        (null, { } to) => L.F("up to %@", text(to)),
        _ => "",
    };

    public static string Number(double value) => value.ToString("0.##", L.Culture);

    /// <summary>A stretch of time as it stands after "in the last" and "for" (German and Polish put it in another case than
    /// "30 days" alone).</summary>
    private static string Span(int days) => days == 1 ? L.T("24 hours") : L.F("[span] %@ days", days.ToString(L.Culture)).Replace("[span] ", "", StringComparison.Ordinal);
}
