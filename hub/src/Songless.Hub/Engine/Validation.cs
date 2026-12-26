using Songless.Hub.Protocol;

namespace Songless.Hub.Engine;

/// <summary>Thrown for input that breaks the protocol's limits; becomes an <c>error</c> with <see cref="Code"/>.</summary>
internal sealed class HubRequestException(string code, string message, string? reason = null) : Exception(message)
{
    public string Code { get; } = code;
    public string? Reason { get; } = reason;
}

/// <summary>Limits and normalisation of everything a device sends (PROTOCOL.md, "Limits").</summary>
internal static class Validation
{
    public const int MaxNameLength = 64;
    public const int MaxIdLength = TrackLimits.MaxIdLength;
    public const int MaxTitleLength = TrackLimits.MaxTitleLength;
    public const int MaxArtists = TrackLimits.MaxArtists;
    public const int MaxUrlLength = TrackLimits.MaxUrlLength;
    public const int MaxExtraEntries = TrackLimits.MaxExtraEntries;
    public const int MaxExtraKeyLength = TrackLimits.MaxExtraKeyLength;
    public const int MaxExtraValueLength = TrackLimits.MaxExtraValueLength;
    public const int MaxQueueTracks = 500;
    public const int MaxShortLength = 64;
    public const int MaxCommands = 64;
    public const int MinInstallIdLength = 16;

    public static HubRequestException Bad(string message) => new(ErrorCodes.BadRequest, message);

