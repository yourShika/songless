using OpenMusic.Core.Support;
using Xunit;

namespace OpenMusic.Core.Tests;

public class PaneWidthTests
{
    [Theory]
    [InlineData(null, 360, 900, 360)] // never dragged: as always
    [InlineData(null, 300, 100, 300)] // also where there is little room
    [InlineData(500.0, 360, 900, 500)]
    [InlineData(500.0, 360, 430, 430)] // the page keeps its room
    [InlineData(500.0, 300, 200, 300)] // never less than without a choice
    [InlineData(290.0, 360, 900, 290)] // narrower on purpose
    [InlineData(290.0, 360, 200, 290)]
    [InlineData(9000.0, 360, 5000, 720)]
    [InlineData(1.0, 360, 900, 280)]
    [InlineData(double.NaN, 360, 900, 360)]
    public void Fits(double? chosen, double standard, double room, double width) =>
        Assert.Equal(width, PaneWidth.For(chosen, standard, room));

    [Fact]
    public void RemembersWholePixels() => Assert.Equal(412, PaneWidth.Keep(411.6));
}
