namespace OpenMusic.Core.Library;

/// <summary>
/// A year's Recap is a little different each time it opens (Swift <c>RecapMix</c>): its middle pages in another order,
/// other words and moves on each page, the colors in another order, and other songs playing behind it. The same seed
/// always gives the same mix.
/// </summary>
public sealed class RecapMix
{
    /// <summary>Songs played this often on one day are on repeat.</summary>
    public const int RepeatPlays = 3;

    /// <summary>Intro and minutes first, the summary last, the rest shuffled; with the year's first song and the song on
    /// repeat when there are such.</summary>
    public IReadOnlyList<RecapPage> Pages { get; }
    /// <summary>For each page, the song whose snippet plays behind it (the same as the page before: it plays on); null
    /// for none.</summary>
    public IReadOnlyList<Track?> Songs { get; }
    /// <summary>For each page, which of its wordings and moves (an app takes it modulo the ones it has).</summary>
    public IReadOnlyList<int> Variants { get; }
    /// <summary>The order of the apps' palettes, a permutation of 0 .. paletteCount - 1.</summary>
    public IReadOnlyList<int> Palettes { get; }

    /// <param name="playable">Songs a snippet can play from (not an import's bare name).</param>
    public RecapMix(RecapNumbers numbers, ulong seed, int paletteCount = 6, Func<Track, bool>? playable = null)
    {
        playable ??= _ => true;
        var random = new SplitMix(seed);
        var basePages = numbers.Pages;
        var middle = basePages.Where(p => p is not (RecapPage.Intro or RecapPage.Minutes or RecapPage.Summary)).ToList();
        var blocks = new List<RecapPage[]>();
        for (var i = 0; i < middle.Count;)
        {
            // A top page and its list stay together, the list first now and then (a countdown to the top one).
            var page = middle[i];
            RecapPage? pair = page switch { RecapPage.TopArtist => RecapPage.Artists, RecapPage.TopSong => RecapPage.Songs, _ => null };
            if (pair is { } p && i + 1 < middle.Count && middle[i + 1] == p)
            {
                blocks.Add(random.Next(3) == 0 ? [p, page] : [page, p]);
                i += 2;
            }
            else
            {
                blocks.Add([page]);
                i++;
            }
        }
        if (numbers.FirstSong is not null) blocks.Add([RecapPage.FirstSong]);
        if (numbers.OnRepeat is not null) blocks.Add([RecapPage.OnRepeat]);
        random.Shuffle(blocks);
        List<RecapPage> pages = [.. basePages.Where(p => p is RecapPage.Intro or RecapPage.Minutes), .. blocks.SelectMany(b => b)];
        if (basePages.Contains(RecapPage.Summary)) pages.Add(RecapPage.Summary);
        Pages = pages;
        Variants = [.. pages.Select(_ => random.Next(1 << 16))];
        var order = Enumerable.Range(0, Math.Max(1, paletteCount)).ToList();
        random.Shuffle(order);
        Palettes = order;

        var top = numbers.Stats.TopSongs.Select(s => s.Track).Where(playable).ToList();
        var artist = numbers.Stats.TopArtists.FirstOrDefault()?.Name;
        var artistSong = artist is null ? null : top.FirstOrDefault(t => t.Artists.Any(a => string.Equals(a.Name, artist, StringComparison.OrdinalIgnoreCase)));
        var unused = top.Take(15).ToList();
        Track? Fresh()
        {
            if (unused.Count == 0) return top.FirstOrDefault();
            var at = random.Next(unused.Count);
            var track = unused[at];
            unused.RemoveAt(at);
            return track;
        }
        Track? Take(Track? track)
        {
            if (track is not null) unused.RemoveAll(t => t.Id == track.Id);
            return track;
        }
        var songs = new List<Track?>();
        var heldFor = 0;
        foreach (var page in pages)
        {
            var own = page switch
            {
                RecapPage.TopSong => Take(top.FirstOrDefault()),
                RecapPage.Songs => Take(top.Count > 1 ? top[1 + random.Next(Math.Min(4, top.Count - 1))] : top.FirstOrDefault()),
                RecapPage.TopArtist or RecapPage.Artists => Take(artistSong ?? top.FirstOrDefault()),
                RecapPage.FirstSong => numbers.FirstSong is { } first && playable(first) ? Take(first) : null,
                RecapPage.OnRepeat => numbers.OnRepeat is { } on && playable(on.Track) ? Take(on.Track) : null,
                RecapPage.Summary => top.FirstOrDefault(),
                _ => null,
            };
            if (own is not null)
            {
                heldFor = songs.Count > 0 && songs[^1]?.Id == own.Id ? heldFor + 1 : 1;
                songs.Add(own);
            }
            else if (songs.Count > 0 && songs[^1] is { } last && heldFor < 2)
            {
                // A snippet is about two pages long: the next page keeps it.
                heldFor++;
                songs.Add(last);
            }
            else
            {
                heldFor = 1;
                songs.Add(Fresh());
            }
        }
        Songs = songs;
    }
}

/// <summary>A small random number generator with a seed (SplitMix64), the same in Swift and C#.</summary>
internal sealed class SplitMix(ulong seed)
{
    private ulong _state = seed;

    public ulong Next()
    {
        unchecked
        {
            _state += 0x9E3779B97F4A7C15;
            var z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
            return z ^ (z >> 31);
        }
    }

    /// <summary>0 .. count - 1.</summary>
    public int Next(int count) => count <= 1 ? 0 : (int)(Next() % (ulong)count);

    public void Shuffle<T>(IList<T> list)
    {
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
}
