namespace OpenMusic.Core;

/// <summary>
/// Many music videos carry black bars inside the picture (a cinema-wide film in a 16:9 frame). The Canvas fills its view
/// by cropping, so such bars would show as black bands; this finds them so the clip can be zoomed until they are gone
/// (iOS <c>CanvasLetterbox</c>). The app samples a few frames, each pixel as its brightest color channel
/// (<see cref="Brightest"/>); the math is here. Only true black counts: a dark colored picture (deep violet, night blue)
/// isn't a bar, and bars count only in pairs of about the same size, above and below or left and right.
/// </summary>
public static class CanvasLetterbox
{
    /// <summary>The picture's lit part in the frame, normalized (0...1).</summary>
    public readonly record struct Box(double Top, double Bottom, double Left, double Right);

    /// <summary>Where the video's picture goes in the view: scaled by <see cref="Scale"/> about the view's center (on top of
    /// filling it), then moved by <see cref="X"/>, <see cref="Y"/> (view pixels).</summary>
    public readonly record struct Placement(double Scale, double X, double Y)
    {
        public static Placement Identity => new(1, 0, 0);
    }

    /// <summary>The brightest of each pixel's three color channels, from 4 bytes a pixel (BGRA or RGBA alike): what
    /// <see cref="Frame"/> reads. A plain gray would make dark violet (20, 10, 40) look black.</summary>
    public static byte[] Brightest(ReadOnlySpan<byte> fourChannel)
    {
        var values = new byte[fourChannel.Length / 4];
        for (var i = 0; i < values.Length; i++)
            values[i] = Math.Max(fourChannel[4 * i], Math.Max(fourChannel[4 * i + 1], fourChannel[4 * i + 2]));
        return values;
    }

    /// <summary>The lit part of one frame (each pixel's brightest channel, <see cref="Brightest"/>, row by row), or null for
    /// a frame that is all dark (a black frame says nothing). A row or column counts as bar when its average is under 22
    /// and no pixel over 70.</summary>
    public static Box? Frame(ReadOnlySpan<byte> gray, int width, int height)
    {
        if (width <= 8 || height <= 8 || gray.Length < width * height) return null;
        var pixels = gray;
        bool Dark(int start, int count, int stride, ReadOnlySpan<byte> px)
        {
            int sum = 0, peak = 0;
            for (var i = 0; i < count; i++)
            {
                int v = px[start + i * stride];
                sum += v;
                if (v > peak) peak = v;
            }
            return count > 0 && sum / count < 22 && peak < 70;
        }
        int top = 0, bottom = height - 1, left = 0, right = width - 1;
        while (top < height / 2 && Dark(top * width, width, 1, pixels)) top++;
        while (bottom > height / 2 && Dark(bottom * width, width, 1, pixels)) bottom--;
        while (left < width / 2 && Dark(left, height, width, pixels)) left++;
        while (right > width / 2 && Dark(right, height, width, pixels)) right--;
        if (top >= height / 2 || left >= width / 2) return null;
        return new Box((double)top / height, (double)(bottom + 1) / height, (double)left / width, (double)(right + 1) / width);
    }

    /// <summary>Bars thinner than this (of the frame) aren't worth a zoom.</summary>
    public const double Thinnest = 0.04;

    /// <summary>Opposite bars may differ by this much (of the frame): a logo in one of them, a soft edge.</summary>
    public const double Uneven = 0.07;

    /// <summary>The frames together: a band counts as bar only where it is dark in all of them (the smallest bars seen).
    /// Bars come in pairs: on each axis both must be at least 4 % and about the same size, else that axis is left as it
    /// is (a dark sky above, a dark floor below, a picture lit off-center); null when neither axis has bars.</summary>
    public static Box? Combine(IEnumerable<Box?> frames)
    {
        Box? result = null;
        foreach (var frame in frames)
        {
            if (frame is not { } box) continue;
            result = result is { } r ? new Box(Math.Min(r.Top, box.Top), Math.Max(r.Bottom, box.Bottom), Math.Min(r.Left, box.Left), Math.Max(r.Right, box.Right)) : box;
        }
        if (result is not { } found) return null;
        var vertical = Paired(found.Top, 1 - found.Bottom);
        var horizontal = Paired(found.Left, 1 - found.Right);
        if (!vertical && !horizontal) return null;
        return new Box(vertical ? found.Top : 0, vertical ? found.Bottom : 1, horizontal ? found.Left : 0, horizontal ? found.Right : 1);

        static bool Paired(double a, double b) => a >= Thinnest && b >= Thinnest && Math.Abs(a - b) <= Uneven;
    }

    /// <summary>The zoom and shift that make the lit part fill the view (aspect fill of a video-sized picture), at most 2.4×.</summary>
    public static Placement Transform(Box box, double videoWidth, double videoHeight, double viewWidth, double viewHeight)
    {
        if (videoWidth <= 0 || videoHeight <= 0 || viewWidth <= 0 || viewHeight <= 0) return Placement.Identity;
        var fill = Math.Max(viewWidth / videoWidth, viewHeight / videoHeight);
        var shownW = videoWidth * fill * (box.Right - box.Left);
        var shownH = videoHeight * fill * (box.Bottom - box.Top);
        var scale = Math.Min(2.4, Math.Max(1, Math.Max(viewWidth / shownW, viewHeight / shownH)));
        if (scale <= 1.001) return Placement.Identity;
        // Move the lit part's center to the view's center, but never so far that the picture's edge comes into view.
        double pictureW = videoWidth * fill * scale, pictureH = videoHeight * fill * scale;
        double roomX = Math.Max(0, (pictureW - viewWidth) / 2), roomY = Math.Max(0, (pictureH - viewHeight) / 2);
        var dx = Math.Min(roomX, Math.Max(-roomX, (0.5 - (box.Left + box.Right) / 2) * pictureW));
        var dy = Math.Min(roomY, Math.Max(-roomY, (0.5 - (box.Top + box.Bottom) / 2) * pictureH));
        return new Placement(scale, dx, dy);
    }

    /// <summary>The Canvas's placement: past the bars (when found) and with a chosen Canvas's slice moved sideways by
    /// <paramref name="pan"/> (−1 left edge … 1 right edge) of the part that doesn't fit, never past the picture's edge
    /// (iOS <c>CanvasPreviewView.layoutSubviews</c>).</summary>
    public static Placement Place(Box? box, double videoWidth, double videoHeight, double viewWidth, double viewHeight, double pan = 0)
    {
        if (videoWidth <= 0 || videoHeight <= 0 || viewWidth <= 0 || viewHeight <= 0) return Placement.Identity;
        var t = box is { } b ? Transform(b, videoWidth, videoHeight, viewWidth, viewHeight) : Placement.Identity;
        var fill = Math.Max(viewWidth / videoWidth, viewHeight / videoHeight);
        var scale = Math.Max(1, t.Scale);
        var shown = videoWidth * fill * scale;
        var reach = Math.Max(0, shown - viewWidth) / 2;
        var dx = -Math.Clamp(pan, -1, 1) * Math.Max(0, videoWidth * fill - viewWidth) / 2 * scale;
        return new Placement(scale, Math.Min(reach, Math.Max(-reach, t.X + dx)), t.Y);
    }
}
