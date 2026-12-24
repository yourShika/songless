using System.Text.Json.Serialization;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.LocalApi;

/// <summary>A song as the interface shows it.</summary>
public sealed record LocalTrack
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    /// <summary>"youtubeMusic", "spotify" or "soundcloud"; "local" for a file of the listener's.</summary>
    public string Service { get; init; } = "";
    /// <summary>Seconds; null while unknown.</summary>
    public double? Duration { get; init; }
    /// <summary>The cover on its service's server (the picture itself is at /api/cover).</summary>
    public string? Cover { get; init; }
    /// <summary>The song's page on its service.</summary>
    public string? Url { get; init; }

    public static LocalTrack From(Track track, double? duration = null, Uri? cover = null)
    {
        cover ??= track.Artwork?.WebUrl(640);
        return new LocalTrack
        {
            Id = track.Id,
            Title = track.DisplayTitle,
            Artist = track.ArtistLine,
            Album = track.Album?.Title ?? "",
            Service = track.Provider.RawValue(),
            Duration = duration ?? track.Duration,
            Cover = cover is { IsAbsoluteUri: true, Scheme: "https" or "http" } ? cover.AbsoluteUri : null,
            Url = WebLinks.OfPlaying(track)?.AbsoluteUri,
        };
    }
}

/// <summary>What plays now. The app hands a new one over whenever something changes; the position is counted on from
/// <see cref="At"/>.</summary>
public sealed record LocalStatus
{
    /// <summary>Always "status" (a WebSocket also sends results).</summary>
    public string Type { get; init; } = "status";
    public string App { get; init; } = ProductInfo.Name;
    public string Version { get; init; } = ProductInfo.Version;
    /// <summary>The interface's own version: it rises when something is taken away or changes its meaning.</summary>
    public int Api { get; init; } = 1;

    /// <summary>"playing", "loading", "paused" or "stopped" (nothing loaded).</summary>
    public string State { get; init; } = "stopped";
    public bool Playing => State == "playing";
    /// <summary>A Private Session on this PC (the <c>private</c> command switches it): who may only look gets no song.</summary>
    public bool Private { get; init; }
    /// <summary>A device this PC plays in sync with is in a Private Session: who may only look gets no song either, and sees
    /// <see cref="Private"/>.</summary>
    [JsonIgnore] public bool PrivateElsewhere { get; init; }
    public LocalTrack? Track { get; init; }
    public double Position { get; init; }
    public double? Duration { get; init; }
    /// <summary>Unix milliseconds <see cref="Position"/> is from.</summary>
    public long At { get; init; }
    /// <summary>How fast the position runs: 1 is the song's own tempo.</summary>
    public double Rate { get; init; } = 1;
    /// <summary>0…100.</summary>
    public int Volume { get; init; }
    public bool Muted { get; init; }
    /// <summary>Null: the song's service can't say, or nobody is signed in.</summary>
    public bool? Liked { get; init; }
    /// <summary>"off", "on" or "discover".</summary>
    public string Shuffle { get; init; } = "off";
    /// <summary>"off", "all" or "one".</summary>
    public string Repeat { get; init; } = "off";
    public bool Flow { get; init; }
    public LocalSleep? Sleep { get; init; }
    /// <summary>The cover's main color, "#rrggbb".</summary>
    public string? Color { get; init; }
    /// <summary>The next songs, five at most.</summary>
    public IReadOnlyList<LocalTrack> Next { get; init; } = [];

    /// <summary>Whether someone with <paramref name="access"/> may not see what plays.</summary>
    public bool HidesSongFrom(LocalAccess access) => (Private || PrivateElsewhere) && access != LocalAccess.Control;

    /// <summary>The status at <paramref name="now"/> for someone with <paramref name="access"/>.</summary>
    public LocalStatus For(LocalAccess access, DateTimeOffset now)
    {
        var ms = now.ToUnixTimeMilliseconds();
        if (HidesSongFrom(access))
            return this with { Private = true, State = "stopped", Track = null, Next = [], Position = 0, Duration = null, Liked = null, Color = null, At = ms };
        if (!Playing) return this with { At = ms };
        var position = Position + Math.Max(0, ms - At) / 1000.0 * Rate;
        if (Duration is { } length) position = Math.Min(position, length);
        return this with { Position = Math.Round(position, 2), At = ms };
    }
}

/// <param name="AtEnd">At the end of the song; else <paramref name="Until"/> says when, in Unix milliseconds.</param>
public sealed record LocalSleep(bool AtEnd, long? Until = null);

/// <summary>The answer to a command.</summary>
public sealed record LocalResult(bool Ok, string? Error = null, string? Id = null)
{
    public string Type { get; init; } = "result";
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(LocalStatus))]
[JsonSerializable(typeof(LocalResult))]
internal sealed partial class LocalJson : JsonSerializerContext;
