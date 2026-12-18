using Songless.Hub.Engine;
using Songless.Hub.Protocol;
using Songless.Hub.Tests.Support;
using Xunit;

namespace Songless.Hub.Tests;

public class WelcomeTests
{
    private static PlaybackState Long(int songs, int index) => Samples.Playing() with
    {
        Queue = new QueueSnapshot { Tracks = [.. Enumerable.Range(0, songs).Select(i => Samples.Track($"song{i}"))], Index = index },
    };

    [Fact]
    public void Small_states_stay_whole()
    {
        var states = WelcomeStates.Fit([("a", Long(30, 3), true), ("b", Long(30, 3), false)]);
        Assert.All(states, s => Assert.Equal(30, s.State!.Queue!.Tracks.Count));
    }

    [Fact]
    public void Long_queues_are_cut_around_the_song_playing_offline_devices_first()
    {
        var states = WelcomeStates.Fit([("on", Long(500, 200), true), ("off", Long(500, 200), false)], budget: 220_000);
        var offline = states.Single(s => s.DeviceId == "off").State!.Queue!;
        Assert.True(offline.Tracks.Count <= 50);
        Assert.Equal("song200", offline.Tracks[offline.Index].Id);
        Assert.Equal(500, offline.Total);
        Assert.Equal(200 - offline.Index, offline.Start);
        Assert.True(states.Single(s => s.DeviceId == "on").State!.Queue!.Tracks.Count > offline.Tracks.Count);
    }

    [Fact]
    public void Many_devices_with_long_queues_still_fit_one_message()
    {
        var states = WelcomeStates.Fit([.. Enumerable.Range(0, 10).Select(i => ($"d{i}", Long(500, 499), i % 2 == 0))]);
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(states, HubProtocol.Json).Length;
        Assert.True(bytes <= WelcomeStates.Budget, $"{bytes} bytes");
        Assert.All(states, s => Assert.Equal("song499", s.State!.Queue!.Tracks[s.State.Queue.Index].Id));
    }
}
