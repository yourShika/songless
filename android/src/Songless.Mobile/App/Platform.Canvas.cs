using Avalonia;
using OpenMusic.Core;

namespace Songless.Mobile.App;

/// <summary>A muted video that plays behind the app's own picture: it shows only where the app draws nothing
/// (<see cref="PlayerViews.CanvasHole"/>). The phone mixes the two by itself, so a video costs the app no drawing. There is
/// one; who opens it has it until the next one does.</summary>
public interface ICanvasScreen
{
    /// <summary>Loads a video and loops a stretch of it (seconds). What was on screen stays until the new one's first picture.</summary>
    /// <param name="ready">The first picture is on screen.</param>
    /// <param name="failed">It can't be played, or stopped moving for good.</param>
    void Open(Uri video, string? userAgent, double start, double? length, Action ready, Action<string> failed);
    /// <summary>Loops another stretch of the same video. Rough: to the nearest picture that comes quickly, while a finger drags.</summary>
    void Loop(double start, double length, bool rough);
    void Play(bool on);
    /// <summary>Where it fills a part of the window (points), past the video's black bars, its slice moved by <paramref name="pan"/>.</summary>
    void Place(Rect view, CanvasLetterbox.Box? bars, double pan);
    /// <summary>The video's width and height once they are known.</summary>
    Size Picture { get; }
    /// <summary>The decoder is given back.</summary>
    void Close();
}

/// <summary>A picture out of a video, in gray, and each pixel's brightest color channel (what the black bars are found
/// in, <see cref="CanvasLetterbox.Brightest"/>; null: the gray stands in).</summary>
public sealed record VideoFrame(byte[] Gray, int Width, int Height, byte[]? Brightest = null);

public partial class Platform
{
    /// <summary>Null where no video can play behind the app (a PC, for screenshots): then there is no Canvas.</summary>
    public virtual ICanvasScreen? CanvasScreen => null;

    /// <summary>Pictures out of a video file: <paramref name="at"/> says where by its length, <paramref name="size"/> how large
    /// by its own size.</summary>
    public virtual Task<IReadOnlyList<VideoFrame>> FramesAsync(string path, Func<double, IReadOnlyList<double>> at, Func<int, int, (int Width, int Height)> size, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<VideoFrame>>([]);
}
