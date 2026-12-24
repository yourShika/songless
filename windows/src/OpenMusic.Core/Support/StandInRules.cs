using System.Text.RegularExpressions;

namespace OpenMusic.Core.Support;

/// <summary>
/// Which recording may play in place of a song that can't: the same one or none (Swift: <c>StandInRules</c>; both run
/// Fixtures/stand-in-rules.json and Fixtures/stand-in-matches.json). An 8D edit, a sped-up upload or somebody's remix never
/// stands in by itself; the listener may choose one (<see cref="Library.StandInChoices"/>), and that is never checked here.
/// </summary>
public static partial class StandInRules
{
    /// <summary>Seconds a copy may differ in length; an uploaded video has an intro sometimes.</summary>
    public const double LengthSlack = 10, VideoSlack = 15;
    /// <summary>So close a title that only contains the other one, or a song whose artist isn't known, has to be.</summary>
    public const double CloseLength = 3, TitleOnlyLength = 2;
    public const int TitleOnlyWords = 2, TitleOnlyLetters = 8;

    /// <summary>YouTube Music's kind of a hit (<c>Extra["musicVideoType"]</c>): the artist's own song, somebody's upload.</summary>
    public const string TypeKey = "musicVideoType";
    private const string OwnSong = "MUSIC_VIDEO_TYPE_ATV", SomebodysUpload = "MUSIC_VIDEO_TYPE_UGC";

    public static bool IsUpload(Track track) => track.Extra.GetValueOrDefault(TypeKey) == SomebodysUpload;
    private static bool IsOwnSong(Track track) => track.Extra.GetValueOrDefault(TypeKey) == OwnSong;

    // MARK: Versions

    /// <summary>What only tells the cut: the length decides whether it is the same recording.</summary>
    private static readonly HashSet<SongMatching.Version> Cuts = [SongMatching.Version.RadioEdit, SongMatching.Version.Extended];

    private static readonly SongMatching.Version[] AlbumVersions =
        [.. SongMatching.Anywhere, SongMatching.Version.Instrumental, SongMatching.Version.Mashup, SongMatching.Version.Loop];
    private static readonly SongMatching.Version[] ChannelVersions = [.. AlbumVersions, SongMatching.Version.Cover];

    /// <summary>What kind of recording a song says it is: its title (a stand-in's own one), its channel and its album.</summary>
    public static HashSet<SongMatching.Version> Versions(Track track) => VersionsOf(ReadingsOf(track)[0], track, []);

    /// <param name="makers">Who made the song: a band may be called "Loop Garden" or "Cover Street Club". Any other channel says
    /// with such a name what it uploads.</param>
    private static HashSet<SongMatching.Version> VersionsOf(Reading reading, Track track, IEnumerable<string> makers)
    {
        var known = makers.Select(ChannelName).ToHashSet(StringComparer.Ordinal);
        var found = SongMatching.Parts(reading.Title).Versions;
        AddMarked(found, SongMatching.Words(SongMatching.Fold(OwnTitle(track))), SongMatching.Anywhere);
        foreach (var artist in track.Artists)
        {
            var versions = known.Contains(ChannelName(artist.Name)) ? SongMatching.Anywhere : ChannelVersions;
            var words = SongMatching.Words(SongMatching.Fold(artist.Name));
            AddMarked(found, words, versions);
            // "Living Room Covers".
            AddMarked(found, [.. words.Select(w => w.Length > 4 && w[^1] == 's' ? w[..^1] : w)], versions);
            var glued = string.Concat(words);
            foreach (var (mark, version) in GluedMarks)
                if (glued.Contains(mark, StringComparison.Ordinal) && versions.Contains(version)) found.Add(version);
        }
        if (track.Album?.Title is { Length: > 0 } album)
        {
            var words = SongMatching.Words(SongMatching.Fold(album));
            AddMarked(found, words, AlbumVersions);
            if (words.Contains("unplugged")) found.Add(SongMatching.Version.Acoustic);
            if (words is ["live", "at" or "in" or "from" or "on", ..] || SongMatching.Parts(album).Versions.Contains(SongMatching.Version.Live))
                found.Add(SongMatching.Version.Live);
        }
        return found;
    }

    private static string ChannelName(string name) => SongMatching.Upload.Glued(SongMatching.Words(SongMatching.Fold(name)));

