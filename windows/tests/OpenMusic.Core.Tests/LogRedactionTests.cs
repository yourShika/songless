using System.Text.Json;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

/// <summary>What reaches the log, from the list Swift's LogRedactionTests read too (Fixtures/swift/log-redaction.json;
/// audit 2026-12-20, TECH-01).</summary>
public class LogRedactionTests
{
    private static JsonElement List => JsonDocument.Parse(T.Fixture("swift/log-redaction")).RootElement;

    [Fact]
    public void EverySecretOnTheListIsBlanked()
    {
        foreach (var item in List.GetProperty("secrets").EnumerateArray())
            Assert.Equal(item.GetProperty("logged").GetString(), LogRedaction.Redact(item.GetProperty("line").GetString()!));
    }

    [Fact]
    public void OrdinaryLinesStayAsTheyAre()
    {
        foreach (var line in List.GetProperty("ordinary").EnumerateArray().Select(e => e.GetString()!))
            Assert.Equal(line, LogRedaction.Redact(line));
    }
}
