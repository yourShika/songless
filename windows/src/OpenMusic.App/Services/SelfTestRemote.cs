#if DEBUG
using OpenMusic.Core;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Services;

internal static class SelfTestRemote
{
    /// <summary>"remote queue [seconds] [paused|slow]": an iPhone that announces every command and has this PC's queue, at that position; slow: it answers after 2 s.</summary>
    public static (H.DeviceView, H.PlaybackState) Queue(string arg)
    {
        var player = App.Services.Player;
        var words = arg.Split(' ');
        var seconds = words.Length > 1 && int.TryParse(words[1], out var at) ? at : 30;
        // Demo covers are files: the wire shape leaves them out, the test keeps them.
        static H.Track Song(Track track) => HubTracks.ToHub(track) with { ArtworkUrl = track.Artwork?.Url(544)?.ToString() };
        var songs = player.Queue.Select(e => Song(e.Track)).ToList();
        var index = player.CurrentIndex ?? 0;
        player.Pause();
        return (new() { Id = "test-phone", Name = "iPhone", Kind = H.DeviceKinds.IPhone, Online = true, Model = arg.EndsWith(" slow", StringComparison.Ordinal) ? "slow" : null, Commands = [.. H.CommandKinds.Announced] },
            new()
            {
                Track = songs.ElementAtOrDefault(index) ?? new() { Title = "Remote Song", DurationMs = 200000 },
                IsPlaying = !arg.EndsWith(" paused", StringComparison.Ordinal),
                PositionMs = seconds * 1000,
                PositionAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Volume = 0.8,
                Shuffle = false,
                Repeat = "all",
                Liked = true,
                Queue = new() { Tracks = songs, Index = index, Start = 0, Total = songs.Count + 12 },
            });
    }
}
#endif
