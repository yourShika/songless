namespace OpenMusic.Core.Support;

/// <summary>A rectangle of the screen in physical pixels, as Windows gives them (right and bottom are outside).</summary>
public readonly record struct ScreenRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public bool IsEmpty => Right <= Left || Bottom <= Top;

    public bool Contains(ScreenRect other) => other.Left >= Left && other.Top >= Top && other.Right <= Right && other.Bottom <= Bottom;

    public ScreenRect Intersect(ScreenRect other) =>
        new(Math.Max(Left, other.Left), Math.Max(Top, other.Top), Math.Min(Right, other.Right), Math.Min(Bottom, other.Bottom));

    /// <summary>Whether <paramref name="above"/> together leave nothing of <paramref name="own"/> to be seen.</summary>
    public static bool IsCovered(ScreenRect own, IEnumerable<ScreenRect> above)
    {
        if (own.IsEmpty) return false;
        var open = new List<ScreenRect> { own };
        foreach (var cover in above)
        {
            if (cover.IsEmpty) continue;
            var rest = new List<ScreenRect>();
            foreach (var part in open) rest.AddRange(part.Without(cover));
            if (rest.Count == 0) return true;
            open = rest;
        }
        return false;
    }

    /// <summary>What is left of this one around <paramref name="hole"/>: up to four rectangles.</summary>
    private IEnumerable<ScreenRect> Without(ScreenRect hole)
    {
        var hit = Intersect(hole);
        if (hit.IsEmpty)
        {
            yield return this;
            yield break;
        }
        if (hit.Top > Top) yield return this with { Bottom = hit.Top };
        if (hit.Bottom < Bottom) yield return this with { Top = hit.Bottom };
        if (hit.Left > Left) yield return new(Left, hit.Top, hit.Left, hit.Bottom);
        if (hit.Right < Right) yield return new(hit.Right, hit.Top, Right, hit.Bottom);
    }
}
