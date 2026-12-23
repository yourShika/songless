namespace OpenMusic.Core.Tests;

/// <summary>A song at its end that can't have played there.</summary>
public sealed class EndJumpTests
{
    [Theory]
    [InlineData(0, 164.6, 0)]
    [InlineData(0, 263.5, 0.1)]
    [InlineData(60, 291.4, 2)]
    public void ASongAtItsEndTooSoonJumped(double from, double to, double seconds) =>
        Assert.True(EndJump.Jumped(from, to, seconds));

    [Theory]
    [InlineData(100, 164.6, 64.6)]
    // At twice its tempo, and one that was paused in between.
    [InlineData(0, 164.6, 82.3)]
    [InlineData(100, 164.6, 900)]
    // A start or a seek right before the end, and a song of a few seconds.
    [InlineData(163, 164.6, 0.1)]
    [InlineData(0, 3, 2.7)]
    // Silent ahead of a Flow transition for longer than it lasts.
    [InlineData(0, 2, 2.6)]
    public void ASongThatPlayedToItsEndDidNot(double from, double to, double seconds) =>
        Assert.False(EndJump.Jumped(from, to, seconds));
}