    public static string Name(string? name)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length is 0 or > MaxNameLength) throw Bad($"name must be 1–{MaxNameLength} characters");
        if (trimmed.Any(char.IsControl)) throw Bad("name contains control characters");
        return trimmed;
    }

    public static string Kind(string? kind)
    {
        var value = (kind ?? "").Trim();
        if (value.Length == 0) return DeviceKinds.Other;
        if (value.Length > MaxShortLength || !value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw Bad("kind must be a short word such as iphone or pc");
        return value;
    }

    public static string? Optional(string? value, int max, string field)
    {
        if (value is null) return null;
        if (value.Length > max) throw Bad($"{field} is longer than {max} characters");
        return value;
    }

    /// <summary>The commands a device announces: short words, each once. Ones this hub doesn't know are passed on, so a
    /// newer app learns of them (the hub still refuses to carry them).</summary>
    public static List<string>? Commands(List<string>? commands)
    {
        if (commands is null or { Count: 0 }) return null;
        if (commands.Count > MaxCommands) throw Bad($"at most {MaxCommands} commands");
        foreach (var command in commands)
            if (string.IsNullOrEmpty(command) || command.Length > MaxShortLength || !command.All(char.IsAsciiLetterOrDigit))
                throw Bad("commands must be short words");
        return commands.Distinct(StringComparer.Ordinal).ToList();
    }

    public static DeviceInfo Device(DeviceInfo? device)
    {
        if (device is null) throw Bad("device is required");
        return new DeviceInfo
        {
            Name = Name(device.Name),
            Kind = Kind(device.Kind),
            Model = Optional(device.Model, MaxShortLength, "model"),
            AppVersion = Optional(device.AppVersion, MaxShortLength, "appVersion"),
            InstallId = device.InstallId is null || IsInstallId(device.InstallId) ? device.InstallId
                : throw Bad($"installId must be {MinInstallIdLength}–{MaxShortLength} letters, digits or dashes"),
        };
    }

    /// <summary>In hello an id that isn't one is ignored: that is no reason to refuse a device.</summary>
    public static bool IsInstallId(string? id) =>
        id is { Length: >= MinInstallIdLength and <= MaxShortLength } && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    /// <summary>Checks a track, cut to the limits first (<see cref="TrackLimits.Fit"/>): an app from before that sends a song with
    /// 21 artists or a long title still has its state taken, not refused as a whole.</summary>
    public static Track Track(Track? track)
    {
        if (track is null) throw Bad("track is required");
        if (string.IsNullOrEmpty(track.Id) || track.Id.Length > MaxIdLength) throw Bad("track.id must be 1–256 characters");
        if (string.IsNullOrEmpty(track.Provider) || track.Provider.Length > MaxShortLength) throw Bad("track.provider is required");
        track = TrackLimits.Fit(track);
        if (track.Title is null || track.Title.Length > MaxTitleLength) throw Bad("track.title is required (≤ 500 characters)");
        var artists = track.Artists ?? [];
        if (artists.Count > MaxArtists) throw Bad($"at most {MaxArtists} artists");
        foreach (var artist in artists)
        {
            if (artist is null || artist.Name is null || artist.Name.Length > MaxTitleLength) throw Bad("artist name is required (≤ 500 characters)");
            Optional(artist.Id, MaxIdLength, "artist id");
        }
        if (track.Album is { } album)
        {
            if (album.Title is null || album.Title.Length > MaxTitleLength) throw Bad("album.title is required (≤ 500 characters)");
            Optional(album.Id, MaxIdLength, "album id");
        }
        if (track.ArtworkUrl is { } url && (url.Length > MaxUrlLength || !Uri.TryCreate(url, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("https" or "http")))
            throw Bad("artworkUrl must be an absolute http(s) URL");
        if (track.DurationMs is < 0) throw Bad("durationMs must not be negative");
        if (track.Extra is { } extra)
        {
            if (extra.Count > MaxExtraEntries) throw Bad($"at most {MaxExtraEntries} extra entries");
            foreach (var (key, value) in extra)
                if (key.Length is 0 or > MaxExtraKeyLength || value is null || value.Length > MaxExtraValueLength)
                    throw Bad("extra entries must be short strings");
        }
        return track with { Artists = artists };
    }

    public static List<Track> Tracks(List<Track>? tracks)
    {
        if (tracks is null) return [];
        if (tracks.Count > MaxQueueTracks) throw Bad($"at most {MaxQueueTracks} tracks in a queue");
        return tracks.Select(Track).ToList();
    }

    public static double Volume(double volume)
    {
        if (double.IsNaN(volume) || volume < 0 || volume > 1) throw Bad("volume must be between 0 and 1");
        return volume;
    }

    /// <summary>Checks a published state and stamps it with hub time.</summary>
    public static PlaybackState State(PlaybackState? state, long now)
    {
        if (state is null) throw Bad("state is required");
        var track = state.Track is null ? null : Track(state.Track);
        if (state.PositionMs < 0) throw Bad("positionMs must not be negative");
        if (state.Rate is { } rate && !(rate >= 0.25 && rate <= 4)) throw Bad("rate must be between 0.25 and 4");
        if (state.Volume is { } volume) Volume(volume);
        if (state.Repeat is not (null or "off" or "all" or "one")) throw Bad("repeat must be off, all or one");
        QueueSnapshot? queue = null;
        if (state.Queue is { } q)
        {
            var tracks = Tracks(q.Tracks);
            if (q.Index < 0 || (q.Index >= tracks.Count && !(tracks.Count == 0 && q.Index == 0))) throw Bad("queue.index is outside queue.tracks");
            if (q.Total is < 0) throw Bad("queue.total must not be negative");
            if (q.Start is < 0) throw Bad("queue.start must not be negative");
            queue = q with { Tracks = tracks };
        }
        // positionAt is hub time the client may estimate; keep it within the last 10 s, default now (as Convex did).
        var positionAt = state.PositionAt is { } at ? Math.Clamp(at, now - 10_000, now) : now;
        // When it was last used: never in the future, and now while it plays.
        long? playedAt = state.PlayedAt is { } used ? state.IsPlaying ? now : Math.Clamp(used, 0, now) : null;
        return state with { Track = track, Queue = queue, PositionAt = positionAt, PlayedAt = playedAt, UpdatedAt = now };
    }

    public static HubCommand Command(HubCommand? command)
    {
        if (command is null) throw Bad("command is required");
        switch (command.Kind)
        {
            case CommandKinds.Play:
            case CommandKinds.Pause:
            case CommandKinds.Next:
            case CommandKinds.Previous:
                return new HubCommand { Kind = command.Kind };
            case CommandKinds.Seek:
                if (command.PositionMs is not { } position || position < 0) throw Bad("seek needs positionMs ≥ 0");
                return new HubCommand { Kind = command.Kind, PositionMs = position };
            case CommandKinds.SetVolume:
                if (command.Volume is not { } volume) throw Bad("setVolume needs volume");
                return new HubCommand { Kind = command.Kind, Volume = Volume(volume) };
            case CommandKinds.PlayTrack:
                var track = Track(command.Track);
                var queue = command.Queue is null ? null : Tracks(command.Queue);
                if (queue is not null && (command.Index is not { } index || index < 0 || index >= queue.Count))
                    throw Bad("playTrack with a queue needs index inside it");
                if (command.PositionMs is < 0) throw Bad("positionMs must not be negative");
                if (command.Rate is { } rate && !(rate >= 0.25 && rate <= 4)) throw Bad("rate must be between 0.25 and 4");
                if (command.Repeat is not (null or "off" or "all" or "one")) throw Bad("repeat must be off, all or one");
                return new HubCommand
                {
                    Kind = command.Kind,
                    Track = track,
                    Queue = queue,
                    Index = queue is null ? null : command.Index,
                    PositionMs = command.PositionMs,
                    PositionAt = command.PositionAt,
                    Rate = command.Rate,
                    Play = command.Play,
                    Shuffle = command.Shuffle,
                    Repeat = command.Repeat,
                };
            case CommandKinds.SetShuffle:
                if (command.Shuffle is not { } shuffle) throw Bad("setShuffle needs shuffle");
                return new HubCommand { Kind = command.Kind, Shuffle = shuffle };
            case CommandKinds.SetRepeat:
                if (command.Repeat is not ("off" or "all" or "one")) throw Bad("setRepeat needs repeat: off, all or one");
                return new HubCommand { Kind = command.Kind, Repeat = command.Repeat };
            case CommandKinds.Like:
                if (command.Liked is not { } liked) throw Bad("like needs liked");
                return new HubCommand { Kind = command.Kind, Track = Track(command.Track), Liked = liked };
            case CommandKinds.QueueNext:
            case CommandKinds.QueueAdd:
                var songs = Tracks(command.Tracks);
                if (songs.Count == 0) throw Bad($"{command.Kind} needs tracks");
                return new HubCommand { Kind = command.Kind, Tracks = songs };
            case CommandKinds.PlayIndex:
            case CommandKinds.QueueRemove:
                if (command.Index is not { } place || place < 0) throw Bad($"{command.Kind} needs index ≥ 0");
                return new HubCommand { Kind = command.Kind, Index = place, Track = Track(command.Track) };
            case CommandKinds.SyncJoin:
            case CommandKinds.SyncLeave:
                return new HubCommand { Kind = command.Kind };
            default:
                throw Bad($"unknown command kind '{command.Kind}'");
        }
    }

    public static string? ClientId(string? id)
    {
        if (id is null) return null;
        if (id.Length is 0 or > 64) throw Bad("commandId must be 1–64 characters");
        return id;
    }
}
