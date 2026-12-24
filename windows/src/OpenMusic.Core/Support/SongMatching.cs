using System.Globalization;
using System.Text;

namespace OpenMusic.Core.Support;

/// <summary>
/// Tells whether a song on one service is the same recording as a song on another, from title, artists and length
/// alone (Swift: <c>SongMatching</c> and <c>SongMatching.Upload</c>, same numbers). Used by the SoundCloud stand-in and
/// Convert Playlist.
/// </summary>
public static class SongMatching
{
    /// <summary>Lowercased, accents folded.</summary>
    public static string Fold(string text) => Plain(text).Replace("ß", "ss").Replace('ı', 'i');

    private static string Plain(string text)
    {
        var d = text.Normalize(NormalizationForm.FormKD);
        var b = new StringBuilder(d.Length);
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) b.Append(c);
        return b.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant().Replace('ł', 'l').Replace('ø', 'o');
    }

    /// <summary>Letters and digits only, split into words.</summary>
    public static List<string> Words(string text)
    {
        var kept = new string(text.Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray());
        return [.. kept.Split(' ', StringSplitOptions.RemoveEmptyEntries)];
    }

    /// <summary>Lowercased, accents folded, without bracketed extras and featured artists, letters and digits only.</summary>
    public static string Normalize(string text) => WithoutExtras(Fold(text));

    /// <summary>The same as saved names have it, with ß and ı as before 2026-12-24: a key that is on disk and on the hub stays
    /// what it was.</summary>
    internal static string SavedName(string text) => WithoutExtras(Plain(text).Replace('ß', 's'));

    private static string WithoutExtras(string s)
    {
        foreach (var (open, close) in new[] { ('(', ')'), ('[', ']') })
            while (s.IndexOf(open) is var a and >= 0 && s.IndexOf(close, a) is var z and >= 0) s = s.Remove(a, z - a + 1);
        foreach (var marker in new[] { " - official", " feat. ", " feat ", " ft. ", " ft ", " - remaster", " - live" })
            if (s.IndexOf(marker, StringComparison.Ordinal) is var at and >= 0) s = s[..at];
        return string.Join(' ', Words(s));
    }

    // MARK: Versions

    /// <summary>A kind of recording that is a different song for the listener: a live take is not the studio one.</summary>
    public enum Version { Live, Remix, Acoustic, SpedUp, Slowed, Instrumental, Demo, Cover, Extended, RadioEdit, EightD, BassBoosted, Mashup, Loop }

    private static readonly Version[] AllVersions = Enum.GetValues<Version>();

    /// <summary>Swift's raw value, for keys that must read the same on both platforms.</summary>
    public static string RawValue(this Version v) => v switch
    {
        Version.SpedUp => "spedUp",
        Version.RadioEdit => "radioEdit",
        Version.EightD => "eightD",
        Version.BassBoosted => "bassBoosted",
        _ => v.ToString().ToLowerInvariant(),
    };

    /// <summary>Its name, as titles write it ("Sped Up").</summary>
    public static string Label(this Version v) => v switch
    {
        Version.SpedUp => "Sped Up",
        Version.RadioEdit => "Radio Edit",
        Version.EightD => "8D",
        Version.BassBoosted => "Bass Boosted",
        _ => v.ToString(),
    };

    /// <summary>Word sequences that mark it, as <see cref="Words"/> of <see cref="Fold"/> give them (й and ブ lose their
    /// marks there, too). A word ending in * stands for all that begin so.</summary>
    public static string[][] Marks(Version v) => FoldedMarks[v];

    private static readonly Dictionary<Version, string[][]> FoldedMarks = AllVersions.ToDictionary(v => v,
        v => WrittenMarks(v).Select(m => m.Split(' ').Select(Fold).ToArray()).ToArray());

    private static string[] WrittenMarks(Version v) => v switch
    {
        Version.Live => ["live", "en vivo", "ao vivo", "en directo", "na zywo", "canlı", "концерт*", "вживую", "ライブ", "라이브"],
        Version.Remix => ["remix", "rmx", "bootleg", "vip mix", "club mix", "flip", "ремикс*", "リミックス", "리믹스"],
        Version.Acoustic => ["acoustic", "unplugged", "akustik", "akustisch", "akustyczn*", "акустик*", "акустическ*"],
        Version.SpedUp => ["sped up", "speed up", "nightcore", "spedup", "speedup", "sped", "speed version", "s p e d u p", "ускорен*", "przyspieszon*", "beschleunigt", "hızlandır*"],
        Version.Slowed => ["slowed", "s l o w e d", "reverb", "daycore", "замедл*", "медленная версия", "zwolnion*", "spowolnion*", "verlangsamt", "yavaşlat*"],
        Version.Instrumental => ["instrumental", "karaoke", "off vocal", "no vocals", "backing track", "drumless", "инструментал*", "караоке", "минус", "минусовка", "カラオケ", "노래방"],
        Version.Demo => ["demo", "демо"],
        Version.Cover => ["cover", "кавер*", "カバー", "커버"],
        Version.Extended => ["extended"],
        Version.EightD => ["8d", "9d", "10d", "12d", "16d", "24d", "32d", "64d", "100d", "8 d audio", "8daudio", "3d audio", "3d sound", "360 audio", "8д", "16д"],
        Version.BassBoosted => ["bass boosted", "bass boost", "bassboosted", "bassboost", "extra bass", "podbity bas", "басс буст*", "бас буст*", "бассбуст*"],
        Version.Mashup => ["mashup", "mash up", "мэшап*", "мешап*"],
        Version.Loop => ["loop", "looped", "1 hour", "one hour", "10 hours", "1 stunde", "1 godzina", "1 час"],
        _ => ["radio edit"],
    };

    /// <summary>Whether a word of a title belongs to a mark of <paramref name="version"/>.</summary>
    private static bool IsMarkWord(string word, Version version) => Marks(version).Any(mark => mark.Any(m => Fits(m, word)));

    /// <summary>A word that alone marks a version ("ремикс"), so it names nobody.</summary>
    private static bool IsMark(string word) => AllVersions.SelectMany(Marks).Any(m => m.Length == 1 && Fits(m[0], word));

    private static bool Fits(string mark, string word) =>
        mark.EndsWith('*') ? word.StartsWith(mark.AsSpan(0, mark.Length - 1), StringComparison.Ordinal) : mark == word;

    /// <summary>Marks that only count in a title's extras (brackets, after " - "): "Live Forever" is not a live take.</summary>
    private static bool NeedsExtras(Version v) =>
        v is Version.Live or Version.Demo or Version.Cover or Version.Extended or Version.RadioEdit or Version.Slowed or Version.Loop;

    /// <summary>Marks an upload may have anywhere in its title ("8D Audio | Artist - Song", "Nightcore - Song").</summary>
    internal static readonly Version[] Anywhere = [Version.EightD, Version.BassBoosted, Version.SpedUp, Version.Slowed];

    /// <summary>A title split into the song's name and what kind of recording it is.</summary>
    /// <param name="Which">Whose remix, which part, whose version ("Avicii Remix", "Part 2", "Taylor's Version"), as words;
    /// empty when the title doesn't say. Two of one song that differ here are two recordings.</param>
    public sealed record TitleParts(string Base, HashSet<Version> Versions, string Which);

    private static readonly HashSet<string> PartWords = ["part", "parts", "pt", "pts", "teil", "vol", "volume", "chapter", "act"];

    /// <summary>What a remix, a part or a version is called by, not whose or which it is.</summary>
    private static readonly HashSet<string> PlainWords =
    [
        "remix", "rmx", "mix", "bootleg", "flip", "version", "edit", "official", "original", "audio", "video", "music", "lyric", "lyrics", "visualizer",
        "hd", "hq", "4k", "free", "download", "dl", "the", "by", "album", "single", "main", "full", "lp", "studio", "standard", "explicit", "clean",
        "radio", "remaster", "remastered", "stereo", "mono", "feat", "ft", "live", "acoustic", "unplugged", "extended", "instrumental", "karaoke", "demo",
        "cover", "sped", "speed", "up", "slowed", "reverb", "nightcore", "akustik", "akustisch", "boosted", "hour", "soundtrack", "inch",
    ];

    /// <summary>The release it is on, not another recording ("Deluxe Version", "Bonus Track Version").</summary>
    private static readonly HashSet<string> ReleaseWords = ["deluxe", "super", "expanded", "anniversary", "bonus", "track", "special", "edition", "reissue"];

    /// <param name="edits">Whose edit or mix counts, too (<see cref="StandInRules"/>).</param>
    internal static string Which(IEnumerable<List<string>> extras, bool edits = false)
    {
        var said = new List<string>();
        foreach (var words in extras)
        {
            var part = words.FindIndex(PartWords.Contains);
            if (part >= 0 && part + 1 < words.Count) said.Add(words[part + 1]);
            else if (words.Contains("version") || (edits && (words.Contains("edit") || words.Contains("mix"))) || Marks(Version.Remix).Any(m => Find(m, words) >= 0))
            {
                // (A 7" or 12" version names the record; "Version 7" is the seventh.)
                var names = words.Where((w, i) => !PlainWords.Contains(w) && !IsMark(w) && !(w.Length == 4 && w.All(char.IsAsciiDigit))
                    && !(w is "7" or "12" && i + 1 < words.Count)).ToList();
                // "25th Anniversary Version": which anniversary isn't which recording either.
                var isAnniversary = words.Contains("anniversary");
                var own = names.Where(w => !ReleaseWords.Contains(w) && !(isAnniversary && (char.IsAsciiDigit(w[0]) || w is "year" or "years"))).ToList();
                // But a "25th Anniversary Remix" isn't the remix, nor "Super Slowed" the slowed one: there they are its name.
                var isAnotherMix = own.Count == 0 && new[] { Version.Remix, Version.SpedUp, Version.Slowed }.SelectMany(Marks).Any(m => Find(m, words) >= 0);
                said.AddRange(isAnotherMix ? names : own);
            }
        }
        return string.Join(' ', said);
    }

    public static TitleParts Parts(string title)
    {
        var main = Fold(title);
        var extras = new List<string>();
        foreach (var (open, close) in new[] { ('(', ')'), ('[', ']'), ('{', '}') })
            while (main.IndexOf(open) is var a and >= 0 && main.IndexOf(close, a) is var z and >= 0)
            {
                extras.Add(main[(a + 1)..z]);
                main = main.Remove(a, z - a + 1);
            }
        foreach (var dash in new[] { " - ", " – ", " — " })
            if (main.IndexOf(dash, StringComparison.Ordinal) is var at and >= 0)
            {
                extras.Add(main[(at + dash.Length)..]);
                main = main[..at];
            }
        foreach (var marker in new[] { " feat. ", " feat ", " ft. ", " ft ", " featuring " })
            if (main.IndexOf(marker, StringComparison.Ordinal) is var at and >= 0) main = main[..at];
        var extraWords = extras.Select(Words).ToList();
        var mainWords = Words(main);
        var versions = new HashSet<Version>();
        foreach (var version in AllVersions)
            foreach (var mark in Marks(version))
            {
                if (extraWords.Any(w => Find(mark, w) >= 0)) versions.Add(version);
                if (!NeedsExtras(version) && Find(mark, mainWords) is var i and > 0)
                {
                    // "Song Remix", "Song sped up": a version word after the name.
                    versions.Add(version);
                    mainWords.RemoveRange(i, mark.Length);
                }
            }
        return new TitleParts(string.Join(' ', mainWords), versions, Which(extraWords));
    }

    internal static int Find(IReadOnlyList<string> mark, IReadOnlyList<string> words)
    {
        if (mark.Count == 0 || words.Count < mark.Count) return -1;
        for (var i = 0; i <= words.Count - mark.Count; i++)
        {
            var same = true;
            for (var j = 0; j < mark.Count && same; j++) same = Fits(mark[j], words[i + j]);
            if (same) return i;
        }
        return -1;
    }

    // MARK: "Artist - Title"

    private static readonly string[] Dashes = [" - ", " – ", " — "];

    /// <summary>The song's own name when its title starts with one of <paramref name="artists"/>, as uploads are titled:
    /// "Daft Punk - Get Lucky" by "Daft Punk" or "DaftPunkVEVO" is "Get Lucky". Else the title as it is, also for a song
    /// named like its artist with a note behind it ("Iron Maiden - Live", "Bad Company - 2015 Remaster").</summary>
    public static string OwnName(string title, IEnumerable<ArtistRef> artists)
    {
        if (Cut(title) is not var (before, after) || IsNote(after)) return title;
        static IEnumerable<string> Names(string text) => Upload.Split(text).Append(text).Select(n => Upload.Glued(Words(Fold(n)))).Where(n => n.Length > 0);
        var named = Names(WithoutBrackets(before)).ToHashSet();
        return artists.SelectMany(a => Names(a.Name)).Any(named.Contains) ? after : title;
    }

    /// <summary>What stands before and after a title's first " - ", or null.</summary>
    internal static (string Before, string After)? Cut(string title)
    {
        var (at, length) = Dashes.Select(d => (At: title.IndexOf(d, StringComparison.Ordinal), d.Length)).Where(d => d.At >= 0).DefaultIfEmpty((-1, 0)).Min();
        return at < 0 ? null : (title[..at], title[(at + length)..].Trim());
    }

    internal static string WithoutBrackets(string title)
    {
        foreach (var (open, close) in new[] { ('(', ')'), ('[', ']') })
            while (title.IndexOf(open) is var a and >= 0 && title.IndexOf(close, a) is var z and >= 0) title = title.Remove(a, z - a + 1);
        return title;
    }

    private static readonly HashSet<string> NoteWords =
        ["version", "mix", "edit", "single", "album", "original", "mono", "stereo", "studio", "bonus", "track", "session", "sessions", "take", "recording", "soundtrack", "inch"];

    /// <summary>The part after a " - " tells which recording it is ("Live at Wembley", "2011 Remaster", "Single Version"),
    /// not what the song is called ("Live Forever", "1999").</summary>
    internal static bool IsNote(string after)
    {
        var words = Words(Fold(WithoutBrackets(after)));
        if (words.Count == 0 || words.Any(w => w is "remaster" or "remastered")) return true;
        if (words is ["live", "at" or "in" or "from" or "on", ..]) return true;
        // 'From "Some Film"'
        if (words[0] == "from" && after.AsSpan().IndexOfAny("\"“”„«") >= 0) return true;
        var left = words.ToList();
        foreach (var mark in AllVersions.SelectMany(Marks))
            while (Find(mark, left) is var i and >= 0) left.RemoveRange(i, mark.Length);
        left.RemoveAll(NoteWords.Contains);
        return left.Count < words.Count && left.All(w => w.All(char.IsDigit));
    }

    // MARK: Scoring

    /// <summary>How well a candidate stands for a song, 0 to 100, and why.</summary>
    public sealed record Score(int Value, bool TitleMatches, bool ArtistMatches, double? LengthDifference,
        HashSet<Version> VersionDifference, HashSet<Version> CandidateVersions);

    /// <summary>Scores at or above this are taken without asking.</summary>
    public const int ConfidentScore = 80;

    public static Score ScoreOf(Track candidate, Track song) => Compare(candidate, Parts(candidate.Title), song, Parts(song.Title));

    /// <summary><see cref="ScoreOf"/> for Convert Playlist: a title that starts with the artist ("Daft Punk - Get Lucky") is
    /// read as the song's own name, on either side.</summary>
    public static Score ScoreByName(Track candidate, Track song) => Compare(candidate, NameParts(candidate, song), song, NameParts(song, candidate));

    private static TitleParts NameParts(Track track, Track other) => Parts(OwnName(track.Title, track.Artists.Concat(other.Artists)));

    private static Score Compare(Track candidate, TitleParts have, Track song, TitleParts want)
    {
        var value = 0;

        // Title: up to 45.
        var titleMatches = false;
        if (want.Base.Length > 0 && have.Base.Length > 0)
        {
            if (want.Base == have.Base)
            {
                value += 45;
                titleMatches = true;
            }
            else if ((want.Base.Contains(have.Base, StringComparison.Ordinal) || have.Base.Contains(want.Base, StringComparison.Ordinal))
                     && (double)Math.Min(want.Base.Length, have.Base.Length) / Math.Max(want.Base.Length, have.Base.Length) >= 0.5)
            {
                value += 32;
                titleMatches = true;
            }
            else
            {
                var a = want.Base.Split(' ').ToHashSet();
                var b = have.Base.Split(' ').ToHashSet();
                var jaccard = (double)a.Intersect(b).Count() / Math.Max(1, a.Union(b).Count());
                if (jaccard >= 0.5) value += (int)(30 * jaccard);
            }
        }

        // Artists: up to 30. Uploads often name the artist in the title or the channel.
        var artists = song.Artists.Select(a => Normalize(a.Name)).Where(a => a.Length > 0).ToList();
        var line = " " + Normalize(string.Join(' ', candidate.Artists.Select(a => a.Name)) + " " + candidate.Title) + " ";
        var squashed = line.Replace(" ", "");
        var channels = candidate.Artists.Select(a => Normalize(a.Name).Replace(" ", "")).ToList();
        bool Appears(string name)
        {
            var glued = name.Replace(" ", "");
            return line.Contains($" {name} ", StringComparison.Ordinal) || (glued.Length >= 5 && squashed.Contains(glued, StringComparison.Ordinal))
                || (glued.Length >= 3 && channels.Any(c => c.StartsWith(glued, StringComparison.Ordinal)));
        }
        var artistMatches = false;
        if (artists.Count > 0 && Appears(artists[0]))
        {
            value += 30;
            artistMatches = true;
        }
        else if (artists.Skip(1).Any(Appears))
        {
            value += 18;
            artistMatches = true;
        }
        else if (artists.Count == 0) value += 10;

        // Length: up to 25, and a penalty for a clearly different cut.
        double? difference = null;
        if (candidate.Duration is { } x && song.Duration is { } y && x > 0 && y > 0)
        {
            var d = x - y;
            difference = d;
            value += Math.Abs(d) switch
            {
                <= 2 => 25,
                <= 5 => 20,
                <= 10 => 12,
                <= 20 => 4,
                <= 45 => -10,
                _ => -25,
            };
        }
        else value += 10;

        if (!titleMatches) value = Math.Min(value, 30);
        if (!artistMatches && artists.Count > 0) value = Math.Min(value, 60);

        var versionDifference = new HashSet<Version>(want.Versions);
        versionDifference.SymmetricExceptWith(have.Versions);
        value -= 35 * Math.Min(2, versionDifference.Count);

        return new Score(Math.Clamp(value, 0, 100), titleMatches, artistMatches, difference, versionDifference, have.Versions);
    }

    /// <summary>Whether two titles name one song beyond doubt, more strictly than <see cref="Rank"/>: the same numbers
    /// ("Étude 2" isn't "Étude 21"), the same remix or part, and one name isn't only how the other begins ("Home",
    /// "Homesick").</summary>
    internal static bool IsSameName(Track candidate, Track song)
    {
        var (have, want) = (NameParts(candidate, song), NameParts(song, candidate));
        if (have.Which != want.Which) return false;
        if (have.Base == want.Base) return true;
        // More words are all right when they say nothing ("Song Official Audio").
        string[] a = have.Base.Split(' '), b = want.Base.Split(' ');
        var (longer, shorter) = a.Length >= b.Length ? (a, b) : (b, a);
        return Find(shorter, longer) is >= 0 and var at && longer.Where((_, i) => i < at || i >= at + shorter.Length).All(PlainWords.Contains);
    }

    // MARK: Verdict

    public enum Confidence { Confident, Unsure, NotFound }

    /// <summary>Below this nothing is offered as a match.</summary>
    public const int CandidateScore = 40;

    /// <summary>What a copy that plays only through a stand-in (SoundCloud's protected songs) ranks lower.</summary>
    private const int ProtectedPenalty = 15;

    /// <summary>A search result and how well it stands for the song.</summary>
    public sealed record Candidate(Track Track, Score Score);

    /// <summary>Sorts candidates best first and says how sure the best one is. Unplayable and repeated ones are left out,
    /// protected copies rank a little lower.</summary>
    public static (IReadOnlyList<Candidate> Ranked, Confidence Confidence) Rank(IEnumerable<Track> candidates, Track song)
    {
        var seen = new HashSet<string>();
        static int Order(Candidate c) => c.Score.Value - (c.Track.Extra.GetValueOrDefault("protected") == "1" ? ProtectedPenalty : 0);
        var ranked = candidates.Where(c => seen.Add(c.Id) && c.IsPlayable)
            .Select(c => new Candidate(c, ScoreByName(c, song)))
            .OrderByDescending(Order).ToList();
        if (ranked.Count == 0 || ranked[0].Score.Value < CandidateScore) return (ranked, Confidence.NotFound);
        var best = ranked[0];
        if (best.Score.Value < ConfidentScore || !best.Score.TitleMatches || !best.Score.ArtistMatches || best.Score.VersionDifference.Count > 0)
            return (ranked, Confidence.Unsure);
        // A close runner-up only matters when it is another recording (other length, other version, other name):
        // the same song twice (single and album) is no doubt.
        if (ranked.Count > 1 && ranked[1] is var runner && runner.Score.Value >= best.Score.Value - 8)
        {
            var sameCut = Math.Abs((runner.Track.Duration ?? 0) - (best.Track.Duration ?? 0)) <= 3;
            var sameKind = runner.Score.CandidateVersions.SetEquals(best.Score.CandidateVersions)
                && NameParts(runner.Track, song).Base == NameParts(best.Track, song).Base;
            if (!(sameCut && sameKind)) return (ranked, Confidence.Unsure);
        }
        return (ranked, Confidence.Confident);
    }

    /// <summary>What to search for: the song's name with its version words, then the main artist.</summary>
    public static string Query(Track song)
    {
        // The original title minus brackets keeps the spelling the services index ("Don't", not "don t").
        var title = OwnName(song.Title, song.Artists);
        var versions = Parts(title).Versions.Select(v => v.Label().ToLowerInvariant()).Order(StringComparer.Ordinal);
        var name = WithoutBrackets(title);
        if (name.IndexOf(" - ", StringComparison.Ordinal) is var at and >= 0) name = name[..at];
        return string.Join(' ', new[] { name.Trim() }.Concat(versions).Append(song.Artists.FirstOrDefault()?.Name ?? "").Where(s => s.Length > 0));
    }

    /// <summary>The search after <see cref="Query"/> when that gave no sure match: the name alone with the main artist (no
    /// version words, no extras). When <paramref name="nothingFound"/> and the title goes on after a " - ", its whole text:
    /// the part left out may be the song's name (a channel that re-uploads "Artist - Title").</summary>
    public static string SecondQuery(Track song, bool nothingFound)
    {
        var title = OwnName(song.Title, song.Artists);
        var artist = song.Artists.FirstOrDefault()?.Name ?? "";
        var parts = nothingFound && Cut(title) is var (_, after) && !IsNote(after)
            ? new[] { artist, WithoutBrackets(title).Trim() }
            : [Parts(title).Base, Normalize(artist)];
        return string.Join(' ', parts.Where(s => s.Length > 0));
    }

    // MARK: Uploads

    /// <summary>
    /// A song as uploaders on SoundCloud title it ("Artist - Title (sped up) [Free DL]"): finds the same song by words
    /// rather than by fields (Swift: <c>SongMatching.Upload</c>).
    /// </summary>
    public sealed class Upload
    {
        private readonly List<string> _titleWords;
        private readonly HashSet<string> _coreWords;
        private readonly HashSet<string> _styles;
        private readonly List<List<string>> _names;
        private readonly double? _duration;
        public HashSet<Version> Versions { get; }

        /// <summary>A score at or above this is the same kind of recording at about the same length.</summary>
        public const int SureScore = 90;

        public Upload(Track track)
        {
            var title = track.Title.Normalize(NormalizationForm.FormKC).Replace("|", " - ").Replace('_', ' ');
            Versions = VersionsOf(title);
            var raw = Words(title.ToLowerInvariant());
            var folded = raw.Select(FoldWord).ToList();
            var junk = JunkPositions(folded);
            var kept = folded.Where((_, i) => !junk.Contains(i)).ToList();
            _titleWords = kept;
            _coreWords = kept.ToHashSet();
            _coreWords.RemoveWhere(w => Versions.Any(v => IsMarkWord(w, v)));
            _coreWords.ExceptWith(StyleWords);
            _coreWords.ExceptWith(Joining);
            _styles = kept.Where(StyleWords.Contains).ToHashSet();
            _names = [.. track.Artists.SelectMany(a => Split(a.Name)).Select(n => Words(FoldWord(n))).Where(w => w.Count > 0)];
            _duration = track.Duration;
        }

        private static string FoldWord(string s) => Fold(s.Normalize(NormalizationForm.FormKC));

        /// <summary>How well <paramref name="candidate"/> stands for the upload, higher is better; null when it isn't the same song.</summary>
        public int? ScoreOf(Track candidate)
        {
            var candidateVersions = VersionsOf(candidate.Title);
            var candidateWords = Words(FoldWord(candidate.Title));
            var candidateJunk = JunkPositions(candidateWords);
            var versions = candidateVersions.Union(Versions).ToList();
            var words = candidateWords.Where((_, i) => !candidateJunk.Contains(i)).ToHashSet();
            words.RemoveWhere(w => versions.Any(v => IsMarkWord(w, v)));
            words.ExceptWith(StyleWords);
            words.ExceptWith(Joining);
            var artists = candidate.Artists.SelectMany(a => Split(a.Name)).Select(n => Words(FoldWord(n))).Where(w => w.Count > 0).ToList();

            var named = artists.Where(artist => Find(artist, _titleWords) >= 0 || _names.Any(n => Find(artist, n) >= 0)
                || (Glued(artist).Length >= 4 && _names.Any(n => Glued(n) == Glued(artist)))).ToList();
            if (named.Count == 0) return null;
            var artistWords = named.SelectMany(a => a).ToHashSet();
            var nameWords = new HashSet<string>(words);
            nameWords.ExceptWith(artists.SelectMany(a => a));
            if (nameWords.Count == 0) return null;
            var known = _titleWords.Concat(_names.SelectMany(n => n)).ToHashSet();
            var strays = words.Count(w => !known.Contains(w));
            if (strays > (words.Count >= 4 ? 1 : 0)) return null;
            var accounted = words.Union(artistWords).ToHashSet();
            var coverage = _coreWords.Count == 0 ? 1 : (double)_coreWords.Count(accounted.Contains) / _coreWords.Count;
            if (coverage < 0.5) return null;

            var value = 60 + (int)(10 * coverage);
            var candidateStyles = candidateWords.Where(StyleWords.Contains).ToHashSet();
            value += 5 * _styles.Count(candidateStyles.Contains) - 3 * candidateStyles.Count(s => !_styles.Contains(s));
            var differs = new HashSet<Version>(Versions);
            differs.SymmetricExceptWith(candidateVersions);
            if (differs.Count == 0)
            {
                value += 20;
                if (candidate.Duration is { } a && _duration is { } b && a > 0 && b > 0)
                    value += Math.Abs(a - b) switch { <= 3 => 15, <= 10 => 8, <= 30 => 0, _ => -10 };
            }
            else value -= 15 * differs.Count;
            return value;
        }

        /// <summary><see cref="Parts"/>' versions, and those that may stand anywhere (<see cref="Anywhere"/>).</summary>
        public static HashSet<Version> VersionsOf(string title)
        {
            var found = Parts(title).Versions;
            var words = Words(FoldWord(title));
            foreach (var version in Anywhere)
                if (Marks(version).Any(m => Find(m, words) >= 0)) found.Add(version);
            return found;
        }

        /// <summary>"A, B &amp; C feat. D" → ["A", "B", "C", "D"].</summary>
        internal static List<string> Split(string names)
        {
            var parts = new List<string> { names };
            foreach (var separator in new[] { ",", "&", "/", " x ", " X ", " feat. ", " feat ", " ft. ", " ft ", " featuring ", " and ", " und ", " i ", " y ", " et ", " ve ", " и ", " vs. ", " vs " })
                parts = [.. parts.SelectMany(p => p.Split(separator))];
            return [.. parts.Select(p => p.Trim()).Where(p => p.Length > 0)];
        }

        internal static string Glued(List<string> words)
        {
            var name = string.Concat(words);
            foreach (var suffix in new[] { "vevo", "official", "music", "topic" })
                if (name.EndsWith(suffix, StringComparison.Ordinal) && name.Length > suffix.Length + 2) name = name[..^suffix.Length];
            return name;
        }

        /// <summary>Folded words without "free dl" and the like; a name that is nothing else stays.</summary>
        internal static List<string> WithoutJunk(List<string> words)
        {
            var junk = JunkPositions(words);
            var kept = words.Where((_, i) => !junk.Contains(i)).ToList();
            return kept.Count == 0 ? words : kept;
        }

        private static HashSet<int> JunkPositions(List<string> words)
        {
            var output = new HashSet<int>();
            foreach (var phrase in Junk)
            {
                if (words.Count < phrase.Length) continue;
                for (var i = 0; i <= words.Count - phrase.Length; i++)
                {
                    var same = true;
                    for (var j = 0; j < phrase.Length && same; j++) same = words[i + j] == phrase[j];
                    if (same) for (var j = 0; j < phrase.Length; j++) output.Add(i + j);
                }
            }
            return output;
        }

        private static readonly string[][] Junk =
        [
            ["free", "dl"], ["free", "download"], ["out", "now"], ["official", "music", "video"], ["official", "video"],
            ["official", "audio"], ["music", "video"], ["lyric", "video"], ["lyrics"], ["visualizer"], ["premiere"],
            ["audio"], ["hq"], ["hd"], ["4k"], ["prod"], ["prod", "by"], ["clip"], ["tiktok"], ["version"], ["ver"],
        ];

        private static readonly HashSet<string> StyleWords =
        [
            "hardstyle", "phonk", "funk", "brazil", "brazilian", "edit", "mashup", "mix", "bass", "boosted", "8d",
            "jersey", "club", "house", "techno", "drill", "trap", "lofi", "super", "ultra", "rework", "remake", "vip",
        ];

        private static readonly HashSet<string> Joining = ["feat", "ft", "featuring", "x", "vs", "and", "with", "by", "the"];
    }
}

/// <summary>Why YouTube refused a song (Swift: <c>YouTubeRefusal</c>), read from the failure's message. YouTube's own
/// words stay in it, in English, so this reads the same whatever language the app shows.</summary>
public enum YouTubeRefusal { BotCheck, AgeRestricted, Unavailable }

public static class YouTubeRefusals
{
    public static YouTubeRefusal? From(string message)
    {
        var text = message.ToLowerInvariant();
        if (text.Contains("not a bot", StringComparison.Ordinal)) return YouTubeRefusal.BotCheck;
        if (new[] { "confirm your age", "age-restricted", "inappropriate for some users", "age_check_required", "age_verification_required" }
            .Any(s => text.Contains(s, StringComparison.Ordinal))) return YouTubeRefusal.AgeRestricted;
        if (new[] { "video unavailable", "video is unavailable", "not available", "no longer available", "has been removed",
                "video is private", "private video", "has been terminated" }.Any(s => text.Contains(s, StringComparison.Ordinal)))
            return YouTubeRefusal.Unavailable;
        return null;
    }
}
