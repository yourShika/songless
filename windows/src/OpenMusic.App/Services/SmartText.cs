using System.Globalization;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Services;

/// <summary>Smart playlists in words, and the examples to start from (iOS: SmartText.swift).</summary>
public static class SmartText
{
    /// <param name="Title">Also the playlist's name, until the listener writes one.</param>
    public sealed record Example(string Id, string Title, string Detail, string Glyph, SmartRules Rules);

    public static IReadOnlyList<Example> Examples { get; } =
    [
        new("month", T("Most Played This Month"), T("What you played most in the last 30 days"), "",
            SmartRules.Of(SmartOrder.MostPlayed, 50, SmartRule.Of(SmartKind.Played) with { Days = 30 })),
        new("forgotten", T("Forgotten Favorites"), T("Songs you like and haven't heard for three months"), "",
            SmartRules.Of(SmartOrder.Random, 50, SmartRule.Of(SmartKind.Liked), SmartRule.Of(SmartKind.Unheard) with { Days = 90 })),
        new("yearAgo", T("A Year Ago Today"), T("What you played around this day last year"), "\uE787",
            SmartRules.Of(SmartOrder.MostPlayed, 50, SmartRule.Of(SmartKind.YearAgo) with { Days = 3 })),
        new("new", T("Newly Added"), T("Songs you added in the last 30 days"), "",
            SmartRules.Of(SmartOrder.Newest, 100, SmartRule.Of(SmartKind.Added) with { Days = 30 })),
        new("once", T("Heard Only Once"), T("Songs you played once, and not in the last week"), "",
            SmartRules.Of(SmartOrder.Random, 50, SmartRule.Of(SmartKind.Played), SmartRule.Of(SmartKind.Played) with { Count = 2, Not = true },
                SmartRule.Of(SmartKind.Unheard) with { Days = 7 })),
        new("running", T("For Running"), T("An hour between 150 and 180 beats per minute"), "",
            SmartRules.Of(SmartOrder.Random, 60, SmartRule.Of(SmartKind.Tempo) with { From = 150, To = 180 }) with { Unit = "minutes" }),
        new("calm", T("Calm Songs"), T("An hour of measured songs with little energy"), "\uE708",
            SmartRules.Of(SmartOrder.Random, 60, SmartRule.Of(SmartKind.Energy) with { To = 35 }) with { Unit = "minutes" }),
        new("offline", T("Offline Mix"), T("Two hours of downloaded songs, mixed up anew each day"), "",
            SmartRules.Of(SmartOrder.Random, 120, SmartRule.Of(SmartKind.Downloaded)) with { Unit = "minutes" }),
    ];

    public static string Name(SmartKind kind) => kind switch
    {
        SmartKind.Played => T("Played"),
        SmartKind.Unheard => T("Not Heard For"),
        SmartKind.YearAgo => T("Played a Year Ago"),
        SmartKind.Liked => T("Liked"),
        SmartKind.Artist => T("Artist"),
        SmartKind.Service => T("Service"),
        SmartKind.Length => T("Length"),
        SmartKind.Tempo => T("Tempo"),
        SmartKind.Key => T("Key"),
        SmartKind.Energy => T("Energy"),
        SmartKind.Added => T("Date Added"),
        SmartKind.Downloaded => T("Downloaded"),
        _ => T("Title"),
    };

    public static string Name(SmartOrder order) => order switch
    {
        SmartOrder.MostPlayed => T("Most Played First"),
        SmartOrder.Newest => T("Newest First"),
        SmartOrder.LongestUnheard => T("Not Heard the Longest"),
        SmartOrder.Random => T("Random, New Each Day"),
        _ => T("Tempo, Slow to Fast"),
    };

