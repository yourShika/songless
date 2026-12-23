using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace OpenMusic.Core.Tests;

/// <summary>Every English text the Windows app looks up (<c>T("…")</c>, <c>F("…")</c>) is there in German and Polish; one that
/// isn't would show in English.</summary>
public partial class TranslationTests
{
    [GeneratedRegex("""(?<!\w)(?:T|F|Act)\((?:[^"\n()]*\? )?"((?:[^"\\\n]|\\.)*)"(?: : "((?:[^"\\\n]|\\.)*)")?""")]
    private static partial Regex Lookup { get; }

    [GeneratedRegex("""\\(?:u([0-9A-Fa-f]{4})|(.))""")]
    private static partial Regex Escape { get; }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("pl-PL")]
    public void EveryTextIsTranslated(string language)
    {
        var app = Path.Combine(Windows(), "src", "OpenMusic.App");
        var known = XDocument.Load(Path.Combine(app, "Strings", language, "Resources.resw")).Root!.Elements("data").Select(d => d.Attribute("name")!.Value).ToHashSet();
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        var found = 0;
        foreach (var file in Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories))
        {
            var place = Path.GetRelativePath(app, file);
            if (place.StartsWith("obj", StringComparison.Ordinal) || place.StartsWith("bin", StringComparison.Ordinal) || Path.GetFileName(file).StartsWith("SelfTest", StringComparison.Ordinal)) continue;
            foreach (Match match in Lookup.Matches(File.ReadAllText(file)))
                foreach (var text in match.Groups.Values.Skip(1).Where(g => g.Success).Select(g => Plain(g.Value)))
                {
                    if (!text.Any(char.IsLetter)) continue; // an icon
                    found++;
                    if (!known.Contains(Name(text))) missing.Add($"{place}: {text}");
                }
        }
        Assert.True(found > 1000, $"only {found} texts found");
        Assert.True(missing.Count == 0, $"not in {language} (add them to scripts/windows-strings-extra.json and run scripts/windows-strings.py):\n" + string.Join('\n', missing));
    }

    /// <summary>Settings search knows a page's switches by its Also list: every one of Flow's own is in Transitions'.</summary>
    [Fact]
    public void EveryFlowSwitchIsFoundInSettings()
    {
        var pages = Path.Combine(Windows(), "src", "OpenMusic.App", "Pages");
        var also = File.ReadLines(Path.Combine(pages, "SettingsPage.xaml.cs")).Single(l => l.Contains("yield return new(\"crossfade\"", StringComparison.Ordinal));
        var switches = Switch.Matches(File.ReadAllText(Path.Combine(pages, "SettingsPage.Flow.cs"))).Select(m => m.Groups[1].Value).ToList();
        Assert.True(switches.Count >= 5, $"only {switches.Count} switches found");
        Assert.All(switches, name => Assert.Contains($"\"{name}\"", also));
    }

    [GeneratedRegex("""(?<!\w)Option\(T\("([^"]+)"\)""")]
    private static partial Regex Switch { get; }

    private static string Plain(string literal) => Escape.Replace(literal, m =>
        m.Groups[1].Success ? ((char)int.Parse(m.Groups[1].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString()
        : m.Groups[2].Value switch { "n" => "\n", "t" => "\t", var other => other });

    /// <summary>As Services/Strings.cs and scripts/windows-strings.py name them.</summary>
    private static string Name(string english)
    {
        var h = 0x811C9DC5u;
        foreach (var b in Encoding.UTF8.GetBytes(english))
        {
            h ^= b;
            h *= 0x01000193u;
        }
        return "T_" + h.ToString("X8", CultureInfo.InvariantCulture);
    }

    private static string Windows([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