    /// <summary>Marks in a channel's name that is written in one word ("8DSounds", "NightcoreZone").</summary>
    private static readonly (string Mark, SongMatching.Version Version)[] GluedMarks =
    [
        ("8daudio", SongMatching.Version.EightD), ("8dsound", SongMatching.Version.EightD), ("8dmusic", SongMatching.Version.EightD),
        ("8dtune", SongMatching.Version.EightD), ("8dsong", SongMatching.Version.EightD), ("nightcore", SongMatching.Version.SpedUp),
        ("spedup", SongMatching.Version.SpedUp), ("slowed", SongMatching.Version.Slowed), ("bassboosted", SongMatching.Version.BassBoosted),
        ("karaoke", SongMatching.Version.Instrumental),
    ];

    private static void AddMarked(HashSet<SongMatching.Version> found, List<string> words, SongMatching.Version[] versions)
    {
        foreach (var version in versions)
            if (SongMatching.Marks(version).Any(mark => SongMatching.Find(mark, words) >= 0)) found.Add(version);
    }

    /// <summary>What the text under an upload says it is: only its first two lines count, and none with a link or a hashtag
    /// (those speak of other uploads).</summary>
    public static HashSet<SongMatching.Version> SaidBy(string? description)
    {
        var found = new HashSet<SongMatching.Version>();
        var lines = (description ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(2);
        foreach (var line in lines.Where(l => !l.Contains("http", StringComparison.OrdinalIgnoreCase) && !l.Contains('#')))
        {
            AddMarked(found, SongMatching.Words(SongMatching.Fold(line)), SongMatching.Anywhere);
            // The rest as in a title: in brackets, or as a note behind a dash. A sentence that says "live" isn't one.
            foreach (Match extra in Brackets().Matches(line)) AddMarked(found, SongMatching.Words(SongMatching.Fold(extra.Value)), Enum.GetValues<SongMatching.Version>());
            if (SongMatching.Cut(line) is var (_, after) && SongMatching.IsNote(after))
                AddMarked(found, SongMatching.Words(SongMatching.Fold(after)), Enum.GetValues<SongMatching.Version>());
        }
        return found;
    }

    /// <summary>Whether an upload's description says it is another version than <paramref name="song"/>.</summary>
    public static bool SaysAnother(string? description, Track song)
    {
        var said = SaidBy(description);
        said.ExceptWith(Versions(song));
        said.ExceptWith(Cuts);
        return said.Count > 0;
    }

    // MARK: Who and what

    /// <summary>One way to read a song: its name and who made it. An upload names its artist in the title.</summary>
    /// <param name="Artists">Folded, "A, B &amp; C" taken apart; empty when only the name is known.</param>
    /// <param name="Credit">The half of the title that is taken for who made it; empty when the title names nobody.</param>
    private sealed record Reading(string Title, List<string> Artists, string Credit = "");

    /// <summary>A stand-in's own title, else the song's; "8D Audio | Artist - Song" is one with dashes.</summary>
    private static string OwnTitle(Track track) =>
        (track.Extra.GetValueOrDefault("substituteTitle") ?? track.Title).Normalize(System.Text.NormalizationForm.FormKC).Replace("|", " - ").Replace(" – ", " - ").Replace(" — ", " - ")
            .Replace('_', ' ').Replace("  ", " ");

    /// <summary>A SoundCloud song with one artist only names who uploaded it.</summary>
    private static bool NamesUploader(Track song) => song.Provider == ProviderId.SoundCloud && song.Artists.Count == 1;

    private static List<string> Names(IEnumerable<string> names) =>
        [.. names.SelectMany(n => SongMatching.Upload.Split(n).Append(n)).Select(SongMatching.Normalize).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal)];

    /// <summary>Nobody but the uploader is named: neither beside it nor in the title ("Artist - Song").</summary>
    private static bool NamesNobody(Track song) => NamesUploader(song)
        && (SongMatching.Cut(SongMatching.OwnName(OwnTitle(song), song.Artists)) is not var (_, after) || after.Length == 0 || SongMatching.IsNote(after));

