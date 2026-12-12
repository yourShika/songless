namespace OpenMusic.Core.Support;

/// <summary>
/// Tells a video whose picture moves from a single still picture with the song under it (a cover image, often with a
/// spectrum jumping to the bass), which would make a dull Canvas, and from a black one (Swift: <c>CanvasStill</c>, same
/// numbers, measured on real uploads). The app hands in small gray pictures; the math is here.
/// </summary>
public static class CanvasStill
{
    /// <summary>The size the clip's frames are compared in.</summary>
    public const int FrameWidth = 64, FrameHeight = 36;

    private const double StillClip = 7, Black = 15, StillStoryboard = 10, VisualizerSameness = 0.85, VisualizerDifference = 12, SamePicture = 0.9;

    /// <summary>Why a clip's frames (gray, <see cref="FrameWidth"/>×<see cref="FrameHeight"/>, a few seconds apart) make no
    /// Canvas, or null.</summary>
    public static string? Clip(IReadOnlyList<byte[]> frames)
    {
        if (frames.Count < 3) return null;
        var difference = frames.Zip(frames.Skip(1), Difference).Average();
        var brightness = frames.Average(f => f.Average(v => (double)v));
        var numbers = FormattableString.Invariant($"frames differ {difference:F1}, brightness {brightness:F0}");
        return brightness < Black ? $"is black ({numbers})" : difference < StillClip ? $"is a still picture ({numbers})" : null;
    }

    /// <summary>Why a video makes no Canvas by a sheet of its scrub thumbnails (gray, <paramref name="columns"/>×<paramref name="rows"/>
    /// cells of <paramref name="width"/>×<paramref name="height"/>), or null.</summary>
    public static string? Storyboard(ReadOnlySpan<byte> sheet, int sheetWidth, int sheetHeight, int width, int height, int columns, int rows, int count)
    {
        var tiles = new List<byte[]>();
        for (var i = 0; i < Math.Min(count, columns * rows); i++)
        {
            int x0 = i % columns * width, y0 = i / columns * height;
            if (x0 + width > sheetWidth || y0 + height > sheetHeight) continue;
            var tile = new byte[width * height];
            for (var y = 0; y < height; y++) sheet.Slice((y0 + y) * sheetWidth + x0, width).CopyTo(tile.AsSpan(y * width));
            // Empty cells past the video's end are flat.
            if (Spread(tile) > 1) tiles.Add(tile);
        }
        if (tiles.Count < 3) return null;
        var difference = Median(tiles.Zip(tiles.Skip(1), Difference));
        var sameness = Sameness(tiles, width, height);
        var numbers = FormattableString.Invariant($"storyboard differs {difference:F1}, {sameness * 100:F0} % one picture");
        if (difference < StillStoryboard) return $"is a still picture ({numbers})";
        return sameness >= VisualizerSameness && difference < VisualizerDifference ? $"is one picture with a visualizer ({numbers})" : null;
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        return sorted[sorted.Count / 2];
    }

    private static double Difference(byte[] a, byte[] b)
    {
        if (a.Length != b.Length || a.Length == 0) return 0;
        long sum = 0;
        for (var i = 0; i < a.Length; i++) sum += Math.Abs(a[i] - b[i]);
        return (double)sum / a.Length;
    }

    private static double Spread(byte[] pixels)
    {
        var mean = pixels.Average(v => (double)v);
        return Math.Sqrt(pixels.Average(v => (v - mean) * (v - mean)));
    }

    /// <summary>How many thumbnails show the same picture as the usual one (the per-pixel median), compared as 16×9 outlines
    /// with brightness and contrast taken out: flashes to the beat don't change them, a cut does.</summary>
    private static double Sameness(List<byte[]> tiles, int width, int height)
    {
        if (tiles.Count < 8) return 0;
        const int cw = 16, ch = 9;
        var coarse = tiles.Select(tile =>
        {
            var cells = new double[cw * ch];
            for (var cy = 0; cy < ch; cy++)
                for (var cx = 0; cx < cw; cx++)
                {
                    int x0 = cx * width / cw, x1 = Math.Max(x0 + 1, (cx + 1) * width / cw), y0 = cy * height / ch, y1 = Math.Max(y0 + 1, (cy + 1) * height / ch);
                    var sum = 0;
                    for (var y = y0; y < y1; y++)
                        for (var x = x0; x < x1; x++) sum += tile[y * width + x];
                    cells[cy * cw + cx] = (double)sum / ((x1 - x0) * (y1 - y0));
                }
            return Normalized(cells, 2);
        }).ToList();
        var usual = Normalized([.. Enumerable.Range(0, cw * ch).Select(i => Median(coarse.Select(c => c[i])))], 1e-9);
        return (double)coarse.Count(c => c.Zip(usual, (x, y) => x * y).Sum() / usual.Length >= SamePicture) / coarse.Count;
    }

    private static double[] Normalized(double[] values, double floor)
    {
        var mean = values.Average();
        var deviation = Math.Sqrt(values.Average(v => (v - mean) * (v - mean)));
        // A flat picture (black between scenes) is like nothing else.
        return deviation > floor ? [.. values.Select(v => (v - mean) / deviation)] : new double[values.Length];
    }
}
