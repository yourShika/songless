using Songless.Hub.Protocol;

namespace Songless.Hub.Tests;

/// <summary>Songless's own file (PROTOCOL.md 7e). SonglessHubKit's SongPackTests reads the same bytes.</summary>
public class SongPackTests
{
    private const string Pack = "U0xQMbIAAAB7ImtleSI6Imx5cmljczp5b3V0dWJlTXVzaWM6YWJjIiwibW9yZSI6MSwiaXRlbXMiOlt7ImtpbmQiOiJseXJpY3MiLCJzaXplIjo1LCJhdCI6MTc2NTM5NjgwMDAwMCwiaW5mbyI6eyJzb3VyY2UiOiJMUkNMSUIifX0seyJraW5kIjoibGF0ZXIiLCJzaXplIjowfSx7ImtpbmQiOiJjYW52YXMiLCJzaXplIjozfV19aGVsbG8AAQI=";

    [Fact]
    public void A_pack_of_another_app_is_read()
    {
        var pack = SongPack.Read(Convert.FromBase64String(Pack))!;
        Assert.Equal("lyrics:youtubeMusic:abc", pack.Key);
        Assert.Equal([("lyrics", 5), ("later", 0), ("canvas", 3)], pack.Items.Select(i => (i.Kind, i.Bytes.Length)));
        Assert.Equal("hello"u8.ToArray(), pack.Item(PackKinds.Lyrics)!.Bytes);
        Assert.Equal((1765396800000, "LRCLIB"), (pack.Items[0].At, pack.Items[0].Info!["source"]));
        Assert.Equal([0, 1, 2], pack.Item(PackKinds.Canvas)!.Bytes);
        Assert.Null(pack.Item(PackKinds.Tracks));
    }

    [Fact]
    public void What_is_written_is_read_and_the_same_every_time()
    {
        var pack = new SongPack("playlist:spotify:ü", [new("playlist", "{}"u8.ToArray(), new Dictionary<string, string> { ["b"] = "2", ["a"] = "ä/" }, 5), new("tracks", [])]);
        var bytes = pack.ToBytes();
        Assert.Equal(bytes, pack.ToBytes());
        var read = SongPack.Read(bytes)!;
        Assert.Equal(pack.Key, read.Key);
        Assert.Equal("ä/", read.Items[0].Info!["a"]);
        Assert.Equal((5L, null), (read.Items[0].At, read.Items[1].At));
        Assert.Equal(bytes, read.ToBytes());
    }

    [Theory]
    [InlineData("")]
    [InlineData("U0xQMhYAAAB7ImtleSI6ImEiLCJpdGVtcyI6W119")]
    [InlineData("U0xQMbIAAAB7ImtleSI6Imx5cmljczp5b3V0dWJlTXVzaWM6YWJjIiwibW9yZSI6MSwiaXRlbXMiOlt7ImtpbmQiOiJseXJpY3MiLCJzaXplIjo1LCJhdCI6MTc2NTM5NjgwMDAwMCwiaW5mbyI6eyJzb3VyY2UiOiJMUkNMSUIifX0seyJraW5kIjoibGF0ZXIiLCJzaXplIjowfSx7ImtpbmQiOiJjYW52YXMiLCJzaXplIjozfV19aGVsbG8AAQ==")]
    [InlineData("U0xQMbIAAAB7ImtleSI6Imx5cmljczp5b3V0dWJlTXVzaWM6YWJjIiwibW9yZSI6MSwiaXRlbXMiOlt7ImtpbmQiOiJseXJpY3MiLCJzaXplIjo1LCJhdCI6MTc2NTM5NjgwMDAwMCwiaW5mbyI6eyJzb3VyY2UiOiJMUkNMSUIifX0seyJraW5kIjoibGF0ZXIiLCJzaXplIjowfSx7ImtpbmQiOiJjYW52YXMiLCJzaXplIjozfV19aGVsbG8AAQJ4")]
    [InlineData("U0xQMRUAAAB7ImtleSI6IiIsIml0ZW1zIjpbXX0=")]
    [InlineData("U0xQMSwAAAB7ImtleSI6ImEiLCJpdGVtcyI6W3sia2luZCI6IngiLCJzaXplIjotMX1dfQ==")]
    [InlineData("U0xQMf////97fQ==")]
    [InlineData("U0xQMQIAAAB7XQ==")]
    public void Anything_else_is_not_a_pack(string base64) => Assert.Null(SongPack.Read(Convert.FromBase64String(base64)));
}
