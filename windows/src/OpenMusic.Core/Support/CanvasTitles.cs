using System.Text;
using System.Text.RegularExpressions;

namespace OpenMusic.Core.Support;

/// <summary>Which part of a title is the song's name and which its artist (Swift: <c>CanvasTitles.swift</c>).</summary>
public static partial class CanvasMatching
{
    /// <summary>A title taken apart at its dashes and bars.</summary>
    /// <param name="Name">The song's name, without credits.</param>
    /// <param name="Rest">What follows it and is neither an artist nor a note about the recording: its other name, or, when
    /// nobody in the title is known, the song's name after its performer's.</param>
    /// <param name="People">The parts that name an artist.</param>
    /// <param name="Own">Everything but the people: what the title says about the song.</param>
    private sealed record Reading(string Name, string Rest, IReadOnlyList<string> People, string Own)
    {
        /// <summary>"夜の港 - Yoru no Minato": one name in two scripts.</summary>
        public bool IsTranslated => Rest.Length > 0 && IsCjk(WithoutBrackets(Name, Brackets)) && !IsCjk(Rest);

        /// <summary>"One - Two" and neither is known to be the artist: either may be the song's name.</summary>
        public bool IsOpen => Rest.Length > 0 && People.Count == 0 && !IsTranslated;
    }

