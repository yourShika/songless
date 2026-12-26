using OpenMusic.Core;

namespace Songless.Mobile.Design;

/// <summary>Downloaded songs keep their covers, also after the cache gave them up.</summary>
public sealed partial class ArtworkLoader
{
    /// <summary>The kept file of a cover's address, if there is one. Any thread.</summary>
    public Func<Uri, string?>? Saved { get; set; }

    /// <summary>The sizes covers are asked for in.</summary>
    internal static IReadOnlyList<int> Sizes { get; } = [.. Buckets.Append(600).Distinct()];

    private byte[]? SavedCover(Uri url)
    {
        try { return Saved?.Invoke(url) is { } path && File.ReadAllBytes(path) is var file && IsPicture(file) ? file : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>A cover's picture as the service has it, to be kept: no other size that merely happens to be on the phone.</summary>
    public Task<byte[]?> FileAsync(Uri url, Artwork? artwork) => Task.Run(() => RightAsync(url, artwork));
}
