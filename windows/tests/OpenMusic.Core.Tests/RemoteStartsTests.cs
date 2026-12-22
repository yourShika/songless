using Songless.Mobile.Devices;
using H = Songless.Hub.Protocol;

namespace OpenMusic.Core.Tests;

/// <summary>Songs picked on an Android phone that start on the device that plays (HubStartsTests.swift has the same steps).</summary>
public class RemoteStartsTests
{
    /// <summary>Another device: runs what it is sent, unless told to refuse it.</summary>
    private sealed class Device : IRemoteStartsLink
    {
        public H.PlaybackState? State { get; set; }
        public List<H.HubCommand> Sent { get; } = [];
        public List<string?> Told { get; } = [];
        /// <summary>The reason to answer with instead of running it.</summary>
        public Func<H.HubCommand, string?> Refuse { get; set; } = _ => null;
        /// <summary>Runs before a command is answered.</summary>
        public Func<H.HubCommand, Task> Meanwhile { get; set; } = _ => Task.CompletedTask;

        public IEnumerable<string> Kinds => Sent.Select(c => c.Kind);

        public H.PlaybackState? StateOf(string device) => State;

        public async Task<RemoteFailure?> RunAsync(string device, H.HubCommand command)
        {
            Sent.Add(command);
            await Meanwhile(command);
            await Task.Yield();
            if (Refuse(command) is { } reason) return new RemoteFailure(reason, new InvalidOperationException(reason));
            if (command.Kind == H.CommandKinds.PlayTrack) State = Playing(command.Track!) with { Repeat = State?.Repeat };
            return null;
        }

        public void StartFailed(string device, RemoteFailure failure) => Told.Add(failure.Reason);
    }

    private static List<H.Track> Songs(int count, string name = "s") =>
        [.. Enumerable.Range(0, count).Select(i => new H.Track { Id = $"{name}{i}", Provider = "spotify", Title = $"{name} {i}" })];

    private static H.PlaybackState Playing(H.Track song) => new() { Track = song, IsPlaying = true };

    private static H.DeviceView Pc(params string[] commands) => new() { Id = "pc", Name = "PC", Kind = H.DeviceKinds.Pc, Online = true, Commands = [.. commands] };
    private static readonly string[] All = [.. H.CommandKinds.Announced];

    private static (RemoteStarts, Device) Make()
    {
        var device = new Device();
        return (new RemoteStarts(device, TimeSpan.FromMilliseconds(1)), device);
    }

    /// <summary>Waits for it, and then for anything that would still come.</summary>
    private static async Task Settle(Func<bool> condition)
    {
        Assert.True(await T.WaitUntil(condition));
        await Task.Delay(40);
    }

    [Fact]
    public void AListGoesWithItsSongAndTheRestFollows() => T.OnMain(async () =>
    {
        var (starts, device) = Make();
        starts.Play(Songs(1000), 60, 5000, false, Pc(All));
        Assert.Equal("pc", starts.StartingOn);
        await Settle(() => device.Sent.Count == 3);
        Assert.Equal([H.CommandKinds.PlayTrack, H.CommandKinds.QueueAdd, H.CommandKinds.QueueAdd], device.Kinds);
        var first = device.Sent[0];
        Assert.Equal(("s60", 50, 5000L), (first.Track!.Id, first.Index, first.PositionMs));
        // A PC would keep its shuffle.
        Assert.False(first.Shuffle);
        Assert.Equal(Enumerable.Range(10, 451).Select(i => $"s{i}"), first.Queue!.Select(t => t.Id));
        Assert.Equal(Enumerable.Range(461, 539).Select(i => $"s{i}"), device.Sent.Skip(1).SelectMany(c => c.Tracks!).Select(t => t.Id));
        Assert.Null(starts.StartingOn);
        Assert.Empty(device.Told);
    });

    [Fact]
    public void ShuffleAndRepeatOneAreSetOnceItPlays() => T.OnMain(async () =>
    {
        var (starts, device) = Make();
        device.State = Playing(Songs(1, "old")[0]) with { Repeat = "one" };
        starts.Play(Songs(3), 0, 0, true, Pc(All));
        Assert.True(starts.Shuffles);
        await Settle(() => device.Sent.Count == 3);
        Assert.Equal([H.CommandKinds.PlayTrack, H.CommandKinds.SetShuffle, H.CommandKinds.SetRepeat], device.Kinds);
        Assert.Null(starts.Shuffles);
        // Not to a device that can't.
        var (plain, old) = Make();
        old.State = Playing(Songs(1, "old")[0]) with { Repeat = "one" };
        plain.Play(Songs(600), 0, 0, true, Pc());
        await Settle(() => old.Sent.Count > 0);
        Assert.Equal([H.CommandKinds.PlayTrack], old.Kinds);
    });

