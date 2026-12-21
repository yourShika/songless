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

    /// <summary>A device of today says whether it loads (<c>loading</c>): one that stands paused at the next song (the sleep
    /// timer's "after this song") doesn't, though it moved on from a song it played. Taken for a load, its bar said
    /// "Playing on" and Play/Pause sent Pause (merge of the audit 2026-12-20 packages).</summary>
    [Fact]
    public void ADeviceThatSaysItDoesNotLoadStandsPaused()
    {
        var remote = new RemotePlaying();
        remote.See("pc", true, "a", At(0), loading: false);
        remote.See("pc", false, "b", At(1), loading: false);
        Assert.False(remote.Plays("pc", false, At(2)));
        Assert.Null(remote.NextEnd(At(2)));
        // From an older app (or through an older hub) it is still guessed.
        remote.See("old", true, "a", At(0));
        remote.See("old", false, "b", At(1));
        Assert.True(remote.Plays("old", false, At(2)));
    }

    [Fact]
    public void ADeviceThatSaysItLoadsPlays()
    {
        var remote = new RemotePlaying();
        remote.See("pc", false, "a", At(0), loading: false);
        // Play pressed there on a paused song that loads first: the song stays the same.
        remote.See("pc", false, "a", At(1), loading: true);
        Assert.True(remote.Plays("pc", false, At(2)));
        // Said again: no new start; at most as long as a load may take.
        remote.See("pc", false, "a", At(10), loading: true);
        Assert.Equal(At(16), remote.NextEnd(At(10)));
        Assert.False(remote.Plays("pc", false, At(16)));
        remote.See("pc", true, "a", At(17), loading: false);
        remote.See("pc", false, "b", At(20), loading: true);
        Assert.True(remote.Loads("pc", At(21)));
        // Told to pause: what it said before it heard that (seen again) is no load, until it says something else.
        remote.Pause("pc");
        remote.See("pc", false, "b", At(22), loading: true);
        Assert.False(remote.Plays("pc", false, At(22)));
        Assert.Null(remote.NextEnd(At(22)));
        remote.See("pc", false, "b", At(23), loading: false);
        remote.See("pc", false, "b", At(24), loading: true);
        Assert.True(remote.Plays("pc", false, At(25)));
        // Moved on to another song to play it after the pause: that one loads.
        remote.Pause("pc");
        remote.See("pc", false, "c", At(26), loading: true);
        Assert.True(remote.Loads("pc", At(26)));
    }
}
