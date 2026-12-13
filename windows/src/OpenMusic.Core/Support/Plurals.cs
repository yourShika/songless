using System.Globalization;
using System.Text;

namespace OpenMusic.Core.Support;

/// <summary>A count that is written another way than its digits ("1,234", "1.2M", "+2"). <see cref="Plurals"/> picks the
/// form by <see cref="Value"/> and shows <see cref="Text"/>.</summary>
public readonly record struct Counted(double Value, string Text)
{
    public override string ToString() => Text;
}

/// <summary>
/// Texts with a count in them, in the form the number asks for: "1 play", "2 plays"; in Polish "1 odtworzenie",
/// "2 odtworzenia", "5 odtworzeń". The forms come from the iPhone app's Localizable.stringsdict; scripts/windows-strings.py
/// writes them into one text as ICU does: "{0, plural, one {{0} play} other {{0} plays}} · {1}".
/// </summary>
public static class Plurals
{
    private const string Mark = ", plural, ";

    public static bool Has(string text) => text.Contains(Mark, StringComparison.Ordinal);

    /// <summary>The plural category of a whole number, as Unicode (CLDR) has it: en and de know one and other, pl one,
    /// few, many. A fraction is "other" everywhere.</summary>
    public static string Form(string language, double count)
    {
        var n = Math.Abs(count);
        if (double.IsNaN(n) || n != Math.Floor(n)) return "other";
        if (n == 1) return "one";
        if (language != "pl") return "other";
        return n % 10 is >= 2 and <= 4 && n % 100 is not (>= 12 and <= 14) ? "few" : "many";
    }

    /// <summary>Picks the forms of <paramref name="text"/> and puts the arguments in.</summary>
    public static string Fill(string text, string language, IFormatProvider culture, params object?[] args)
    {
        var result = new StringBuilder();
        for (var at = 0; at < text.Length;)
        {
            var digits = at + 1;
            while (digits < text.Length && char.IsAsciiDigit(text[digits])) digits++;
            if (text[at] != '{' || string.CompareOrdinal(text, digits, Mark, 0, Mark.Length) != 0)
            {
                result.Append(text[at++]);
                continue;
            }
            var count = args[int.Parse(text.AsSpan(at + 1, digits - at - 1), CultureInfo.InvariantCulture)];
            var form = Form(language, count switch
            {
                Counted c => c.Value,
                int or long or double => Convert.ToDouble(count, CultureInfo.InvariantCulture),
                // A count that came as text: nothing says which form it takes.
                _ => double.NaN,
            });
            string? picked = null, other = null;
            for (at = digits + Mark.Length; text[at] != '}';)
            {
                var open = text.IndexOf('{', at);
                var name = text[at..open].Trim();
                var depth = 1;
                for (at = open + 1; depth > 0; at++) depth += text[at] switch { '{' => 1, '}' => -1, _ => 0 };
                var words = text[(open + 1)..(at - 1)];
                if (name == form) picked = words;
                if (name == "other") other = words;
                while (text[at] == ' ') at++;
            }
            at++;
            result.Append(picked ?? other ?? "");
        }
        return string.Format(culture, result.ToString(), args);
    }
}
