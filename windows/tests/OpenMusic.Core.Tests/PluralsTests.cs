using System.Globalization;
using System.Xml.Linq;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

/// <summary><see cref="Plurals"/>: a count's text in the form its number asks for, with the texts the app ships.</summary>
public sealed class PluralsTests
{
    private const string Plays = "{0, plural, one {{0} odtworzenie} few {{0} odtworzenia} many {{0} odtworzeń} other {{0} odtworzenia}}";
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    [Theory]
    [InlineData(0, "0 odtworzeń")]
    [InlineData(1, "1 odtworzenie")]
    [InlineData(2, "2 odtworzenia")]
    [InlineData(4, "4 odtworzenia")]
    [InlineData(5, "5 odtworzeń")]
    [InlineData(12, "12 odtworzeń")]
    [InlineData(14, "14 odtworzeń")]
    [InlineData(21, "21 odtworzeń")]
    [InlineData(22, "22 odtworzenia")]
    [InlineData(25, "25 odtworzeń")]
    [InlineData(112, "112 odtworzeń")]
    [InlineData(122, "122 odtworzenia")]
    [InlineData(-3, "-3 odtworzenia")]
    public void PolishHasAFormForOneForAFewAndForMany(int count, string expected) =>
        Assert.Equal(expected, Plurals.Fill(Plays, "pl", Culture, count));

    [Theory]
    [InlineData("en", 0, "other")]
    [InlineData("en", 1, "one")]
    [InlineData("en", 2, "other")]
    [InlineData("en", 21, "other")]
    [InlineData("de", 0, "other")]
    [InlineData("de", 1, "one")]
    [InlineData("de", 101, "other")]
    [InlineData("pl", 1.5, "other")]
    [InlineData("pl", 101, "many")]
    public void TheFormsAreUnicodes(string language, double count, string form) => Assert.Equal(form, Plurals.Form(language, count));

    [Fact]
    public void EachCountOfATextHasItsOwnForm()
    {
        const string text = "{0}: {1, plural, one {{1} utwór} few {{1} utwory} many {{1} utworów} other {{1} utworu}} · {2, plural, one {{2} minuta} few {{2} minuty} many {{2} minut} other {{2} minuty}}.";
        Assert.Equal("Mix: 2 utwory · 1 minuta.", Plurals.Fill(text, "pl", Culture, "Mix", 2, 1));
        Assert.Equal("Mix: 1 utwór · 25 minut.", Plurals.Fill(text, "pl", Culture, "Mix", 1, 25));
    }

    /// <summary>What a placeholder puts in is never read as a form, also when it has braces (a playlist's name).</summary>
    [Fact]
    public void ANameWithBracesStaysAsItIs() =>
        Assert.Equal("5 utworów {0, plural, one {x}}", Plurals.Fill("{0, plural, one {{0} utwór} many {{0} utworów} other {{0}}} {1}", "pl", Culture, 5, "{0, plural, one {x}}"));

    [Fact]
    public void AFormMayLeaveItsNumberOut()
    {
        const string text = "{0, plural, one {The song in {1} wasn't found.} other {None of the {0} songs in {1} were found.}}";
        Assert.Equal("The song in a.csv wasn't found.", Plurals.Fill(text, "en", Culture, 1, "a.csv"));
        Assert.Equal("None of the 3 songs in a.csv were found.", Plurals.Fill(text, "en", Culture, 3, "a.csv"));
    }

    [Fact]
    public void ACountWrittenAnotherWayKeepsItsSpelling()
    {
        const string text = "{0, plural, one {{0} play} other {{0} plays}}";
        Assert.Equal("1,234 plays", Plurals.Fill(text, "en", Culture, new Counted(1234, "1,234")));
        Assert.Equal("+1 play", Plurals.Fill(text, "en", Culture, new Counted(1, "+1")));
        Assert.Equal("1.2K plays", Plurals.Fill(text, "en", Culture, "1.2K"));
    }

    /// <summary>The words under the big numbers of Stats ("1 Minute", not "1 Minuten").</summary>
    [Theory]
    [InlineData("en-US", "Minute|Minutes", "Song|Songs", "Artist|Artists", "Day in a Row|Days in a Row")]
    [InlineData("de-DE", "Minute|Minuten", "Song|Songs", "Künstler|Künstler", "Tag am Stück|Tage am Stück")]
    [InlineData("pl-PL", "Minuta|Minut", "Utwór|Utworów", "Wykonawca|Wykonawców", "Dzień z rzędu|Dni z rzędu")]
    public void TheNumberTilesHaveAWordForOne(string folder, params string[] labels)
    {
        var texts = XDocument.Load(Path.Combine(RepoRoot(), "windows", "src", "OpenMusic.App", "Strings", folder, "Resources.resw"))
            .Descendants("data").Select(d => d.Element("value")!.Value).Where(Plurals.Has).ToList();
        foreach (var label in labels)
            Assert.Contains(texts, t => $"{Plurals.Fill(t, folder[..2], Culture, 1, 1, 1, 1)}|{Plurals.Fill(t, folder[..2], Culture, 5, 5, 5, 5)}" == label);
    }

