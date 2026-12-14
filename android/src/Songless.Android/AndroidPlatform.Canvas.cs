using Songless.Droid.Playback;
using Songless.Mobile.App;

namespace Songless.Droid;

public sealed partial class AndroidPlatform
{
    private CanvasScreen? _canvasScreen;

    public override ICanvasScreen? CanvasScreen => _canvasScreen ??= new CanvasScreen(_context);

    public override Task<IReadOnlyList<VideoFrame>> FramesAsync(string path, Func<double, IReadOnlyList<double>> at, Func<int, int, (int Width, int Height)> size, CancellationToken ct) =>
        Playback.CanvasScreen.FramesAsync(path, at, size, ct);
}