    private static List<Reading> ReadingsOf(Track song)
    {
        var title = SongMatching.OwnName(OwnTitle(song), song.Artists);
        var artists = Names(song.Artists.Select(a => a.Name));
        if (SongMatching.Cut(title) is not var (before, after) || after.Length == 0 || SongMatching.IsNote(after)) return [new(title, artists)];
        if (!NamesUploader(song)) return [new(title, artists)];
        // "X - Y": X made it, or the title is the other way round. The brackets belong to the song, wherever they are, and
        // "Song - Somebody Remix" names no artist.
        var byX = new Reading(after, Names([SongMatching.WithoutBrackets(before)]), before);
        var byY = SongMatching.WithoutBrackets(after);
        return SongMatching.Parts(byY).Versions.Count > 0 ? [byX] : [byX, new(before + BracketsOf(after), Names([byY]), byY)];
    }

    /// <summary>A title's name without its artist, and what stands in brackets or as a note behind a dash.</summary>
    private static (string Name, List<List<string>> Extras) NameOf(string title)
    {
        // "Some Song, Pt. 1" is "Some Song (Part 1)".
        title = PartAtEnd().Replace(title, " ($1)");
        var extras = Brackets().Matches(SongMatching.Fold(title)).Select(m => SongMatching.Words(m.Value)).ToList();
        var name = SongMatching.Fold(Brackets().Replace(title, " "));
        while (name.LastIndexOf(" - ", StringComparison.Ordinal) is var at and > 0)
        {
            var behind = name[(at + 3)..];
            // "Suite - Prelude" is a name, "Song - Somebody Remix" and "Song - 2011 Remaster" say which recording it is.
            if (!SongMatching.IsNote(behind) && SongMatching.Parts($"x ({behind})") is { Versions.Count: 0, Which.Length: 0 }) break;
            extras.Add(SongMatching.Words(behind));
            name = name[..at];
        }
        foreach (var marker in new[] { " feat. ", " feat ", " ft. ", " ft ", " featuring " })
            if (name.IndexOf(marker, StringComparison.Ordinal) is var at and > 0) name = name[..at];
        // "Song sped up": the version words aren't its name.
        var plain = SongMatching.Parts(name.Replace(" - ", " ")).Base;
        var words = SongMatching.Words(plain.Length > 0 ? plain : SongMatching.Fold(title));
        return (string.Join(' ', SongMatching.Upload.WithoutJunk(words)), extras);
    }

    [GeneratedRegex(@"[(\[{][^)\]}]*[)\]}]")]
    private static partial Regex Brackets();

