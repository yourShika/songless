using System.Globalization;
using System.Reflection;
using System.Text;
using System.Xml.Linq;

namespace Songless.Mobile.Design;

/// <summary>
/// The app's text. The keys and translations are the iPhone app's own Localizable.strings and .stringsdict (linked into
/// this assembly), so both phones say the same thing. <see cref="T"/> takes the English key; <see cref="F"/> fills %@ and
/// %lld in the order they stand.
/// </summary>
public static class L
{
    public static readonly string[] Languages = ["en", "de", "pl"];
    private static Dictionary<string, string> _strings = [];
    private static Dictionary<string, Plural> _plurals = [];

    /// <summary>A text with "%1$#@songs@" where a number and its noun stand, and the forms of each.</summary>
    internal sealed record Plural(string Format, Dictionary<string, Dictionary<string, string>> Nouns);

    public static string Current { get; private set; } = "en";
    /// <summary>For <c>string.Format</c> and dates.</summary>
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en-US");
    public static event Action? Changed;

    /// <param name="setting">"system", or one of <see cref="Languages"/>.</param>
    public static void Apply(string? setting)
    {
        var two = setting is not null && Languages.Contains(setting) ? setting : CultureInfo.InstalledUICulture.TwoLetterISOLanguageName;
        Current = Languages.Contains(two) ? two : "en";
        Culture = CultureInfo.GetCultureInfo(Current switch { "de" => "de-DE", "pl" => "pl-PL", _ => "en-US" });
        _strings = Parse(Read($"{Current}.Localizable.strings"));
        // What only the Android app says.
        foreach (var (key, value) in Parse(Read($"{Current}.Android.strings"))) _strings[key] = value;
        _plurals = ParsePlurals(Read($"{Current}.Localizable.stringsdict"));
        Changed?.Invoke();
    }

    public static string T(string english) => _strings.TryGetValue(english, out var text) ? text : english;

    /// <summary>A text with values: "%@" takes text, "%lld" a number. A key with plural forms takes the one its number asks
    /// for, each number its own.</summary>
    public static string F(string english, params object?[] args)
    {
        var text = T(english);
        if (_plurals.TryGetValue(english, out var plural) && Array.FindIndex(args, a => a is int or long) is >= 0 and var first)
            text = Noun.Replace(plural.Format, m =>
            {
                var at = m.Groups[1].Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) - 1 : first;
                if (at >= args.Length || args[at] is not (int or long) || !plural.Nouns.TryGetValue(m.Groups[2].Value, out var forms)) return "";
                var form = forms.GetValueOrDefault(Form(Convert.ToInt64(args[at], CultureInfo.InvariantCulture))) ?? forms.GetValueOrDefault("other") ?? "";
                // The number inside the form is that same value.
                return form.Replace("%lld", $"%{at + 1}$lld", StringComparison.Ordinal);
            });
        return Fill(text, args);
    }

    private static readonly System.Text.RegularExpressions.Regex Noun = new(@"%(?:(\d+)\$)?#@(\w+)@");

    /// <summary>The plural form of a number in the app's language (CLDR).</summary>
    private static string Form(long n)
    {
        if (Current != "pl") return n == 1 ? "one" : "other";
        if (n == 1) return "one";
        var (ten, hundred) = (n % 10, n % 100);
        return ten is >= 2 and <= 4 && hundred is < 12 or > 14 && ten is >= 2 and <= 4 ? "few" : "many";
    }

    private static string Fill(string text, object?[] args)
    {
        var sb = new StringBuilder(text.Length + 16);
        var next = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '%' || i + 1 >= text.Length) { sb.Append(text[i]); continue; }
            if (text[i + 1] == '%') { sb.Append('%'); i++; continue; }
            // %@, %lld, %1$@, %2$lld, %.1f
            var j = i + 1;
            var digits = 0;
            while (j < text.Length && char.IsAsciiDigit(text[j])) digits = digits * 10 + (text[j++] - '0');
            var index = next;
            if (j < text.Length && text[j] == '$' && digits > 0) { index = digits - 1; j++; }
            while (j < text.Length && text[j] is 'l' or '.' or (>= '0' and <= '9')) j++;
            if (j >= text.Length || text[j] is not ('@' or 'd' or 'f' or 'u')) { sb.Append('%'); continue; }
            if (index < args.Length) sb.Append(args[index] is IFormattable f ? f.ToString(null, Culture) : args[index]?.ToString());
            next = index + 1;
            i = j;
        }
        return sb.ToString();
    }

    private static string Read(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("L10n." + name);
        return stream is null ? "" : new StreamReader(stream, Encoding.UTF8).ReadToEnd();
    }

    /// <summary>Apple's .strings: comments and <c>"key" = "value";</c>.</summary>
    internal static Dictionary<string, string> Parse(string text)
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        string? key = null;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '/' && i + 1 < text.Length)
            {
                if (text[i + 1] == '*') { i = text.IndexOf("*/", i + 2, StringComparison.Ordinal) is var end and >= 0 ? end + 1 : text.Length; continue; }
                if (text[i + 1] == '/') { i = text.IndexOf('\n', i) is var line and >= 0 ? line : text.Length; continue; }
            }
            if (text[i] != '"') continue;
            var sb = new StringBuilder();
            for (i++; i < text.Length && text[i] != '"'; i++)
            {
                if (text[i] != '\\' || i + 1 >= text.Length) { sb.Append(text[i]); continue; }
                i++;
                sb.Append(text[i] switch { 'n' => '\n', 't' => '\t', var c => c });
            }
            if (key is null) key = sb.ToString();
            else
            {
                found[key] = sb.ToString();
                key = null;
            }
        }
        return found;
    }

    /// <summary>.stringsdict: each key's format text and the forms of its nouns.</summary>
    internal static Dictionary<string, Plural> ParsePlurals(string xml)
    {
        var found = new Dictionary<string, Plural>(StringComparer.Ordinal);
        if (xml.Length == 0) return found;
        static IEnumerable<(string Key, XElement Value)> Entries(XElement dict)
        {
            var parts = dict.Elements().ToList();
            for (var i = 0; i + 1 < parts.Count; i += 2) yield return (parts[i].Value, parts[i + 1]);
        }
        var start = xml.IndexOf("<plist", StringComparison.Ordinal);
        foreach (var (key, value) in Entries(XElement.Parse(xml[Math.Max(0, start)..]).Element("dict")!))
        {
            var parts = Entries(value).ToList();
            var format = parts.FirstOrDefault(p => p.Key == "NSStringLocalizedFormatKey").Value?.Value ?? "";
            found[key] = new Plural(format, parts.Where(p => p.Value.Name == "dict").ToDictionary(p => p.Key,
                p => Entries(p.Value).Where(f => !f.Key.StartsWith("NSString", StringComparison.Ordinal)).ToDictionary(f => f.Key, f => f.Value.Value)));
        }
        return found;
    }
}