    [GeneratedRegex(@"(?<![\p{L}\p{N}])([MPＭＰ])[/／.]([VＶ])(?!\.?[\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SlashedVideo();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])w/(?!o(?:ut)?\b)\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SlashedWith();

    /// <summary>"M/V" is one word and "w/ Mira" a credit: their slashes part nothing.</summary>
    private static string Spelled(string title) => SlashedWith().Replace(SlashedVideo().Replace(title, "$1$2"), "feat. ");

    private const string DashSigns = "-–—―";

    private static bool IsBar(char c) => c is '|' or '｜' or '/' or '／';

    /// <summary>Which characters stand inside brackets: a dash or a bar there parts nothing.</summary>
    private static bool[] Bracketed(string title)
    {
        var inside = new bool[title.Length];
        foreach (var (open, close) in Brackets)
            for (var a = title.IndexOf(open); a >= 0;)
            {
                var b = title.IndexOf(close, a);
                if (b < 0) break;
                Array.Fill(inside, true, a, b - a + 1);
                a = title.IndexOf(open, b);
            }
        return inside;
    }

    private static List<string> Split(string title, Func<int, bool> at)
    {
        var inside = Bracketed(title);
        var parts = new List<string>();
        var from = 0;
        for (var i = 0; i < title.Length; i++)
        {
            if (inside[i] || !at(i)) continue;
            parts.Add(title[from..i]);
            from = i + 1;
        }
        parts.Add(title[from..]);
        var said = parts.Select(p => p.Trim()).Where(p => Words(p).Count > 0).ToList();
        return said.Count == 0 ? [title] : said;
    }

    private static string OneName(string folded) =>
        Words(folded) is var w && w.Count > 1 && w[0] == "the" ? Glued(w.Skip(1)) : Glued(w);

    /// <summary>Everybody a text names, glued: "Nova Hale x Mira - Topic" is "novahale" and "mira".</summary>
    private static List<string> Everybody(string name) =>
        [.. SongMatching.Upload.Split(PlainName(name)).Select(OneName).Where(n => n.Length > 0)];

    private static string PlainName(string name) => WithoutBrackets(Fold(WithoutCredits(name)), Brackets).Replace("×", " x ", StringComparison.Ordinal);

    /// <summary><see cref="Everybody"/>, and all of it as one name ("Salt &amp; Smoke").</summary>
    private static HashSet<string> Called(string name) =>
        Everybody(name).Append(OneName(PlainName(name))).Where(n => n.Length > 0).ToHashSet(StringComparer.Ordinal);

    private static readonly HashSet<string> VideoMarks = Set("official", "video", "mv", "pv", "videoclip", "clip", "公式", "ミュージックビデオ");

    /// <summary>"Official Video", "MV": says nothing about the song.</summary>
    private static bool IsNothing(string part) => Words(WithoutBrackets(Fold(part), Brackets)).All(Junk.Contains);

    /// <summary>The bar that stands right before the first artist, or null when nothing else stands before that one.</summary>
    private static int? BarBefore(string part, Func<string, bool> isArtist)
    {
        var inside = Bracketed(part);
        int[] bars = [-1, .. Enumerable.Range(0, part.Length).Where(i => !inside[i] && IsBar(part[i])), part.Length];
        for (var k = 0; k + 1 < bars.Length; k++)
            if (isArtist(part[(bars[k] + 1)..bars[k + 1]])) return k > 0 ? bars[k] : null;
        return null;
    }

    private static Reading Read(string title, IEnumerable<ArtistRef> artists)
    {
        title = Spelled(title);
        var known = artists.SelectMany(a => Called(a.Name)).ToHashSet(StringComparer.Ordinal);
        bool IsArtist(string part) => Called(part).Overlaps(known);
        // Before the song one of them is enough ("Nova Hale x Mira - Song"); behind it "Salt & Smoke: The Film" is no artist.
        bool IsOnlyArtists(string part) => IsArtist(part) && (known.Contains(OneName(PlainName(part))) || Everybody(part).All(known.Contains));
        bool Space(int i) => i >= 0 && i < title.Length && char.IsWhiteSpace(title[i]);
        bool Dash(int i) => DashSigns.Contains(title[i]);

        var parts = Split(title, i => Dash(i) && Space(i - 1) && Space(i + 1));
        if (parts.Count == 1)
        {
            // A bar or a slash belongs to many names ("AC/DC", "24/7"): it counts beside an artist or an "Official Video".
            var bars = Split(title, i => IsBar(title[i]));
            if (bars.Any(p => IsArtist(p) || (IsNothing(p) && Words(Fold(p)).Any(VideoMarks.Contains)))) parts = bars;
        }
        else
        {
            // "Song / Artist - From the Album": the song stands before the bar. ("Artist / Guest - Song" stays the
            // artists', and "MV" is no song.)
            var first = parts[0];
            if (BarBefore(first, IsArtist) is { } bar) parts = [.. IsNothing(first[..bar]) ? [] : new[] { first[..bar].Trim() }, first[(bar + 1)..].Trim(), .. parts.Skip(1)];
        }
        if (parts.Count == 1)
        {
            // "ARTIST- SONG", "ARTIST: SONG": only when what stands before is the artist.
            var inside = Bracketed(title);
            for (var i = 1; i < title.Length - 1; i++)
            {
                if (inside[i] || !(title[i] is ':' or '：' || (Dash(i) && (Space(i - 1) || Space(i + 1)))) || !IsArtist(title[..i]) || Words(title[(i + 1)..]).Count == 0) continue;
                parts = [title[..i].Trim(), title[(i + 1)..].Trim()];
                break;
            }
        }
        if (parts.Count == 1) return new Reading(WithoutCredits(title).Trim(), "", [], title);

        // (By their places, not their words: "Nova Hale - Nova Hale" is the song called like its artist.)
        var names = Enumerable.Range(0, parts.Count).Where(i => !IsNothing(parts[i]) && (i == 0 || !SongMatching.IsNote(parts[i]))).ToList();
        if (names.Count == 0) names.Add(0);
        var people = new List<int>();
        foreach (var i in names.ToList())
            if (names.Count > 1 && (i == 0 ? IsArtist(parts[i]) : IsOnlyArtists(parts[i])))
            {
                people.Add(i);
                names.Remove(i);
            }
        // (What an artist's part has in brackets is about the song: "Nova Hale (Live) - Song".)
        static string InBrackets(string part)
        {
            var inside = Bracketed(part);
            return string.Concat(part.Where((_, i) => inside[i]));
        }
        var own = parts.Select((p, i) => people.Contains(i) ? InBrackets(p) : p).Where(p => p.Length > 0);
        var bare = names.Select(i => WithoutCredits(parts[i]).Trim()).ToList();
        return new Reading(bare[0], string.Join(' ', bare.Skip(1)), [.. people.Select(i => parts[i])], string.Join(' ', own));
    }

    /// <summary>The words of a name: without brackets, unless there is nothing else ("(Intro)"), without junk, and without
    /// what only says which recording it is. "Turn It Off" keeps its "off".</summary>
    private static List<string> NameWords(string name)
    {
        var folded = Fold(name);
        var all = Words(WithoutBrackets(folded, Brackets));
        if (all.Count == 0) all = Words(folded);
        var isVersion = Versions(name).Count > 0;
        var kept = new List<string>();
        foreach (var word in all)
        {
            if (Junk.Contains(word) || (isVersion && VersionWords.Contains(word))) continue;
            var said = IsCjk(word) && isVersion ? VersionParts.Aggregate(word, (w, part) => w.Replace(part, "", StringComparison.Ordinal)) : word;
            if (said.Length > 0) kept.Add(said);
        }
        return kept.Count == 0 ? all : kept;
    }

    // MARK: Censored words

    [GeneratedRegex(@"[\p{L}\p{N}]+\*[\p{L}\p{N}*]*")]
    private static partial Regex CensoredWord();

    [GeneratedRegex(@"[\p{L}\p{N}*]+")]
    private static partial Regex AnyWord();

    /// <summary><paramref name="title"/> with its "F*ck" as <paramref name="other"/> writes the word.</summary>
    private static string Uncensored(string title, string other)
    {
        if (!title.Contains('*')) return title;
        var words = AnyWord().Matches(other).Select(m => m.Value).ToList();
        return CensoredWord().Replace(title, m => words.FirstOrDefault(w => IsSameCensored(Fold(m.Value), Fold(w))) ?? m.Value);
    }

    private static bool IsSameCensored(string a, string b) =>
        a.Length == b.Length && b.Any(c => c != '*') && a.Zip(b).All(p => p.First == p.Second || p.First == '*' || p.Second == '*');

    // MARK: Search words

    /// <summary>A word as it is searched for: "don't" and "f*ck" stay one.</summary>
    [GeneratedRegex(@"[\p{L}\p{M}\p{N}]+(?:['’*]+[\p{L}\p{M}\p{N}]+)*(?:\*{2,})?")]
    private static partial Regex SearchWord();

    /// <summary>Small words an upload's name keeps in the search ("By the Harbor"), though they say nothing when titles are compared.</summary>
    private static readonly HashSet<string> SmallWords = Set("by", "the", "with", "and", "new", "song");

    /// <summary>A search with these finds the uploads that make no Canvas.</summary>
    private static readonly HashSet<string> StillWords = Set("audio", "lyric", "lyrics", "visualizer", "visualiser");

    private static bool IsSearched(string folded) => SmallWords.Contains(folded) || !(Junk.Contains(folded) || SubtitleWords.Contains(folded) || StillWords.Contains(folded));

    /// <summary>A name to search for, with what its brackets say about the song, not about the upload ("(Lyrics)").</summary>
    private static string Searched(string name)
    {
        foreach (var part in BracketPart().Matches(name).Select(m => m.Value))
            if (IsNothing(part[1..^1]) || Unusable(part, null) is not null) name = name.Replace(part, " ", StringComparison.Ordinal);
        return name;
    }

    [GeneratedRegex(@"\([^()]*\)|\[[^\[\]]*\]")]
    private static partial Regex BracketPart();

    /// <summary>What YouTube hangs on a channel's name.</summary>
    [GeneratedRegex(@"\s+[-–—]\s+Topic$|\s*VEVO$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChannelMark();

    /// <summary>The artist to search with: the one the title names, else the first; without what only channels are called.</summary>
    private static string Performer(Track song, Reading title)
    {
        var named = title.People.SelectMany(Called).ToHashSet(StringComparer.Ordinal);
        if ((song.Artists.FirstOrDefault(a => Called(a.Name).Overlaps(named)) ?? song.Artists.FirstOrDefault())?.Name is not { } name) return "";
        var bare = ChannelMark().Replace(name, "").Trim();
        if (bare.Length == 0 || bare == name.Trim()) return name.Trim();
        // "NovaHaleVEVO": the title spells it better.
        return title.People.SelectMany(p => SongMatching.Upload.Split(WithoutBrackets(WithoutCredits(p), Brackets))).FirstOrDefault(p => Called(p).Overlaps(Called(bare))) ?? bare;
    }

    /// <summary>An upload whose marks set off nothing but "MV" or the version ("【MV】Night Sky"): its title may name only
    /// the song.</summary>
    private static bool NamesOnlyOneThing(string title)
    {
        var text = Spelled(title);
        foreach (var mark in UploadMarks.Concat(["】", "」", "』"])) text = text.Replace(mark, "\n", StringComparison.Ordinal);
        return text.Split('\n').Count(p => CoreWords(WithoutCredits(p)).Count > 0) < 2;
    }

    private static string Spaced(params IEnumerable<string> parts) =>
        string.Join(' ', parts.SelectMany(p => p.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));

    private static string Query(Track song, bool versions)
    {
        var title = Read(song.Title, song.Artists);
        var artist = Performer(song, title);
        if (IsUpload(song))
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var words = SearchWord().Matches(WithoutCredits(Spelled(song.Title)).Normalize(NormalizationForm.FormKC)).Select(m => m.Value).Where(w =>
                Fold(w) is var f && IsSearched(f) && (versions || !VersionWords.Contains(f)) && seen.Add(f)).ToList();
            var isNamed = Words(Fold(artist)).All(seen.Contains);
            return Spaced([.. words, NamesOnlyOneThing(song.Title) && !isNamed ? artist : ""]);
        }
        string Bare(string text) => WithoutBrackets(text, [('(', ')'), ('[', ']')]) is var bare && Words(bare).Count > 0 ? bare : Spaced(SearchWord().Matches(text).Select(m => m.Value));
        // Whichever of the two is the song's name: both are searched for.
        var name = title.Rest.Length == 0 || title.IsTranslated ? Bare(title.Name) : Bare(title.Name) + " " + Bare(title.Rest);
        var said = Words(Fold(name));
        var kinds = versions ? Versions(title.Own).Order(StringComparer.Ordinal).Where(k => !Words(k).All(said.Contains)) : [];
        return Spaced([name, .. kinds, artist]);
    }

    /// <summary>The search after <see cref="Query(Track)"/>, when that found nothing.</summary>
    private static string SecondQuery(Track song)
    {
        if (IsOtherSpeed(song)) return Query(song, versions: false);
        var title = Read(song.Title, song.Artists);
        if (!IsUpload(song) && title.IsOpen)
            // An official video's "artist" is its channel, mostly a label here: its title says who it is. A song's artists are
            // the artists, so what follows the dash was no part of the name.
            return IsOfficial(song) ? Spaced(Searched(title.Name), Searched(title.Rest)) : Spaced(Searched(title.Name), Performer(song, title));
        var isNamed = title.People.Count > 0 || (IsUpload(song) && NamesOnlyOneThing(song.Title));
        return Spaced(isNamed ? "" : Performer(song, title), song.Title);
    }
}