    /// <summary>Every count text in the app's resources can be filled in, for every form; and "{0} songs" is there as the
    /// iPhone has it.</summary>
    [Theory]
    [InlineData("en", "en-US", "1 song", "2 songs", "5 songs")]
    [InlineData("de", "de-DE", "1 Song", "2 Songs", "5 Songs")]
    [InlineData("pl", "pl-PL", "1 utwór", "2 utwory", "5 utworów")]
    public void TheAppsTextsCanBeFilledIn(string language, string folder, string one, string two, string five)
    {
        var resources = XDocument.Load(Path.Combine(RepoRoot(), "windows", "src", "OpenMusic.App", "Strings", folder, "Resources.resw"));
        var texts = resources.Descendants("data").Select(d => d.Element("value")!.Value).Where(Plurals.Has).ToList();
        Assert.True(texts.Count >= 50, $"only {texts.Count} texts with a count");
        foreach (var text in texts)
            foreach (var n in new[] { 0, 1, 2, 5, 22 })
            {
                var said = Plurals.Fill(text, language, Culture, n, n, n, n);
                Assert.DoesNotContain("{", said);
                Assert.DoesNotContain("plural", said);
                Assert.False(string.IsNullOrWhiteSpace(said), text);
            }
        Assert.Contains(texts, t => Plurals.Fill(t, language, Culture, 1) == one && Plurals.Fill(t, language, Culture, 2) == two && Plurals.Fill(t, language, Culture, 5) == five);
    }

    /// <summary>Texts where the word beside a count once had the wrong form: "und 1 weitere", "1 Song … werden gelöscht",
    /// "1 von 12 Songs sind", "3 utwory … zniknie".</summary>
    [Theory]
    [InlineData("de-DE", "and {0} more", 1, null, "und 1 weiterer")]
    [InlineData("de-DE", "and {0} more", 2, null, "und 2 weitere")]
    [InlineData("de-DE", "{0} of {1} transitions on the beat. There is no better order.", 1, 8, "1 von 8 Übergängen im Takt. Besser geht es nicht.")]
    [InlineData("de-DE", "{0} of {1} songs added to “{2}”.", 1, 12, "1 von 12 Songs zu „Mix“ hinzugefügt.")]
    [InlineData("pl-PL", "{0} of {1} songs added to “{2}”.", 3, 5, "Dodano 3 z 5 utworów do „Mix”.")]
    [InlineData("pl-PL", "{0} of {1} songs added to “{2}”.", 1, 1, "Dodano 1 z 1 utworu do „Mix”.")]
    [InlineData("en-US", "{0} songs ({1}) go from this PC. The songs stay on their services and in your playlists.", 1, 8, "1 song (8) goes from this PC. ")]
    [InlineData("de-DE", "{0} songs ({1}) go from this PC. The songs stay on their services and in your playlists.", 1, 8, "1 Song (8) wird von diesem PC gelöscht. ")]
    [InlineData("de-DE", "{0} songs ({1}) go from this PC. The songs stay on their services and in your playlists.", 2, 8, "2 Songs (8) werden von diesem PC gelöscht. ")]
    [InlineData("pl-PL", "{0} songs ({1}) go from this PC. The songs stay on their services and in your playlists.", 3, 8, "3 utwory (8) znikną z tego komputera. ")]
    [InlineData("pl-PL", "{0} songs ({1}) go from this PC. The songs stay on their services and in your playlists.", 5, 8, "5 utworów (8) zniknie z tego komputera. ")]
    public void TheWordsAroundACountAgreeWithIt(string folder, string english, int first, int? second, string start)
    {
        var resources = XDocument.Load(Path.Combine(RepoRoot(), "windows", "src", "OpenMusic.App", "Strings", folder, "Resources.resw"));
        var text = resources.Descendants("data").Single(d => d.Element("comment")!.Value == english).Element("value")!.Value;
        Assert.StartsWith(start, Plurals.Fill(text, folder[..2], Culture, first, second, "Mix"));
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "docs", "backup.md")) && Directory.Exists(Path.Combine(dir.FullName, "iOS"))) return dir.FullName;
        throw new DirectoryNotFoundException("the repository root (docs/backup.md) above " + AppContext.BaseDirectory);
    }
}
