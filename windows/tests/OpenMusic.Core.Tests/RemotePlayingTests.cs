namespace OpenMusic.Core.Tests;

public class RemotePlayingTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static DateTimeOffset At(double seconds) => Start.AddSeconds(seconds);

    [Fact]
    public void ADeviceThatMovedOnToAnotherSongLoadsIt()
    {
        var remote = new RemotePlaying();
        remote.See("phone", true, "a", At(0));
        Assert.False(remote.Loads("phone", At(0)));
        remote.See("phone", false, "b", At(1));
        Assert.True(remote.Loads("phone", At(2)));
        // Said again while it still loads: no new start.
        remote.See("phone", false, "b", At(10));
        Assert.True(remote.Loads("phone", At(15)));
        Assert.False(remote.Loads("phone", At(16)));
        // Skipped once more while loading.
        remote.See("phone", true, "b", At(20));
        remote.See("phone", false, "c", At(21));
        remote.See("phone", false, "d", At(30));
        Assert.True(remote.Loads("phone", At(44)));
        remote.See("phone", true, "d", At(44));
        Assert.False(remote.Loads("phone", At(44)));
        Assert.False(remote.Loads("tablet", At(44)));
    }

    [Fact]
    public void APausedDeviceDoesNotLoad()
    {
        var remote = new RemotePlaying();
        remote.See("phone", true, "a", At(0));
        remote.See("phone", false, "a", At(1));
        Assert.False(remote.Loads("phone", At(1)));
        // Skipped while paused: it stays paused.
        remote.See("phone", false, "b", At(2));
        Assert.False(remote.Loads("phone", At(2)));
        // Never seen playing.
        remote.See("tablet", false, "a", At(0));
        remote.See("tablet", false, "b", At(1));
        Assert.False(remote.Loads("tablet", At(1)));
        // Told to pause while it loaded, and emptied.
        remote.See("phone", true, "b", At(3));
        remote.See("phone", false, "c", At(4));
        remote.Pause("phone");
        remote.See("phone", false, "c", At(5));
        Assert.False(remote.Loads("phone", At(5)));
        remote.See("phone", true, "c", At(6));
        remote.See("phone", false, null, At(7));
        Assert.False(remote.Loads("phone", At(7)));
    }

    /// <summary>A device that loads its next song still plays: its bar says "Playing on", and Play/Pause pauses it (merge of
    /// the audit 2026-12-20 packages: a PC says it doesn't play while it loads, as the phones do).</summary>
    [Fact]
    public void ADeviceThatLoadsItsNextSongPlays()
    {
        var remote = new RemotePlaying();
        remote.See("pc", true, "a", At(0));
        Assert.True(remote.Plays("pc", true, At(0)));
        remote.See("pc", false, "b", At(1));
        Assert.True(remote.Plays("pc", false, At(2)));
        Assert.Equal(At(1) + RemotePlaying.LongestLoad, remote.NextEnd(At(2)));
        Assert.False(remote.Plays("pc", false, At(17)));
        Assert.Null(remote.NextEnd(At(17)));
        // Told to pause meanwhile: paused, and nothing more to wait for.
        remote.See("pc", true, "b", At(20));
        remote.See("pc", false, "c", At(21));
        remote.Pause("pc");
        Assert.False(remote.Plays("pc", false, At(21)));
        Assert.Null(remote.NextEnd(At(21)));
    }

    [Fact]
    public void TheFirstLoadToEndIsTheNextEnd()
    {
        var remote = new RemotePlaying();
        Assert.Null(remote.NextEnd(At(0)));
        remote.See("phone", true, "a", At(0));
        remote.See("tablet", true, "a", At(0));
        remote.See("tablet", false, "b", At(5));
        remote.See("phone", false, "b", At(3));
        Assert.Equal(At(18), remote.NextEnd(At(6)));
        Assert.Equal(At(20), remote.NextEnd(At(19)));
    }
}
