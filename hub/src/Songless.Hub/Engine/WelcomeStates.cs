using System.Text.Json;
using Songless.Hub.Protocol;

namespace Songless.Hub.Engine;

/// <summary>
/// The welcome carries every device's playback, and one message may be <see cref="HubProtocol.MaxMessageBytes"/> at most
/// (clients drop a longer one and connect again, over and over). When the states together are more than
/// <see cref="Budget"/>, their queues are cut to a window around the song playing: the offline devices' first, then the
/// others', smaller each round. A cut queue says so (<see cref="QueueSnapshot.Total"/>, <see cref="QueueSnapshot.Start"/>),
/// as the devices' own cut windows do.
/// </summary>
public static class WelcomeStates
{
    /// <summary>Half a message: the rest of the welcome (devices, the hub's addresses) has room.</summary>
    public const int Budget = HubProtocol.MaxMessageBytes / 2;

    private static readonly (bool OnlineToo, int Window)[] Steps = [(false, 50), (false, 10), (true, 100), (true, 25), (false, 1), (true, 1)];

    public static List<DeviceStateEntry> Fit(IReadOnlyList<(string DeviceId, PlaybackState State, bool Online)> states, int budget = Budget)
    {
        var entries = states.Select(s => new DeviceStateEntry { DeviceId = s.DeviceId, State = s.State }).ToList();
        var sizes = entries.Select(e => Size(e.State)).ToList();
        foreach (var (onlineToo, window) in Steps)
        {
            if (sizes.Sum() <= budget) break;
            for (var i = 0; i < entries.Count; i++)
            {
                if ((states[i].Online && !onlineToo) || entries[i].State is not { Queue: { } queue } state || queue.Tracks.Count <= window) continue;
                entries[i] = entries[i] with { State = state with { Queue = Cut(queue, window) } };
                sizes[i] = Size(entries[i].State);
            }
        }
        return entries;
    }

    /// <summary>At most <paramref name="window"/> songs: a few before the one playing, the rest after it.</summary>
    public static QueueSnapshot Cut(QueueSnapshot queue, int window)
    {
        var count = queue.Tracks.Count;
        var index = Math.Clamp(queue.Index, 0, Math.Max(0, count - 1));
        var from = Math.Clamp(index - window / 5, 0, Math.Max(0, count - window));
        var take = Math.Min(window, count - from);
        return queue with
        {
            Tracks = queue.Tracks.GetRange(from, take),
            Index = index - from,
            Total = queue.Total ?? count,
            Start = (queue.Start ?? 0) + from,
        };
    }

    private static int Size(PlaybackState? state) => state is null ? 0 : JsonSerializer.SerializeToUtf8Bytes(state, HubProtocol.Json).Length;
}
