using System.Globalization;
using System.Text;

namespace OpenMusic.Core.Support;

/// <summary>
/// Song and release names made comparable across services (the services share no ids). The part of SongMatching.swift
/// the cross-service pages use: <see cref="Normalize"/> and <see cref="Parts"/> (a title's name and its kind of recording).
/// </summary>
public static class SongMatching
{
    /// <summary>Case and accents folded, as Swift's <c>folding([.caseInsensitive, .diacriticInsensitive])</c>.</summary>
    public static string Fold(string text)
    {
        var d = text.Normalize(NormalizationForm.FormD);
        var b = new StringBuilder(d.Length);
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) b.Append(c);
        return b.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant().Replace('ł', 'l');
    }

    /// <summary>Lowercased, accents folded, without bracketed extras ("(Official Video)", "[Remastered]", "(feat. …)") and
    /// punctuation.</summary>
    public static string Normalize(string text)
    {
        var s = Fold(text);
        foreach (var (open, close) in new[] { ('(', ')'), ('[', ']') })
            while (s.IndexOf(open) is var a and >= 0 && s.IndexOf(close, a) is var z and >= 0) s = s.Remove(a, z - a + 1);
        foreach (var marker in new[] { " - official", " feat. ", " feat ", " ft. ", " ft ", " - remaster", " - live" })
            if (s.IndexOf(marker, StringComparison.Ordinal) is var at and >= 0) s = s[..at];
        return string.Join(' ', Words(s));
    }

    /// <summary>Letters and digits only, split into words.</summary>
    public static List<string> Words(string text) =>
        new string(text.Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();

    /// <summary>A kind of recording that is a different song for the listener: a live take is not the studio one.</summary>
    public enum Version { Live, Remix, Acoustic, SpedUp, Slowed, Instrumental, Demo, Cover, Extended, RadioEdit }

    /// <summary>Swift's raw value, for keys that must read the same on both platforms.</summary>
    public static string RawValue(this Version v) => v switch
    {
        Version.SpedUp => "spedUp",
        Version.RadioEdit => "radioEdit",
        _ => v.ToString().ToLowerInvariant(),
    };

    private static string[][] Marks(Version v) => v switch
    {
        Version.Live => [["live"], ["en", "vivo"], ["ao", "vivo"]],
        Version.Remix => [["remix"], ["rmx"], ["bootleg"], ["vip", "mix"], ["club", "mix"], ["flip"]],
        Version.Acoustic => [["acoustic"], ["unplugged"], ["akustik"], ["akustisch"]],
        Version.SpedUp => [["sped", "up"], ["speed", "up"], ["nightcore"]],
        Version.Slowed => [["slowed"], ["reverb"]],
        Version.Instrumental => [["instrumental"], ["karaoke"], ["off", "vocal"]],
        Version.Demo => [["demo"]],
        Version.Cover => [["cover"]],
        Version.Extended => [["extended"]],
        _ => [["radio", "edit"]],
    };

    /// <summary>Marks that only count in a title's extras (brackets, after " - "): "Live Forever" is not a live take.</summary>
    private static bool NeedsExtras(Version v) => v is Version.Live or Version.Demo or Version.Cover or Version.Extended or Version.RadioEdit or Version.Slowed;

    /// <summary>A title split into the song's name (normalized, without extras and version words) and its kinds of recording.</summary>
    public sealed record TitleParts(string Base, IReadOnlySet<Version> Versions);

    public static TitleParts Parts(string title)
    {
        var main = Fold(title);
        // Extras: everything in brackets, and after " - " ("Song - Live at Wembley", "Song - Acoustic Version").
        var extras = new List<string>();
        foreach (var (open, close) in new[] { ('(', ')'), ('[', ']'), ('{', '}') })
        {
            while (main.IndexOf(open) is var a and >= 0 && main.IndexOf(close, a) is var z and >= 0)
            {
                extras.Add(main[(a + 1)..z]);
                main = main.Remove(a, z - a + 1);
            }
        }
        foreach (var dash in new[] { " - ", " – ", " — " })
        {
            if (main.IndexOf(dash, StringComparison.Ordinal) is var at and >= 0)
            {
                extras.Add(main[(at + dash.Length)..]);
                main = main[..at];
            }
        }
        foreach (var marker in new[] { " feat. ", " feat ", " ft. ", " ft ", " featuring " })
            if (main.IndexOf(marker, StringComparison.Ordinal) is var at and >= 0) main = main[..at];
        var extraWords = extras.Select(Words).ToList();
        var mainWords = Words(main);
        var versions = new HashSet<Version>();
        foreach (var version in Enum.GetValues<Version>())
        {
            foreach (var mark in Marks(version))
            {
                if (extraWords.Any(w => Find(mark, w) is not null)) versions.Add(version);
                if (!NeedsExtras(version) && Find(mark, mainWords) is { } at && at > 0)
                {
                    // "Song Remix", "Song sped up": a version word after the name.
                    versions.Add(version);
                    mainWords.RemoveRange(at, mark.Length);
                }
            }
        }
        return new TitleParts(string.Join(' ', mainWords), versions);
    }

    private static int? Find(string[] mark, List<string> words)
    {
        if (words.Count < mark.Length || mark.Length == 0) return null;
        for (var i = 0; i <= words.Count - mark.Length; i++)
            if (mark.Select((m, k) => words[i + k] == m).All(x => x)) return i;
        return null;
    }
}
