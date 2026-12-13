namespace Songless.Hub.Protocol;

// Song files from device to device (PROTOCOL.md section 7d): a device asks another one of the same hub for a song that is
// downloaded there, part by part; the hub only passes the parts on.

/// <summary>What the parts of a song file are made of, on every device.</summary>
public static class SongFiles
{
    /// <summary>The word in <see cref="DeviceView.Commands"/> of a device that gives its downloaded songs.</summary>
    public const string Gives = "songFile";
    /// <summary>One part's bytes, so that it fits into a message as base64.</summary>
    public const int PartBytes = 384 * 1024;
    /// <summary>A longer file isn't asked for and isn't given (an hour of music at 256 kbit/s is 115 MB).</summary>
    public const long MaxBytes = 120L * 1024 * 1024;
}

/// <summary>Why a song isn't given (<c>reason</c>). Anything else counts as <see cref="Failed"/>.</summary>
public static class SongFileReasons
{
    /// <summary>The song isn't downloaded there (or its file is damaged).</summary>
    public const string NotThere = "notThere";
    /// <summary>The listener turned it off there, or that device isn't on the local network.</summary>
    public const string Off = "off";
    /// <summary>Its file has a format the asking device doesn't play.</summary>
    public const string Format = "format";
    public const string TooLarge = "tooLarge";
    /// <summary>The file isn't the one the asking device began with: from the start.</summary>
    public const string Changed = "changed";
    /// <summary>Too many parts at once: ask again a moment later.</summary>
    public const string Busy = "busy";
    public const string Failed = "failed";
}

/// <summary><c>song.ask</c>: one part of a song's file.</summary>
public sealed record SongAskData
{
    /// <summary>The device that has it.</summary>
    public string Target { get; init; } = "";
    /// <summary><c>provider:trackId</c>, the song as the listener chose it.</summary>
    public string Song { get; init; } = "";
    /// <summary>File extensions the asking device plays, for example <c>m4a</c>.</summary>
    public List<string> Formats { get; init; } = [];
    /// <summary>The part's first byte.</summary>
    public long Offset { get; init; }
    /// <summary>The file's hash, once known: the part must be from the same file.</summary>
    public string? Hash { get; init; }
}

/// <summary><c>song.asked</c>: the hub passes a <see cref="SongAskData"/> on.</summary>
public sealed record SongAskedData
{
    public string AskId { get; init; } = "";
    public string From { get; init; } = "";
    public string Song { get; init; } = "";
    public List<string> Formats { get; init; } = [];
    public long Offset { get; init; }
    public string? Hash { get; init; }
    /// <summary>Hub time after which nobody waits for the part any more.</summary>
    public long ExpiresAt { get; init; }
}

/// <summary><c>song.part</c>, and the hub's reply to <c>song.ask</c>.</summary>
public sealed record SongPartData
{
    public string AskId { get; init; } = "";
    /// <summary>Set when there is no part (<see cref="SongFileReasons"/>).</summary>
    public string? Reason { get; init; }
    public long Offset { get; init; }
    /// <summary>The whole file's bytes.</summary>
    public long Size { get; init; }
    /// <summary>The whole file's SHA-256, hexadecimal, lower case.</summary>
    public string Hash { get; init; } = "";
    /// <summary>The file's extension.</summary>
    public string Format { get; init; } = "";
    /// <summary>The bytes, base64.</summary>
    public string Data { get; init; } = "";
    /// <summary>With the first part: the song whose audio it is, when that isn't the song asked for (a Spotify song's copy
    /// on YouTube Music).</summary>
    public Track? Source { get; init; }
    public long? DurationMs { get; init; }
    public double? LoudnessDb { get; init; }
}
