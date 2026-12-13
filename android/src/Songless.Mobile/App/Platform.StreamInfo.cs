using OpenMusic.Core;

namespace Songless.Mobile.App;

/// <summary>What the player knows about the sound it plays. No address or account is among it.</summary>
/// <param name="Bitrate">Bits per second, if the service or the file says so.</param>
public sealed record StreamFacts(bool IsFile, string? MimeType, string? Codec, int? Bitrate, long? Bytes, int? SampleRate, int? Channels, double? LoudnessDb);

public partial class Platform
{
    /// <summary>How <paramref name="track"/> plays right now; null when it isn't the one playing here.</summary>
    public virtual StreamFacts? StreamFacts(Track track) => null;
    /// <summary>The speakers or headphones in use, by the name Android shows.</summary>
    public virtual string? OutputName => null;
}