    [GeneratedRegex(@"(?<=[^\s\-–—,]),?\s+((?:parts?|pts?|teil|vol|volume)\.?\s+(?:[0-9]+|[ivx]+))(?=\s*(?:$|[(\[{]))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PartAtEnd();

    private static readonly HashSet<string> StyleWords =
        ["hardstyle", "phonk", "techno", "drill", "lofi", "jersey", "rework", "remake", "house", "trap", "funk", "brazil",
         "acapella", "vip", "stripped", "muffled", "reversed", "reimagined", "rerecorded", "pitched", "session", "sessions",
         "piano", "faster", "slower", "tutorial", "reaction", "ringtone"];
    /// <summary>Those that are in many an artist's name, too ("Some House Band").</summary>
    private static readonly HashSet<string> Genres = ["techno", "drill", "jersey", "house", "trap", "funk", "brazil", "vip", "session", "sessions"];
    /// <summary>The same in other words.</summary>
    private static readonly (string[] Said, string Style)[] StylePhrases =
        [(["brazilian"], "brazil"), (["lo", "fi"], "lofi"), (["acappella"], "acapella"), (["a", "cappella"], "acapella"), (["a", "capella"], "acapella"),
         (["another", "room"], "muffled"), (["next", "room"], "muffled"), (["re", "recorded"], "rerecorded"), (["re", "imagined"], "reimagined"),
         (["bathroom"], "muffled"), (["empty", "arena"], "hall"), (["concert", "hall"], "hall"), (["surround", "sound"], "hall"), (["vocals", "only"], "acapella"),
         (["isolated", "vocals"], "acapella"), (["8", "bit"], "8bit"), (["8bit"], "8bit"), (["music", "box"], "musicbox"), (["type", "beat"], "typebeat")];

    /// <summary>What a title says of the recording that no <see cref="SongMatching.Version"/> names: its style, only the voice, at
    /// another speed ("1.25x") or tuning ("432 Hz").</summary>
    private static HashSet<string> StylesOf(string title)
    {
        var words = SongMatching.Words(SongMatching.Fold(title));
        HashSet<string> found = [.. words.Where(StyleWords.Contains)];
        foreach (var (said, style) in StylePhrases)
            if (SongMatching.Find(said, words) >= 0) found.Add(style);
        if (words.Any(w => w.EndsWith("hz", StringComparison.Ordinal) && w[..^2].All(char.IsAsciiDigit))) found.Add("hz");
        if (words.Any(w => w.Length > 1 && w[^1] == 'x' && w[..^1].All(char.IsAsciiDigit))) found.Add("speed");
        return found;
    }

    /// <summary>What makes another song of a name that is longer by it: a second part, or a second song.</summary>
    private static readonly HashSet<string> OtherSong = ["x", "vs", "ii", "iii", "iv", "vi", "vii", "viii", "ix"];

    private static readonly HashSet<string> Joining = ["s", "x", "and", "the", "feat", "ft", "vs"];

    // MARK: The same recording

    /// <param name="Rank">Smaller is better, the first difference decides.</param>
    private sealed record Fit(bool ArtistKnown, (int, int, int, int, int, double) Rank);

    /// <summary>A name (folded) without the "The" it may be written without.</summary>
    private static string Bare(string name) => name.StartsWith("the ", StringComparison.Ordinal) ? name[4..] : name;

    private static bool SameName(string a, string b) => ChannelName(Bare(a)) == ChannelName(Bare(b));

    private static string Glued(string text) => text.Replace(" ", "", StringComparison.Ordinal);

    /// <summary>Whether the version, the style and whose version it is agree.</summary>
    private static bool IsSameKind(Track copy, Reading asCopy, Track song, Reading asSong, out bool sameCut)
    {
        var (versions, wanted) = VersionsOfBoth(copy, asCopy, song, asSong);
        var difference = new HashSet<SongMatching.Version>(versions);
        difference.SymmetricExceptWith(wanted);
        sameCut = difference.Count == 0;
        if (!difference.IsSubsetOf(Cuts) || !StylesOf(asCopy.Title).SetEquals(StylesOf(asSong.Title))) return false;
        if (SaysMore(asCopy.Credit, asSong.Artists) || SaysMore(asSong.Credit, asCopy.Artists)) return false;
        static HashSet<string> Whose(Reading r) =>
            [.. SongMatching.Which(NameOf(r.Title).Extras, edits: true).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !Joining.Contains(w))];
        var (a, b) = (Whose(asCopy), Whose(asSong));
        return a.SetEquals(b) || ((a.Count == 0 || b.Count == 0) && versions.Contains(SongMatching.Version.Remix) && wanted.Contains(SongMatching.Version.Remix));
    }

    private static (HashSet<SongMatching.Version> Copy, HashSet<SongMatching.Version> Song) VersionsOfBoth(Track copy, Reading asCopy, Track song, Reading asSong) =>
        (VersionsOf(asCopy, copy, asSong.Artists.Concat(song.Artists.Select(a => a.Name))),
         VersionsOf(asSong, song, (NamesUploader(song) ? copy : song).Artists.Select(a => a.Name)));

    /// <summary>The copy's title without the artists of <paramref name="song"/>, wherever they stand.</summary>
    private static Reading AsCopy(Track copy, Reading song)
    {
        var artists = song.Artists;
        var own = copy.Artists.Concat(artists.SelectMany(a => new[] { a, Bare(a), "the " + a }).Select(a => new ArtistRef(null, a))).ToList();
        var title = SongMatching.OwnName(OwnTitle(copy), own);
        var names = Names(copy.Artists.Select(a => a.Name));
        var whole = OwnTitle(copy);
        var credit = title != whole && SongMatching.Cut(whole) is var (made, _) ? made : "";
        // "Artist - Loop": behind the dash is the whole name of the song, not a note on the recording.
        if (SongMatching.Cut(title) is var (first, last) && SongMatching.IsNote(last) && IsNameOf(last, song.Title)
            && Names([SongMatching.WithoutBrackets(first)]).Select(Glued).Intersect(artists.Select(Glued)).Any()) return new(last, names, first);
        // "Some Song - Artist"
        if (SongMatching.Cut(title) is var (before, after) && !SongMatching.IsNote(after)
            && Names([SongMatching.WithoutBrackets(after)]).Select(Glued).Intersect(artists.Concat(names).Select(Glued)).Any())
            (title, credit) = (before + BracketsOf(after), SongMatching.WithoutBrackets(after));
        return new(title, names, credit);
    }

    /// <summary>Whether <paramref name="text"/>, its brackets aside, is the name of the song called <paramref name="title"/>.</summary>
    private static bool IsNameOf(string text, string title) =>
        string.Concat(SongMatching.Words(SongMatching.Fold(SongMatching.WithoutBrackets(text)))) is { Length: > 0 } name && name == Glued(NameOf(title).Name);

    /// <summary>Who made the song called <paramref name="song"/>, as an upload says in its title ("Artist - Song", "Song -
    /// Artist"); null when it doesn't.</summary>
    internal static string? ArtistIn(Track upload, string song)
    {
        if (SongMatching.Cut(OwnTitle(upload)) is not var (before, after)) return null;
        var artist = IsNameOf(after, song) ? before : IsNameOf(before, song) && !SongMatching.IsNote(after) ? after : "";
        return SongMatching.WithoutBrackets(artist).Trim() is { Length: > 0 } name ? name : null;
    }

    private static string BracketsOf(string text) => string.Concat(Brackets().Matches(text).Select(m => " " + m.Value));

    private static bool IsNamed(List<string> artists, Track copy, Reading have)
    {
        if (have.Artists.Append(SongMatching.Normalize(have.Credit)).Any(name => name.Length > 0 && artists.Any(a => SameName(a, name)))) return true;
        var line = $" {SongMatching.Normalize(string.Join(' ', copy.Artists.Select(a => a.Name)))} {SongMatching.Normalize(OwnTitle(copy))} ";
        var squashed = Glued(line);
        var channels = copy.Artists.Select(a => Glued(SongMatching.Normalize(a.Name))).ToList();
        return artists.Any(name => Glued(name) is var glued && (line.Contains($" {name} ", StringComparison.Ordinal)
            || (glued.Length >= 5 && squashed.Contains(glued, StringComparison.Ordinal))
            || (glued.Length >= 3 && channels.Any(c => c.StartsWith(glued, StringComparison.Ordinal)))));
    }

    /// <summary>How well <paramref name="copy"/> stands in, or null when it isn't the same recording.</summary>
    private static Fit? FitOf(Track copy, Track song, double slack)
    {
        Fit? best = null;
        foreach (var reading in ReadingsOf(song))
            if (FitOf(copy, song, reading, slack) is { } fit && (best is null || Compare(fit, best) < 0)) best = fit;
        return best;
    }

    private static Fit? FitOf(Track copy, Track song, Reading reading, double slack)
    {
        var have = AsCopy(copy, reading);
        if (!IsSameKind(copy, have, song, reading, out var sameCut)) return null;
        var (name, wanted) = (NameOf(have.Title).Name, NameOf(reading.Title).Name);
        if (name.Length == 0 || wanted.Length == 0) return null;
        double? difference = copy.Duration is > 0 and var a && song.Duration is > 0 and var b ? Math.Abs(a - b) : null;
        if (difference > slack) return null;
        var sameName = Glued(name) == Glued(wanted);
        var artistKnown = IsNamed(reading.Artists, copy, have);
        if (!artistKnown && NamesUploader(song))
        {
            // "Artist Some Song", without a dash.
            if (have.Artists.Any(artist => Glued(wanted) == Glued(artist) + Glued(name) || Glued(wanted) == Glued(name) + Glued(artist))) sameName = artistKnown = true;
        }
        if (!artistKnown)
        {
            // Only the name is known: a real one, the artist's own song, and as long.
            if (reading.Artists.Count > 0 && !(NamesNobody(song))) return null;
            if (!sameName || !IsOwnSong(copy) || !(difference <= TitleOnlyLength)) return null;
            if (wanted.Split(' ').Length < TitleOnlyWords || wanted.Count(char.IsLetter) < TitleOnlyLetters) return null;
        }
        else if (!sameName)
        {
            if (!(difference <= CloseLength) || Rest(name, wanted) is not { } rest || rest.Any(char.IsDigit) || rest.Split(' ').Any(OtherSong.Contains)
                || NamesAKind(rest, reading.Artists)) return null;
        }
        else if (difference is null && !have.Artists.Select(Glued).Intersect(reading.Artists.Select(Glued)).Any()
                 && !reading.Artists.Any(x => SongMatching.Cut(OwnTitle(copy)) is var (before, _) && Glued(SongMatching.Normalize(before)) == Glued(x)))
            return null;
        return new Fit(artistKnown, (artistKnown ? 0 : 1, sameName ? 0 : 1, sameCut ? 0 : 1, difference is null or <= CloseLength ? 0 : 1, IsUpload(copy) ? 1 : 0, difference ?? slack));
    }

    /// <summary>"Some Song LIVE", "Some Song cover by Somebody": what is there beside the name says which recording it is. (The
    /// artist's own name there doesn't.)</summary>
    private static bool NamesAKind(string rest, List<string> artists)
    {
        foreach (var artist in artists) rest = $" {rest.Trim()} ".Replace($" {artist} ", " ", StringComparison.Ordinal);
        var words = SongMatching.Words(rest);
        return Enum.GetValues<SongMatching.Version>().SelectMany(SongMatching.Marks).Any(mark => SongMatching.Find(mark, words) >= 0);
    }

    /// <summary>"Some Song - Artist cover", "Artist live - Some Song": the half of a title that names who made it says which
    /// recording it is.</summary>
    private static bool SaysMore(string credit, List<string> artists)
    {
        var rest = Beyond(credit, artists);
        return NamesAKind(rest, []) || !StylesOf(rest).IsSubsetOf(Genres);
    }

    /// <summary>What a title's half says besides the names in <paramref name="artists"/>.</summary>
    private static string Beyond(string credit, List<string> artists)
    {
        var words = string.Join(' ', SongMatching.Words(SongMatching.Fold(credit)));
        if (words.Length == 0 || artists.Any(artist => SameName(artist, words))) return "";
        var rest = $" {words} ";
        foreach (var artist in artists) rest = rest.Replace($" {artist} ", " ", StringComparison.Ordinal);
        return rest;
    }

    /// <summary>What kind of recording <paramref name="copy"/> is, in the words of Now Playing's version mark; empty for the song
    /// as it is. The name of the song or its band says nothing about that ("Loop Garden").</summary>
    public static List<string> Labels(Track copy, Track song)
    {
        var reading = ReadingsOf(song)[0];
        var have = AsCopy(copy, reading);
        var rest = Beyond(have.Credit, reading.Artists);
        var versions = VersionsOfBoth(copy, have, song, reading).Copy;
        AddMarked(versions, SongMatching.Words(rest), Enum.GetValues<SongMatching.Version>());
        var styles = StylesOf(have.Title).Union(StylesOf(rest).Except(Genres)).Except(StylesOf(reading.Title));
        return [.. versions.OrderBy(v => v.RawValue(), StringComparer.Ordinal).Select(v => v.Label()),
            .. styles.Order(StringComparer.Ordinal).Select(s => StyleLabels.GetValueOrDefault(s) ?? char.ToUpperInvariant(s[0]) + s[1..])];
    }

    private static readonly Dictionary<string, string> StyleLabels = new()
    {
        ["lofi"] = "Lo-Fi", ["vip"] = "VIP", ["8bit"] = "8-Bit", ["musicbox"] = "Music Box", ["typebeat"] = "Type Beat", ["hz"] = "Other Tuning", ["speed"] = "Other Speed",
    };

    /// <summary>What one name has more than the other, in whole words; null when neither is in the other.</summary>
    private static string? Rest(string a, string b)
    {
        var (longer, shorter) = a.Length >= b.Length ? ($" {a} ", $" {b} ") : ($" {b} ", $" {a} ");
        return longer.IndexOf(shorter, StringComparison.Ordinal) is var at and >= 0 ? longer.Remove(at, shorter.Length - 1) : null;
    }

    private static int Compare(Fit a, Fit b) => a.Rank.CompareTo(b.Rank);

    private static double SlackOf(Track copy, double slack) =>
        copy.Extra.GetValueOrDefault(TypeKey) is { Length: > 0 } type && type != OwnSong ? Math.Max(slack, VideoSlack) : slack;

    /// <summary>The copy among <paramref name="hits"/> that is the same recording as <paramref name="song"/>, or null: also a
    /// single hit isn't good enough because nothing else is there.</summary>
    /// <param name="slack">For hits that don't say whether they are a song or a video.</param>
    public static Track? Best(IEnumerable<Track> hits, Track song, double slack = LengthSlack)
    {
        var fits = hits.Select(hit => (Hit: hit, Fit: FitOf(hit, song, SlackOf(hit, slack)))).Where(f => f.Fit is not null).ToList();
        if (fits.Count == 0) return null;
        var best = fits.OrderBy(f => f.Fit!.Rank).First(); // a stable sort: then in the order of the search
        // Several artists have a song of that name and length: nobody knows which it is.
        if (!best.Fit!.ArtistKnown && fits.Select(f => Glued(SongMatching.Normalize(f.Hit.Artists.FirstOrDefault()?.Name ?? ""))).Distinct().Count() > 1) return null;
        return best.Hit;
    }

    public static bool IsSameRecording(Track copy, Track song) => FitOf(copy, song, SlackOf(copy, LengthSlack)) is not null;

    /// <summary>Only the version, the style and whose version it is: for a copy whose song isn't known in full any more (a
    /// queue saved by an older version).</summary>
    public static bool IsSameKind(Track copy, Track song)
    {
        var reading = ReadingsOf(song)[0];
        return IsSameKind(copy, AsCopy(copy, reading), song, reading, out _);
    }

    /// <summary>Whether the listener may be offered <paramref name="copy"/> for the song, whatever version it is: it has the
    /// song's name, and its artist when one is known.</summary>
    public static bool MayBeChosen(Track copy, Track song) => ReadingsOf(song).Any(reading =>
    {
        var read = AsCopy(copy, reading);
        var have = NameOf(read.Title).Name;
        var want = NameOf(reading.Title).Name;
        if (have.Length == 0 || want.Length == 0) return false;
        var sameName = have == want || (Rest(have, want) is not null && (double)Math.Min(have.Length, want.Length) / Math.Max(have.Length, want.Length) >= 0.5);
        if (NamesNobody(song))
            return sameName || copy.Artists.Select(a => SongMatching.Normalize(a.Name)).Any(a => Glued(want) == Glued(a) + Glued(have) || Glued(want) == Glued(have) + Glued(a));
        return sameName && (reading.Artists.Count == 0 || IsNamed(reading.Artists, copy, read));
    });

    /// <summary>How many kinds apart two recordings are (the cut aside), to list a song's own kind first.</summary>
    public static int VersionsApart(Track copy, Track song)
    {
        var reading = ReadingsOf(song)[0];
        var (difference, wanted) = VersionsOfBoth(copy, AsCopy(copy, reading), song, reading);
        difference.SymmetricExceptWith(wanted);
        return difference.Except(Cuts).Count();
    }

    // MARK: Searches

    /// <summary>The searches that may find the song, the best first and at most two. A later one is only sent when the ones
    /// before gave nothing.</summary>
    public static List<string> Queries(Track song)
    {
        var title = SearchTitle(SongMatching.OwnName(OwnTitle(song), song.Artists));
        var artist = song.Artists.FirstOrDefault()?.Name ?? "";
        var namesAnother = SongMatching.Cut(SongMatching.OwnName(OwnTitle(song), song.Artists)) is var (_, after) && !SongMatching.IsNote(after);
        string[] output = NamesUploader(song) && namesAnother ? [title]
            : NamesUploader(song) || namesAnother ? [$"{artist} {title}", title]
            : [$"{artist} {title}"];
        return [.. output.Select(q => string.Join(' ', q.Split(' ', StringSplitOptions.RemoveEmptyEntries))).Where(q => q.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The title as it is searched for: without guests and the noise of an upload, with what says which recording it
    /// is.</summary>
    private static string SearchTitle(string title)
    {
        var text = Brackets().Replace(title, m =>
        {
            var words = SongMatching.Words(SongMatching.Fold(m.Value));
            if (words is ["feat" or "ft" or "featuring" or "with", ..]) return " ";
            var kept = SongMatching.Words(m.Value).Where(w => !Noise.Contains(SongMatching.Fold(w)));
            return $" {string.Join(' ', kept)} ";
        });
        foreach (var marker in new[] { " feat. ", " feat ", " ft. ", " ft " })
            if (text.IndexOf(marker, StringComparison.OrdinalIgnoreCase) is var at and > 0) text = text[..at];
        return text.Replace(" - ", " ");
    }

    private static readonly HashSet<string> Noise =
        ["official", "audio", "video", "music", "lyric", "lyrics", "visualizer", "visualiser", "free", "dl", "download", "hq", "hd", "4k", "out", "now", "premiere", "clip"];
}
