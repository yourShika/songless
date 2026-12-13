using System.Globalization;
using System.Text.Json.Nodes;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

/// <summary>songless:// links and what was asked to hear: the same cases as the iPhone (SonglessCommandTests.swift).</summary>
public class SonglessCommandTests
{
    private static JsonNode Fixture(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", name + ".json")))!;

    /// <summary>A command as the fixture writes it.</summary>
    private static string? Text(SonglessCommand? command)
    {
        static string Low(Enum value) => value.ToString().ToLowerInvariant();
        static string Plain(double value) => value.ToString(CultureInfo.InvariantCulture);
        static string Shuffled(bool on) => on ? " shuffle" : "";
        return command switch
        {
            null => null,
            SonglessCommand.Control c => "control " + Low(c.Action),
            SonglessCommand.Like => "like",
            SonglessCommand.PlayPlaylist p => $"playlist '{p.Name}'" + Shuffled(p.Shuffle),
            SonglessCommand.Open => "open",
            SonglessCommand.Sleep { Until: SonglessCommand.SleepUntil.Minutes, Minutes: var m } => "sleep " + Plain(m),
            SonglessCommand.Sleep { Until: SonglessCommand.SleepUntil.EndOfSong } => "sleep song",
            SonglessCommand.Sleep { Until: SonglessCommand.SleepUntil.Off } => "sleep off",
            SonglessCommand.Sleep => "sleep last",
            SonglessCommand.Liked l => "liked" + Shuffled(l.Shuffle),
            SonglessCommand.Downloads d => "downloads" + Shuffled(d.Shuffle),
            SonglessCommand.YourMix m => "yourmix" + Shuffled(m.Shuffle),
            SonglessCommand.Continue => "continue",
            SonglessCommand.Radio => "radio",
            SonglessCommand.SetShuffle s => "shuffle " + Low(s.To),
            SonglessCommand.SetRepeat r => "repeat " + Low(r.To),
            SonglessCommand.Flow f => "flow " + Low(f.To),
            SonglessCommand.Private p => "private " + Low(p.To) + (p.Hours is { } hours ? " " + Plain(hours) : ""),
            SonglessCommand.PlayMix m => $"mix '{m.Name}'" + (m.Service is { } service ? " " + service.RawValue() : "") + Shuffled(m.Shuffle),
            SonglessCommand.Search s => $"search '{s.Words}'",
            SonglessCommand.PlaySearch p => $"play '{p.Words}'",
            SonglessCommand.AutoMode => "auto",
            _ => "?",
        };
    }

    [Fact]
    public void LinksParse()
    {
        foreach (var item in Fixture("songless-commands")["commands"]!.AsArray())
        {
            var link = (string)item!["link"]!;
            Assert.Equal($"{link}: {(string?)item["is"]}", $"{link}: {Text(SonglessCommand.Parse(new Uri(link)))}");
        }
    }

    [Fact]
    public void TheHelpPageListsWorkingLinks()
    {
        var expected = Fixture("songless-commands")["help"]!.AsArray().Select(g => g!.AsArray().Select(h => ((string)h![0]!, (string)h[1]!)).ToList()).ToList();
        Assert.Equal(expected.Count, SonglessCommand.Help.Count);
        for (var i = 0; i < expected.Count; i++) Assert.Equal(expected[i], SonglessCommand.Help[i]);
        foreach (var (link, _) in SonglessCommand.Help.SelectMany(g => g).Where(h => !h.Link.EndsWith("url=", StringComparison.Ordinal)))
            Assert.NotNull(SonglessCommand.Parse(new Uri(link)));
    }

    [Fact]
    public void SwitchesLeaveTheWindowWhereItIs()
    {
        foreach (var link in new[] { "sleep?minutes=30", "shuffle?on=1", "repeat", "flow", "private", "liked", "downloads", "yourmix", "continue", "radio", "resume" })
            Assert.True(SonglessCommand.Parse(new Uri("songless://" + link))!.StaysInBackground, link);
        foreach (var link in new[] { "search?q=x", "play?q=x", "mix?name=x" })
            Assert.False(SonglessCommand.Parse(new Uri("songless://" + link))!.StaysInBackground, link);
    }

    [Theory]
    [InlineData("40", 0.4)]
    [InlineData("40%25", 0.4)]
    [InlineData("12.5", 0.125)]
    [InlineData("0", 0.0)]
    [InlineData("250", 1.0)]
    public void VolumeIsAPercentage(string level, double expected)
    {
        var command = SonglessCommand.Parse(new Uri("songless://volume?level=" + level));
        Assert.Equal(expected, Assert.IsType<SonglessCommand.SetVolume>(command).Level, 6);
        Assert.True(command!.StaysInBackground);
    }

    [Theory]
    [InlineData("volume")]
    [InlineData("volume?level=")]
    [InlineData("volume?level=loud")]
    [InlineData("volume?level=%25")]
    public void AVolumeWithoutANumberIsNoCommand(string rest) => Assert.Null(SonglessCommand.Parse(new Uri("songless://" + rest)));

    [Fact]
    public void RequestsAreTakenApart()
    {
        foreach (var item in Fixture("music-requests")["requests"]!.AsArray())
        {
            var text = (string)item!["text"]!;
            var request = MusicRequest.Parse(text, (bool?)item["spoken"] ?? false);
            Assert.Equal((text, (string?)item["kind"], (string?)item["name"], (string?)item["by"]),
                (text, request?.Wanted.ToString().ToLowerInvariant(), request?.Name, request?.By));
        }
    }

    [Fact]
    public void TheBestMatchPlays()
    {
        foreach (var pick in Fixture("music-requests")["picks"]!.AsArray())
        {
            var candidates = pick!["of"]!.AsArray().Select(c => new MusicRequest.Candidate(Enum.Parse<MusicRequest.Kind>((string)c!["kind"]!, ignoreCase: true),
                (string)c["title"]!, (string?)c["artists"] ?? "", (bool?)c["top"] ?? false, (bool?)c["own"] ?? false)).ToList();
            var name = (string)pick["name"]!;
            Assert.Equal((name, (int?)pick["best"] ?? -1), (name, MusicRequest.Parse((string)pick["text"]!)!.Best(candidates)));
        }
    }
}
