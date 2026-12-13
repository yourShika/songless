using System.Text.Json;
using System.Text.Json.Nodes;
using OpenMusic.Core.Library;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>Moved, chosen and translated lyrics, and what is remembered of them. The Swift twins are
/// Tests/SonglessLogicTests/LyricsToolsTests.swift and Tests/SonglessHubKitTests/LyricsRecordsTests.swift; the cases are in
/// Fixtures/swift/lyrics.json (made-up lines).</summary>
public sealed class LyricsToolsTests
{
    private static readonly JsonObject Root = (JsonObject)JsonNode.Parse(Fixture("swift/lyrics"))!;
    private static IEnumerable<JsonNode> Cases(string name) => Root[name]!.AsArray().Select(c => c!);
    private static Lyrics Read(JsonNode lines) => new([.. lines.AsArray().Select(l => new LyricLine((double?)l!["time"], (string)l["text"]!))]);

    [Fact]
    public void Choices()
    {
        foreach (var c in Cases("choices"))
        {
            var text = (string)c["text"]!;
            var wanted = (bool?)c["off"] == true ? LyricsChoice.Off : (int?)c["lrclib"] is { } id ? new LyricsChoice(id) : null;
            Assert.Equal(wanted, LyricsChoice.Parse(text));
            if (wanted is not null) Assert.Equal(text, wanted.Text);
        }
        Assert.Null(LyricsChoice.Parse(null));
    }

    [Fact]
    public void Offsets()
    {
        foreach (var c in Cases("moves")) Assert.Equal((int)c["want"]!, LyricsOffset.Moved((int)c["ms"]!, (int)c["by"]!));
        foreach (var c in Cases("synced")) Assert.Equal((int)c["want"]!, LyricsOffset.Synced((double)c["line"]!, (double)c["now"]!));
        foreach (var c in Cases("texts")) Assert.Equal((string)c["want"]!, LyricsOffset.Text((int)c["ms"]!));
        Assert.Equal("+1,5", LyricsOffset.Text(1500, ","));
        Assert.Equal(0, LyricsOffset.Synced(double.NaN, 1));
        foreach (var c in Cases("moved"))
            Assert.Equal(c["want"]!.AsArray().Select(t => (double?)t), Read(c["lines"]!).Moved((int)c["ms"]!).Lines.Select(l => l.Time));
    }

    /// <summary>Each tap is on the lyrics as the tap before left them.</summary>
    [Fact]
    public void LinesTappedOneAfterTheOther()
    {
        foreach (var c in Cases("taps"))
        {
            var lyrics = new Lyrics([.. c["lines"]!.AsArray().Select(t => new LyricLine((double)t!, "first test line"))]);
            var offset = 0;
            foreach (var tap in c["taps"]!.AsArray())
            {
                var shown = lyrics.Moved(offset).Lines[(int)tap!["line"]!].Time!.Value;
                offset = LyricsOffset.Synced(shown, offset, (double)tap["now"]!);
                Assert.Equal((int)tap["want"]!, offset);
            }
        }
    }

    [Fact]
    public void Translations()
    {
        foreach (var c in Cases("keys")) Assert.Equal((string?)c["key"], LyricsTranslation.Key((string)c["text"]!));
        foreach (var c in Cases("below"))
        {
            var translations = c["translations"]!.AsObject().ToDictionary(t => t.Key, t => (string)t.Value!);
            Assert.Equal(c["want"]!.AsArray().Select(t => (string?)t), LyricsTranslation.Below(Read(c["lines"]!), translations));
            Assert.Equal((bool)c["covers"]!, LyricsTranslation.Covers(Read(c["lines"]!), translations));
        }
    }

    [Fact]
    public void TranslationsThatCameWithTheLyrics()
    {
        foreach (var c in Cases("included"))
        {
            var found = LyricsTranslation.Included(Read(c["lines"]!));
            Assert.Equal(c["want"]?.AsArray().Select(t => (string)t!), found?.Lyrics.Lines.Select(l => l.Text));
            Assert.Equal(c["below"]?.AsArray().Select(t => (string?)t), found?.Below);
        }
    }

    [Fact]
    public void AnOffsetThatIsNoneIsLeftOut()
    {
        LyricsRecord Parse(string json) => JsonSerializer.Deserialize(json, LyricsCollections.Lyrics.Type)!;
        Assert.Equal(new LyricsRecord { OffsetMs = -1500, Choice = "lrclib:7" }, Parse("""{"offsetMs":-1500,"choice":"lrclib:7"}"""));
        foreach (var odd in new[] { "1e19", "\"x\"", "true", "3600001", "0" })
            Assert.Equal(new LyricsRecord { Choice = "none" }, Parse($$"""{"offsetMs":{{odd}},"choice":"none"}"""));
        Assert.True(Parse("{}").IsEmpty);
        Assert.Equal("{}", JsonSerializer.Serialize(new LyricsRecord(), LyricsCollections.Lyrics.Type));
    }
}
