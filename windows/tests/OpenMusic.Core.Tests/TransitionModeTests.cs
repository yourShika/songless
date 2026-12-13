namespace OpenMusic.Core.Tests;

/// <summary>Settings › Transitions: one choice over the two saved settings (PlayerControlsTests.swift has the same cases).</summary>
public sealed class TransitionModeTests
{
    [Theory]
    [InlineData(false, 0, TransitionMode.None)]
    [InlineData(false, 0.5, TransitionMode.None)]
    [InlineData(false, 5, TransitionMode.Crossfade)]
    [InlineData(true, 0, TransitionMode.Flow)]
    [InlineData(true, 5, TransitionMode.Flow)]
    public void ReadsWhatIsSaved(bool flow, double seconds, TransitionMode mode) => Assert.Equal(mode, TransitionModes.Of(flow, seconds));

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 5)]
    [InlineData(true, 0)]
    [InlineData(true, 5)]
    public void PickingWhatIsSetChangesNothing(bool flow, double seconds) =>
        Assert.Equal((flow, seconds), TransitionModes.Of(flow, seconds).Settings(seconds, last: 9));

    /// <summary>Flow keeps the crossfade's length for later. Off and on again: the length from before; the first time, the
    /// usual one.</summary>
    [Theory]
    [InlineData(TransitionMode.Flow, 5, 0, true, 5)]
    [InlineData(TransitionMode.Crossfade, 5, 8, false, 5)]
    [InlineData(TransitionMode.None, 5, 0, false, 0)]
    [InlineData(TransitionMode.Crossfade, 0, 8, false, 8)]
    [InlineData(TransitionMode.Crossfade, 0, 0, false, 6)]
    public void TheLengthComesBack(TransitionMode mode, double seconds, double last, bool flow, double after) =>
        Assert.Equal((flow, after), mode.Settings(seconds, last));
}