    /// <summary>"Liked · not heard for 90 days · Random, New Each Day · up to 50 songs".</summary>
    public static string Describe(SmartRules rules)
    {
        var what = string.Join(rules.All ? " · " : $" {T("or")} ", rules.Rules.Where(r => r.IsComplete).Select(Describe));
        var limit = rules.Limit is not > 0 ? null : rules.IsInMinutes ? F("up to {0} minutes", rules.Limit) : F("up to {0} songs", rules.Limit);
        return Controls.RecapText.Capital(string.Join(" · ", new[] { what, rules.KnownOrder is { } order ? Name(order) : null, limit }.Where(p => !string.IsNullOrEmpty(p))));
    }

    private static string Describe(SmartRule rule)
    {
        var not = rule.Not == true;
        var span = rule.Days is > 0 and var days ? Span(days) : null;
        var times = Math.Max(1, rule.Count ?? 1);
        switch (rule.Known)
        {
            case SmartKind.Played when !not:
                return times == 1 ? span is null ? T("already played") : F("played in the last {0}", span)
                    : span is null ? F("played at least {0} times", times) : F("played at least {0} times in the last {1}", times, span);
            case SmartKind.Played:
                return times == 1 ? span is null ? T("never played") : F("not heard for {0}", span)
                    : span is null ? F("played fewer than {0} times", times) : F("played fewer than {0} times in the last {1}", times, span);
            case SmartKind.Unheard: return F("not heard for {0}", span ?? "");
            case SmartKind.YearAgo: return F(not ? "not played a year ago, give or take {0}" : "played a year ago, give or take {0}", span ?? "");
            case SmartKind.Liked: return T(not ? "not liked" : "liked");
            case SmartKind.Downloaded: return T(not ? "not downloaded" : "downloaded");
            case SmartKind.Artist: return F(not ? "not by {0}" : "by {0}", rule.Text?.Trim() ?? "");
            case SmartKind.Service: return F(not ? "not on {0}" : "on {0}", ProviderIdExtensions.Parse(rule.Text ?? "")?.DisplayName() ?? rule.Text ?? "");
            case SmartKind.Title: return F(not ? "title without “{0}”" : "title with “{0}”", rule.Text?.Trim() ?? "");
            case SmartKind.Added: return F(not ? "added more than {0} ago" : "added in the last {0}", span ?? "");
            case SmartKind.Length: return Range(rule, v => F("{0} min", (v / 60).ToString("0.##", CultureInfo.CurrentCulture)));
            case SmartKind.Tempo: return Range(rule, v => F("{0} BPM", v.ToString("0.##", CultureInfo.CurrentCulture)));
            case SmartKind.Energy: return Range(rule, v => F("energy {0}", v.ToString("0.##", CultureInfo.CurrentCulture)));
            case SmartKind.Key:
                if (SongTraits.KeyOfCamelot(rule.Text) is not { } key) return "";
                return F(not ? "not in {0}" : rule.Count == 1 ? "in {0} or a key that goes with it" : "in {0}", KeyName(key));
            default: return "";
        }
    }

    /// <summary>"8A · A minor".</summary>
    public static string KeyName(int key)
    {
        var notes = T("C,D♭,D,E♭,E,F,F♯,G,A♭,A,B♭,B").Split(',');
        var (note, minor) = SongTraits.Tonic(key);
        var tonic = notes.Length == 12 ? notes[note] : "";
        return SongTraits.Camelot(key) + " · " + F(minor ? "{0} minor" : "{0} major", tonic);
    }

    private static string Range(SmartRule rule, Func<double, string> text) => (rule.From, rule.To) switch
    {
        ({ } from, { } to) => F("{0} to {1}", text(from), text(to)),
        ({ } from, null) => F("from {0}", text(from)),
        (null, { } to) => F("up to {0}", text(to)),
        _ => "",
    };

    /// <summary>A stretch of time as it stands after "in the last" and "for" (German and Polish put it in another case than
    /// "30 days" alone).</summary>
    private static string Span(int days) => days == 1 ? T("24 hours") : F("[span] {0} days", days).Replace("[span] ", "", StringComparison.Ordinal);
}
