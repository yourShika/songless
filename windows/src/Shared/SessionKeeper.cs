using System.Globalization;
using OpenMusic.Core;
using H = Songless.Hub.Protocol;

namespace Songless.Devices;

/// <summary>
/// The listening session goes with the listener (hub/PROTOCOL.md 9a; HubSession+Follow.swift on the iPhone): knows when this
/// device was last used for playback, and takes over, paused, what was heard last on another one. The rules are
/// <see cref="H.SessionFollow"/>'s. Part of the Windows and the Android app; UI thread.
/// </summary>
/// <param name="file">Where the time is kept between two runs.</param>
/// <param name="toHub">A song as the other devices know it.</param>
/// <param name="toPlay">A song of another device, or null when it can't play here.</param>
internal sealed class SessionKeeper(PlayerController player, string file, Func<Track, string> toHub, Func<H.Track, Track?> toPlay)
{
    private H.SessionClock? _clock;

    private H.SessionClock Clock => _clock ??= new H.SessionClock(Read());

    /// <summary>Hub time; null: not known, or nothing of it may be taken over (a Private Session).</summary>
    public long? PlayedAt => player.IsQueuePrivate ? null : Clock.PlayedAt;

    /// <summary>Something about the player changed: notes whether the listener did it. <paramref name="now"/> is hub time.</summary>
    public void Seen(long now)
    {
        if (player.Current is not { } current)
        {
            if (Clock.Cleared(now)) Write();
            return;
        }
        var before = Clock.PlayedAt;
        if (Clock.Seen(toHub(current), OwnSongs(), PositionMs, player.IsPlaying, now)
            && (!player.IsPlaying || before is null || now - before > 15_000)) Write();
    }

    /// <summary>Takes over what was heard last on another device, when that was later than here. Returns that device.</summary>
    public string? Follow(IEnumerable<KeyValuePair<string, H.PlaybackState>> others, long now)
    {
        // A pause a moment ago counts first.
        Seen(now);
        if (player.IsPlaying || player.IsPrivate || player.IsInSync) return null;
        var states = others as IReadOnlyCollection<KeyValuePair<string, H.PlaybackState>> ?? [.. others];
        if (H.SessionFollow.Source(null, Clock.PlayedAt, states) is not { } source) return null;
        var state = states.First(s => s.Key == source).Value;
        var (wanted, at) = (state.Track!, state.PlayedAt!.Value);
        if (toPlay(wanted) is not { } track) return null;

        var window = state.Queue is { } told && told.Index < told.Tracks.Count && Key(told.Tracks[told.Index]) == Key(wanted) ? told : null;
        var songs = window?.Tracks ?? [wanted];
        var index = window?.Index ?? 0;
        var place = player.Current is null ? null : H.SessionFollow.Place([.. player.Queue.Select(e => toHub(e.Track))], [.. songs.Select(Key)], index);
        var position = state.PositionMs / 1000.0;
        var repeat = state.Repeat switch { "all" => RepeatMode.All, "one" => RepeatMode.One, "off" => RepeatMode.Off, _ => player.RepeatMode };
        if (place is { } here)
        {
            if (here != player.CurrentIndex || Math.Abs(player.CurrentTime - position) > 1.5)
            {
                if (!player.Cue(null, here, position, repeat)) return null;
            }
        }
        else
        {
            // The songs this device can play, around the one that was playing.
            var entries = new List<QueueEntry>();
            var start = 0;
            for (var i = 0; i < songs.Count; i++)
            {
                var song = i == index ? track : toPlay(songs[i]);
                if (song is null) continue;
                if (i == index) start = entries.Count;
                entries.Add(new QueueEntry(song) { Origin = songs[i].Origin });
            }
            if (!player.Cue(entries, start, position, repeat)) return null;
        }
        if (player.Current is { } current)
        {
            Clock.Took(toHub(current), OwnSongs(), PositionMs, at);
            Write();
        }
        return source;
    }

    /// <summary>Whether this is what is loaded here, where it stopped.</summary>
    public bool Has(H.PlaybackState state) =>
        state.Track is { } track && player.Current is { } current && toHub(current) == Key(track) && Math.Abs(state.PositionMs - PositionMs) < 2000;

    private long PositionMs => (long)(player.CurrentTime * 1000);

    private static string Key(H.Track track) => $"{track.Provider}:{track.Id}";

    /// <summary>The listener's own songs of the queue; what the radio adds isn't something they did.</summary>
    private string OwnSongs()
    {
        var hash = new HashCode();
        foreach (var entry in player.Queue)
            if (!entry.IsAutoplay) hash.Add(toHub(entry.Track));
        return hash.ToHashCode().ToString(CultureInfo.InvariantCulture);
    }

    private long? Read()
    {
        try { return File.Exists(file) && long.TryParse(File.ReadAllText(file), NumberStyles.None, CultureInfo.InvariantCulture, out var at) ? at : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private void Write()
    {
        try { File.WriteAllText(file, (Clock.PlayedAt ?? 0).ToString(CultureInfo.InvariantCulture)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