    [Fact]
    public void AStartThatFailsIsToldAndNothingFollows() => T.OnMain(async () =>
    {
        var (starts, device) = Make();
        device.State = Playing(Songs(1, "old")[0]);
        device.Refuse = _ => H.CommandFailureReasons.ProviderUnavailable;
        starts.Play(Songs(600), 0, 0, false, Pc(All));
        await Settle(() => device.Told.Count > 0);
        starts.More(Songs(2, "late"));
        await Settle(() => true);
        Assert.Equal([H.CommandFailureReasons.ProviderUnavailable], device.Told);
        Assert.Equal([H.CommandKinds.PlayTrack], device.Kinds);
    });

    [Fact]
    public void ADeviceThatStopsAtTheNextSongGoesOn() => T.OnMain(async () =>
    {
        var (starts, device) = Make();
        var list = Songs(3);
        device.Refuse = command =>
        {
            if (command.Kind != H.CommandKinds.PlayTrack) return null;
            device.State = Playing(list[1]) with { IsPlaying = false };
            return H.CommandFailureReasons.PlaybackFailed;
        };
        starts.Play(list, 0, 0, false, Pc(All));
        await Settle(() => device.Sent.Count == 2);
        Assert.Equal([H.CommandKinds.PlayTrack, H.CommandKinds.Play], device.Kinds);
        Assert.Empty(device.Told);
    });

    [Fact]
    public void TheSongPickedLastCounts() => T.OnMain(async () =>
    {
        var (starts, device) = Make();
        device.Meanwhile = command => command.Track?.Id == "a0" ? Task.Delay(60) : Task.CompletedTask;
        device.Refuse = command => command.Track?.Id == "a0" ? H.CommandFailureReasons.Failed : null;
        starts.Play(Songs(600, "a"), 0, 0, false, Pc(All));
        starts.Play(Songs(2, "b"), 0, 0, false, Pc(All));
        await Settle(() => starts.StartingOn is null);
        await Task.Delay(100);
        // The first one's failure is no news, and its later songs stay away.
        Assert.Equal([H.CommandKinds.PlayTrack, H.CommandKinds.PlayTrack], device.Kinds);
        Assert.Empty(device.Told);
        // Paused before the song had started: no news either, and its list is still set and followed.
        var list = Songs(600, "c");
        device.Refuse = command =>
        {
            if (command.Kind != H.CommandKinds.PlayTrack) return null;
            device.State = Playing(list[0]) with { IsPlaying = false };
            return H.CommandFailureReasons.PlaybackFailed;
        };
        device.Sent.Clear();
        starts.Play(list, 0, 0, true, Pc(All));
        starts.Moved();
        await Settle(() => device.Sent.Count == 3);
        Assert.Empty(device.Told);
        Assert.Equal([H.CommandKinds.PlayTrack, H.CommandKinds.SetShuffle, H.CommandKinds.QueueAdd], device.Kinds);
    });

    [Fact]
    public void SomethingPickedThereGetsNoneOfTheseSongs() => T.OnMain(async () =>
    {
        var (starts, device) = Make();
        starts.Play(Songs(2), 0, 0, false, Pc(All));
        await Settle(() => starts.StartingOn is null);
        device.State = Playing(Songs(1, "there")[0]);
        starts.More(Songs(2, "late"));
        // It looks ten times whether the songs sent play after all.
        await Task.Delay(600);
        Assert.Equal([H.CommandKinds.PlayTrack], device.Kinds);
        // A copy that plays for the song is the song.
        device.State = Playing(new H.Track { Id = "copy", Provider = "youtubeMusic", Title = "s 1", Extra = new() { ["substituteFor"] = "spotify:s1" } });
        starts.More(Songs(2, "late"));
        await Settle(() => device.Sent.Count == 2);
        Assert.Equal([H.CommandKinds.PlayTrack, H.CommandKinds.QueueAdd], device.Kinds);
        // The hub gone: nothing more is sent.
        starts.Forget();
        starts.More(Songs(2, "later"));
        await Settle(() => true);
        Assert.Equal(2, device.Sent.Count);
    });
}
